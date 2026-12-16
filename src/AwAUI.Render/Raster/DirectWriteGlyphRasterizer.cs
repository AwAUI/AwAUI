using System;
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
        var face = s_faces.GetValue(key.Face, static f => new Lazy<NativeFace>(() => new NativeFace((IFontFileSource)f))).Value;
        if (face.Pointer == 0) return null;
        nint analysis = 0;
        try
        {
            ushort glyph = key.Glyph;
            float advance = 0;
            var run = new GlyphRun { Face = face.Pointer, Size = key.DeviceSize, Count = 1, Indices = &glyph, Advances = &advance };
            bool lcd = (key.Style & GlyphStyle.Lcd) != 0;
            // IDWriteFactory2::CreateGlyphRunAnalysis。字号已经是设备像素，不再乘 DPI。
            // NATURAL 对小字做垂直对齐；大字用 NATURAL_SYMMETRIC 保留曲线平滑度。
            const int natural = 4, symmetric = 5, measureNatural = 0, gridFitEnabled = 2, clearType = 0, grayscale = 1;
            var analyze = (delegate* unmanaged[Stdcall]<nint, GlyphRun*, void*, int, int, int, int, float, float, nint*, int>)Slot(face.Factory, 30);
            if (analyze(face.Factory, &run, null, key.DeviceSize <= 20 ? natural : symmetric, measureNatural,
                gridFitEnabled, lcd ? clearType : grayscale, key.SubpixelX / (float)GlyphKey.SubpixelSteps, 0, &analysis) < 0 || analysis == 0)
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

    // 内存加载器会保留已创建的文件。按字型注册，随弱键回收，避免进程级加载器永久留住字体。
    sealed class NativeFace
    {
        public readonly nint Factory, Pointer;
        readonly nint _loader;

        public NativeFace(IFontFileSource source)
        {
            var data = source.FontFile;
            if (data.IsEmpty || source.FaceIndex < 0) return;
            nint factory = 0, loader = 0, file = 0, face = 0;
            bool registered = false;
            try
            {
                var iid = new Guid("958DB99A-BE2A-4F09-AF7D-65189803D1D3"); // IDWriteFactory5
                if (DWriteCreateFactory(0, &iid, &factory) < 0 || factory == 0) return;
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
                Factory = factory;
                _loader = loader;
                Pointer = face;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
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

        ~NativeFace() => Free(Factory, _loader, Pointer, _loader != 0);

        static void Free(nint factory, nint loader, nint face, bool registered)
        {
            Release(face);
            if (registered) ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(factory, 14))(factory, loader);
            Release(loader);
            Release(factory);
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
