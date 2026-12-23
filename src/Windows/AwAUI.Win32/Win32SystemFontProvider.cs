using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;

namespace AwAUI.Win32;

/// <summary>
/// Windows 的原生字体服务（DirectWrite，design/19「字体回退」）：缺字回退走 <c>IDWriteFontFallback</c>，
/// 族名查找走系统 <c>IDWriteFontCollection</c>。两者都在第一次用到时才取得；工厂是进程共享的
/// （<c>DWRITE_FACTORY_TYPE_SHARED</c>，与字形光栅用的是同一份系统字体状态）。
/// 通用族名与默认界面字体不在这里处理；任何失败都返回“没有结果”，由注册表索引与回退族名接手。线程安全。
/// </summary>
internal sealed unsafe class Win32SystemFontProvider : SystemFontProvider
{
    static readonly Guid s_factory2Iid = new("0439fc60-ca44-4994-8dee-3a9af7b732ec");
    static readonly Guid s_localLoaderIid = new("b2d9f3ec-c9fe-4a11-a2ec-d86208f7c0a2");
    static readonly Guid s_analysisSourceIid = new("688e1a58-5094-47c8-adc8-fbcea60ae92b");
    static readonly Guid s_unknownIid = new("00000000-0000-0000-c000-000000000046");

    readonly object _lock = new();
    readonly Dictionary<(string Family, int Weight, bool Italic), SystemFontFile?> _families = new();
    nint _factory, _collection, _fallback;
    bool _initialized;

    ~Win32SystemFontProvider()
    {
        Release(_fallback);
        Release(_collection);
        Release(_factory);
    }

    public override IReadOnlyList<string> FontFiles => Array.Empty<string>();

