using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

/// <summary>Windows 10 1703+：仅替换掩码生成。排版、位置量化、缓存和混合仍由两个后端共用。</summary>
internal static unsafe class DirectWriteGlyphRasterizer
{
    static readonly ConditionalWeakTable<FontFace, Lazy<NativeFace>> s_faces = new();

    public static GlyphMask? TryRasterize(in GlyphKey key, byte[]? gamma)
    {
        // 模拟样式的偏移量是 AwAUI 特有的；不能把自定义轴值静默替换成默认实例。
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)
            || key.Face is not IFontFileSource || !key.Variation.IsDefault
            || (key.Style & (GlyphStyle.SyntheticBold | GlyphStyle.SyntheticOblique | GlyphStyle.Aliased)) != 0
            || key.Glyph >= key.Face.GlyphCount || key.DeviceSize is <= 0 or > GlyphRasterizer.MaxCachedGlyphSize)
            return null;

        // 多个光栅分带可能同时首次遇到同一字型，只建立一个原生字型。
        var face = s_faces.GetValue(key.Face, static f => new Lazy<NativeFace>(() => new NativeFace(f))).Value;
        if (face.Pointer == 0) return null;
        nint analysis = 0;
        try
        {
            ushort glyph = key.Glyph;
            float advance = 0;
            var run = new GlyphRun { Face = face.Pointer, Size = key.DeviceSize, Count = 1, Indices = &glyph, Advances = &advance };
            bool lcd = (key.Style & GlyphStyle.Lcd) != 0;
            // IDWriteFactory2::CreateGlyphRunAnalysis。字号已经是设备像素，不再乘 DPI。
            // 灰度网格对齐用 DWRITE_GRID_FIT_MODE_DEFAULT，由 DirectWrite 按字体 gasp 表决定。灰度下强制 ENABLED 时，
            // NATURAL_SYMMETRIC 仍把横画吸附到像素行：微软雅黑 Bold 在 16 ppem 以上的 gasp 区间不要求对称网格对齐，
            // 吸附后 150% 缩放下 12px 及以上粗体中文的相邻横画挤进同一像素行而发灰粘连（#56）。
            // ClearType 保持 ENABLED（与 Skia 相同）：Chromium 以 ClearType + ENABLED 绘制的结果与灰度 + DEFAULT 一致。
            const int natural = 4, symmetric = 5, measureNatural = 0, gridFitDefault = 0, gridFitEnabled = 2, clearType = 0, grayscale = 1;
            bool smooth = UseSymmetricRendering(face.Gasp, face.Maxp, key.DeviceSize);
            var analyze = (delegate* unmanaged[Stdcall]<nint, GlyphRun*, void*, int, int, int, int, float, float, nint*, int>)Slot(s_factory.Value, 30);
            if (analyze(s_factory.Value, &run, null, smooth ? symmetric : natural, measureNatural,
                lcd ? gridFitEnabled : gridFitDefault, lcd ? clearType : grayscale, key.SubpixelX / (float)GlyphKey.SubpixelSteps, 0, &analysis) < 0 || analysis == 0)
                return null;

            // GRAYSCALE 的 8 位掩码也使用 DWRITE_TEXTURE_ALIASED_1x1。LCD 保留物理从左到右的三通道顺序。
            int texture = lcd ? 1 : 0;
            var getBounds = (delegate* unmanaged[Stdcall]<nint, int, Rect*, int>)Slot(analysis, 3);
            Rect bounds = default;
            if (getBounds(analysis, texture, &bounds) < 0) return null;
            long width = (long)bounds.Right - bounds.Left, height = (long)bounds.Bottom - bounds.Top;
            // 空范围也可能是该纹理类型不可用；由轮廓路径区分空格和非空字形。
            if (width <= 0 || height <= 0 || width > GlyphRasterizer.MaxGlyphMaskPixels / height
                || Math.Abs((long)bounds.Left) >= 100000 || Math.Abs((long)bounds.Top) >= 100000) return null;
            var coverage = new byte[(int)(width * height) * (lcd ? 3 : 1)];
            var create = (delegate* unmanaged[Stdcall]<nint, int, Rect*, byte*, uint, int>)Slot(analysis, 4);
            fixed (byte* pixels = coverage)
                if (create(analysis, texture, &bounds, pixels, (uint)coverage.Length) < 0) return null;
            if (gamma is not null)
                for (int i = 0; i < coverage.Length; i++) coverage[i] = gamma[coverage[i]];
            return new GlyphMask(key, coverage, bounds.Left, bounds.Top, (int)width, (int)height);
        }
        finally
        {
            Release(analysis);
            GC.KeepAlive(face);
        }
    }

    const uint GaspTag = 0x67617370, MaxpTag = 0x6D617870; // 'gasp'、'maxp'

    /// <summary>
    /// 是否用 NATURAL_SYMMETRIC（竖直方向也抗锯齿）。与 Chromium（Skia SkScalerContext_DW）一致：
    /// 有 1 版 gasp 表时按该字号区间的 SYMMETRIC_SMOOTHING 位决定；否则大于 20 px 或没有 TrueType 指令时才用。
    /// 否则用 NATURAL 让横画对齐像素行。只按 20 px 切换时，150% 缩放下 14px 以上的中文横画
    /// 落在半像素上而糊在一起、各字号高度不一致，而同字体的 Chromium 仍保持对齐（#56）。
    /// </summary>
    internal static bool UseSymmetricRendering(ReadOnlySpan<byte> gasp, ReadOnlySpan<byte> maxp, float deviceSize)
    {
        // Skia 先把字号取整到 1/64 px，再四舍五入到整数 ppem 查 gasp。
        int ppem = (int)MathF.Floor(MathF.Floor(deviceSize * 64f + 0.5f) / 64f + 0.5f);
        if (gasp.Length >= 4 && BinaryPrimitives.ReadUInt16BigEndian(gasp) == 1)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(gasp[2..]);
            if (count <= 1024 && gasp.Length >= 4 + 4 * count)
            {
                int min = -1;
                for (int i = 0; i < count; i++)
                {
                    int max = BinaryPrimitives.ReadUInt16BigEndian(gasp[(4 + 4 * i)..]);
                    if (min < ppem && ppem <= max)
                        return (BinaryPrimitives.ReadUInt16BigEndian(gasp[(6 + 4 * i)..]) & SymmetricSmoothing) != 0;
                    min = max;
                }
            }
        }
        return deviceSize > 20 || !HasInstructions(maxp);

        // maxp 1.0（TrueType）的 maxSizeOfInstructions 非零才算带字节码 hinting。
        static bool HasInstructions(ReadOnlySpan<byte> maxp) =>
            maxp.Length >= 32 && BinaryPrimitives.ReadUInt32BigEndian(maxp) == 0x00010000
            && BinaryPrimitives.ReadUInt16BigEndian(maxp[26..]) != 0;
    }

    const int SymmetricSmoothing = 0x0008;

    /// <summary>
    /// 全部字型共用的 IDWriteFactory5（可在任意线程使用），第一次用到时创建，存活到进程结束；创建失败时为 0，之后一直走轮廓路径。
    /// </summary>
    static readonly Lazy<nint> s_factory = new(static () =>
    {
        nint factory = 0;
        var iid = new Guid("958DB99A-BE2A-4F09-AF7D-65189803D1D3"); // IDWriteFactory5
        try
        {
            return DWriteCreateFactory(0, &iid, &factory) < 0 ? 0 : factory;
        }
        catch (DllNotFoundException) { return 0; }
        catch (EntryPointNotFoundException) { return 0; }
    });

    // 工厂共用，内存加载器不共用：加载器会保留已创建的文件。按字型注册，随弱键回收，避免进程级加载器永久留住字体。
    sealed class NativeFace
    {
        public readonly nint Pointer;
        /// <summary>'gasp' 与 'maxp' 表的副本：每次缓存未命中都要用，不必重新查表；也不能引用字体数据（会推迟它的回收）。</summary>
        public readonly byte[] Gasp = Array.Empty<byte>(), Maxp = Array.Empty<byte>();
        readonly nint _loader;

        public NativeFace(FontFace owner)
        {
            var source = (IFontFileSource)owner;
            var data = source.FontFile;
            if (data.IsEmpty || source.FaceIndex < 0) return;
            nint factory = s_factory.Value, loader = 0, file = 0, face = 0;
            bool registered = false;
            try
            {
                if (factory == 0) return;
                var createLoader = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 44);
                if (createLoader(factory, &loader) < 0 || loader == 0) return;
                var register = (delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(factory, 13);
                if (register(factory, loader) < 0) return;
                registered = true;
                if (DirectWriteFontData.CreateFile(loader, factory, data, &file) < 0 || file == 0) return;
                int supported = 0, fileType = 0, faceType = 0;
                uint count = 0;
                var analyze = (delegate* unmanaged[Stdcall]<nint, int*, int*, int*, uint*, int>)Slot(file, 5);
                if (analyze(file, &supported, &fileType, &faceType, &count) < 0 || supported == 0 || source.FaceIndex >= count) return;
                var createFace = (delegate* unmanaged[Stdcall]<nint, int, uint, nint*, uint, int, nint*, int>)Slot(factory, 9);
                if (createFace(factory, faceType, 1, &file, (uint)source.FaceIndex, 0, &face) < 0 || face == 0) return;
                Gasp = owner.GetTable(GaspTag).ToArray();
                Maxp = owner.GetTable(MaxpTag).ToArray();
                _loader = loader;
                Pointer = face;
            }
            finally
            {
                Release(file);
                if (Pointer == 0)
                {
                    Free(factory, loader, face, registered);
                    GC.SuppressFinalize(this);
                }
            }
        }

        ~NativeFace() => Free(s_factory.Value, _loader, Pointer, _loader != 0);

        static void Free(nint factory, nint loader, nint face, bool registered)
        {
            Release(face);
            if (registered) ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(factory, 14))(factory, loader);
            Release(loader);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GlyphRun
    {
        public nint Face;
        public float Size;
        public uint Count;
        public ushort* Indices;
        public float* Advances;
        public void* Offsets;
        public int Sideways;
        public uint BidiLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    static void Release(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    static extern int DWriteCreateFactory(int type, Guid* iid, nint* factory);
}