    public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(familyName)) return false;
        var key = (familyName.Trim().ToLowerInvariant(), Math.Clamp((weight + 50) / 100 * 100, 100, 900), style != FontStyle.Normal);
        SystemFontFile? result;
        lock (_lock)
        {
            Initialize();
            if (_collection == 0) return false;
            if (!_families.TryGetValue(key, out result))
            {
                if (_families.Count >= 512) _families.Clear();
                _families[key] = result = FindFamily(familyName.Trim(), key.Item2, key.Item3);
            }
        }
        GC.KeepAlive(this);
        font = result.GetValueOrDefault();
        return result is not null;
    }

    public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
    {
        font = default;
        if (!OperatingSystem.IsWindows() || (uint)codePoint > 0x10FFFF || codePoint is >= 0xD800 and <= 0xDFFF) return false;
        lock (_lock)
        {
            Initialize();
            if (_fallback == 0) return false;
        }

        string text = char.ConvertFromUtf32(codePoint);
        string culture = string.IsNullOrEmpty(locale) ? CultureInfo.CurrentUICulture.Name : locale!;
        nint mapped = 0;
        fixed (char* t = text)
        fixed (char* c = culture)
        fixed (char* family = "Segoe UI")
        {
            // 只在 MapCharacters 调用期间存活，DirectWrite 不保留它
            var source = new AnalysisSource { Vtable = AnalysisSource.SharedVtable, Text = t, Length = (uint)text.Length, Locale = c };
            uint mappedLength = 0;
            float scale = 1;
            // IDWriteFontFallback::MapCharacters
            var map = (delegate* unmanaged[Stdcall]<nint, AnalysisSource*, uint, uint, nint, char*, int, int, int, uint*, nint*, float*, int>)Slot(_fallback, 3);
            int hr = map(_fallback, &source, 0, (uint)text.Length, _collection, family, Math.Clamp(weight, 1, 999),
                style == FontStyle.Normal ? 0 : 2 /* DWRITE_FONT_STYLE_ITALIC */, 5 /* NORMAL stretch */,
                &mappedLength, &mapped, &scale);
            // 映射期间工厂和字体集合的裸 COM 指针仍由本对象持有，不能提前终结。
            GC.KeepAlive(this);
            if (hr < 0 || mapped == 0) return false;
            if (mappedLength != text.Length)
            {
                Release(mapped);
                return false;
            }
        }
        try
        {
            if (Describe(mapped) is not { } file) return false;
            font = file;
            return true;
        }
        finally
        {
            Release(mapped);
        }
    }

    void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        nint factory = 0, collection = 0, fallback = 0;
        try
        {
            Guid iid = s_factory2Iid;   // IDWriteFactory2：Windows 8.1 起
            if (DWriteCreateFactory(0 /* SHARED */, &iid, &factory) < 0 || factory == 0) return;
            // IDWriteFactory::GetSystemFontCollection / IDWriteFactory2::GetSystemFontFallback
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int, int>)Slot(factory, 3))(factory, &collection, 0) < 0) collection = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 26))(factory, &fallback) < 0) fallback = 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return;
        }
        _factory = factory;
        _collection = collection;
        _fallback = fallback;
    }

    SystemFontFile? FindFamily(string familyName, int weight, bool italic)
    {
        uint index = 0;
        int exists = 0;
        fixed (char* name = familyName)
        {
            // IDWriteFontCollection::FindFamilyName
            if (((delegate* unmanaged[Stdcall]<nint, char*, uint*, int*, int>)Slot(_collection, 5))(_collection, name, &index, &exists) < 0
                || exists == 0)
                return null;
        }
        nint family = 0, font = 0;
        try
        {
            // IDWriteFontCollection::GetFontFamily / IDWriteFontFamily::GetFirstMatchingFont
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_collection, 4))(_collection, index, &family) < 0 || family == 0)
                return null;
            if (((delegate* unmanaged[Stdcall]<nint, int, int, int, nint*, int>)Slot(family, 7))(family, weight, 5, italic ? 2 : 0, &font) < 0 || font == 0)
                return null;
            return Describe(font);
        }
        finally
        {
            Release(font);
            Release(family);
        }
    }

    /// <summary>IDWriteFont → 本地文件路径与集合序号；不是本地文件（下载字体、应用自定义加载器）时返回 null。</summary>
    static SystemFontFile? Describe(nint font)
    {
        nint face = 0, file = 0, loader = 0, local = 0;
        try
        {
            // IDWriteFont::CreateFontFace
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(font, 13))(font, &face) < 0 || face == 0) return null;
            var getFiles = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Slot(face, 4);
            uint count = 0;
            if (getFiles(face, &count, null) < 0 || count != 1) return null;
            if (getFiles(face, &count, &file) < 0 || file == 0) return null;
            void* key;
            uint keySize = 0;
            if (((delegate* unmanaged[Stdcall]<nint, void**, uint*, int>)Slot(file, 3))(file, &key, &keySize) < 0) return null;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(file, 4))(file, &loader) < 0 || loader == 0) return null;
            Guid iid = s_localLoaderIid;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(loader, 0))(loader, &iid, &local) < 0 || local == 0) return null;
            uint length = 0;
            if (((delegate* unmanaged[Stdcall]<nint, void*, uint, uint*, int>)Slot(local, 4))(local, key, keySize, &length) < 0
                || length is 0 or > 32767)
                return null;
            var buffer = new char[length + 1];
            fixed (char* p = buffer)
                if (((delegate* unmanaged[Stdcall]<nint, void*, uint, char*, uint, int>)Slot(local, 5))(local, key, keySize, p, length + 1) < 0)
                    return null;
            // IDWriteFontFace::GetIndex
            uint faceIndex = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(face, 5))(face);
            string path = new(buffer, 0, (int)length);
            return File.Exists(path) ? new SystemFontFile(path, faceIndex: (int)faceIndex) : null;
        }
        finally
        {
            Release(local);
            Release(loader);
            Release(file);
            Release(face);
        }
    }

    static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    static void Release(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    static extern int DWriteCreateFactory(int type, Guid* iid, nint* factory);

    /// <summary>最小的 IDWriteTextAnalysisSource 实现：一段文字、一个语言环境。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct AnalysisSource
    {
        public void** Vtable;
        public char* Text;
        public uint Length;
        public char* Locale;

        public static readonly void** SharedVtable = CreateVtable();

        static void** CreateVtable()
        {
            var table = (void**)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(AnalysisSource), 8 * sizeof(void*));
            table[0] = (delegate* unmanaged[Stdcall]<AnalysisSource*, Guid*, void**, int>)&QueryInterface;
            table[1] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint>)&AddRefRelease;
            table[2] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint>)&AddRefRelease;
            table[3] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint, char**, uint*, int>)&GetTextAtPosition;
            table[4] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint, char**, uint*, int>)&GetTextBeforePosition;
            table[5] = (delegate* unmanaged[Stdcall]<AnalysisSource*, int>)&GetParagraphReadingDirection;
            table[6] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint, uint*, char**, int>)&GetLocaleName;
            table[7] = (delegate* unmanaged[Stdcall]<AnalysisSource*, uint, uint*, void**, int>)&GetNumberSubstitution;
            return table;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterface(AnalysisSource* self, Guid* iid, void** result)
        {
            if (*iid == s_unknownIid || *iid == s_analysisSourceIid)
            {
                *result = self;
                return 0;
            }
            *result = null;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        // 对象在调用者的栈上，引用计数没有意义
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRefRelease(AnalysisSource* self) => 1;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int GetTextAtPosition(AnalysisSource* self, uint position, char** text, uint* length)
        {
            bool inside = position < self->Length;
            *text = inside ? self->Text + position : null;
            *length = inside ? self->Length - position : 0;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int GetTextBeforePosition(AnalysisSource* self, uint position, char** text, uint* length)
        {
            bool inside = position > 0 && position <= self->Length;
            *text = inside ? self->Text : null;
            *length = inside ? position : 0;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int GetParagraphReadingDirection(AnalysisSource* self) => 0; // LEFT_TO_RIGHT

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int GetLocaleName(AnalysisSource* self, uint position, uint* length, char** locale)
        {
            *length = position < self->Length ? self->Length - position : 0;
            *locale = self->Locale;
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int GetNumberSubstitution(AnalysisSource* self, uint position, uint* length, void** substitution)
        {
            *length = position < self->Length ? self->Length - position : 0;
            *substitution = null;
            return 0;
        }
    }
}
