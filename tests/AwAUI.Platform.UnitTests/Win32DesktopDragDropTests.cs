using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>Win32 拖放的纯逻辑：效果映射、CF_UNICODETEXT / CF_HDROP 编解码、坐标与修饰键换算、结构体布局。</summary>
public class Win32DesktopDragDropTests
{
    [Fact]
    public void Drag_effects_round_trip_and_drop_unknown_bits()
    {
        Assert.Equal(DragDropEffects.Copy, Win32DragDropLogic.ToEffects(1));
        Assert.Equal(DragDropEffects.Move, Win32DragDropLogic.ToEffects(2));
        Assert.Equal(DragDropEffects.Link, Win32DragDropLogic.ToEffects(4));
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move, Win32DragDropLogic.ToEffects(3));
        Assert.Equal(DragDropEffects.None, Win32DragDropLogic.ToEffects(0x8000));

        foreach (var effects in new[]
                 {
                     DragDropEffects.None, DragDropEffects.Copy, DragDropEffects.Move, DragDropEffects.Link,
                     DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
                 })
        {
            Assert.Equal(effects, Win32DragDropLogic.ToEffects(Win32DragDropLogic.ToOleEffects(effects)));
        }
    }

    [Fact]
    public void Modifiers_combine_ole_key_state_and_windows_key()
    {
        Assert.Equal(KeyModifiers.None, Win32DragDropLogic.ToModifiers(0, meta: false));
        Assert.Equal(KeyModifiers.Shift | KeyModifiers.Control,
            Win32DragDropLogic.ToModifiers(Win32OleConstants.MK_SHIFT | Win32OleConstants.MK_CONTROL, meta: false));
        Assert.Equal(KeyModifiers.Alt | KeyModifiers.Meta, Win32DragDropLogic.ToModifiers(Win32OleConstants.MK_ALT, meta: true));
    }

    [Fact]
    public void Client_dips_divides_by_scale_and_tolerates_bad_scales()
    {
        var p = Win32DragDropLogic.ClientDips(200, 100, 2.0);
        Assert.Equal(100f, p.X);
        Assert.Equal(50f, p.Y);

        foreach (double bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
        {
            var q = Win32DragDropLogic.ClientDips(30, 40, bad);
            Assert.Equal(30f, q.X);
            Assert.Equal(40f, q.Y);
        }
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("中文 😀")]
    [InlineData("line1\r\nline2")]
    [InlineData("a\nb")]
    public void Unicode_text_round_trips_and_is_nul_terminated(string text)
    {
        byte[] bytes = Win32DragDropLogic.EncodeUnicodeText(text);
        Assert.True(bytes.Length >= 2);
        Assert.Equal(0, bytes[bytes.Length - 1]);
        Assert.Equal(0, bytes[bytes.Length - 2]);

        string? decoded = Win32DragDropLogic.DecodeUnicodeText(bytes);
        Assert.Equal(Clipboard.NormalizeNewlines(text), decoded);
    }

    [Fact]
    public void Decoding_empty_or_all_nul_text_returns_null()
    {
        Assert.Null(Win32DragDropLogic.DecodeUnicodeText(null));
        Assert.Null(Win32DragDropLogic.DecodeUnicodeText(Array.Empty<byte>()));
        Assert.Null(Win32DragDropLogic.DecodeUnicodeText(new byte[] { 0, 0, 0, 0 }));
    }

    [Fact]
    public void Hdrop_round_trips_absolute_paths_and_skips_relative_ones()
    {
        string dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "awaui-dnd"));
        var paths = new List<string> { Path.Combine(dir, "one.txt"), Path.Combine(dir, "二.txt") };
        var bytes = Win32DragDropLogic.BuildHDrop(paths);
        Assert.NotNull(bytes);
        Assert.Equal(20u, BitConverter.ToUInt32(bytes!, 0)); // pFiles
        Assert.Equal(1, BitConverter.ToInt32(bytes!, 16));  // fWide

        var parsed = Win32DragDropLogic.ParseHDrop(bytes);
        Assert.Equal(paths, parsed);

        var withRelative = Win32DragDropLogic.BuildHDrop(new[] { "relative.txt" });
        Assert.Null(withRelative);

        var mixed = new List<string> { "relative.txt", paths[0] };
        Assert.Equal(new[] { paths[0] }, Win32DragDropLogic.ParseHDrop(Win32DragDropLogic.BuildHDrop(mixed)));
    }

    [Fact]
    public void Hdrop_rejects_invalid_offsets_and_short_buffers()
    {
        Assert.Empty(Win32DragDropLogic.ParseHDrop(null));
        Assert.Empty(Win32DragDropLogic.ParseHDrop(new byte[19]));
        Assert.Empty(Win32DragDropLogic.ParseHDrop(new byte[20])); // pFiles = 0

        var bad = new byte[24];
        WriteUInt32(bad, 0, 10); // < sizeof(DROPFILES)
        Assert.Empty(Win32DragDropLogic.ParseHDrop(bad));

        var huge = new byte[24];
        WriteUInt32(huge, 0, 0xFFFF);
        Assert.Empty(Win32DragDropLogic.ParseHDrop(huge));
    }

    [Fact]
    public void Hdrop_without_double_nul_still_returns_complete_paths()
    {
        string path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "awaui", "a.txt"));
        string list = path + "\0"; // 只有一个 NUL：能完整读出路径
        var bytes = new byte[20 + list.Length * 2];
        WriteUInt32(bytes, 0, 20);
        WriteInt32(bytes, 16, 1);
        System.Text.Encoding.Unicode.GetBytes(list, 0, list.Length, bytes, 20);
        Assert.Equal(new[] { path }, Win32DragDropLogic.ParseHDrop(bytes));
    }

    [Fact]
    public void Ole_struct_layout_matches_the_sdk()
    {
        Assert.Equal(8, Marshal.SizeOf<Win32PointL>());
        Assert.Equal(20, Marshal.SizeOf<Win32DropFiles>());
        if (IntPtr.Size == 8)
        {
            Assert.Equal(32, Marshal.SizeOf<Win32FormatEtc>());
            Assert.Equal(24, Marshal.SizeOf<Win32StgMedium>());
        }
        else
        {
            Assert.Equal(20, Marshal.SizeOf<Win32FormatEtc>());
            Assert.Equal(12, Marshal.SizeOf<Win32StgMedium>());
        }
    }

    // ---------------------------------------------------------------- 拖动源提供的格式

    [Fact]
    public void Drag_source_offers_text_files_html_url_and_custom_formats_in_order()
    {
        string path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "awaui-dnd", "file.txt"));
        var uri = new Uri("https://example.com/path?q=1");
        var custom = new byte[] { 1, 2, 3, 4 };
        var data = new DataTransfer
        {
            Text = "hello",
            Html = "<b>hello</b>",
            Files = new StorageFile[] { new TestFile(path) },
            // 只提供第一个 URI（CFSTR_INETURLW 是单项格式）
            Uris = new[] { uri, new Uri("https://example.com/second") },
        };
        data.Custom["application/x-awaui"] = custom;

        var formats = Win32DragDropLogic.SelectFormats(data);

        Assert.Equal(5, formats.Count);

        Assert.IsType<Win32UnicodeTextDragFormat>(formats[0]);
        Assert.Equal("hello", Win32DragDropLogic.DecodeUnicodeText(formats[0].Bytes));

        Assert.IsType<Win32HDropDragFormat>(formats[1]);
        Assert.Equal(new[] { path }, Win32DragDropLogic.ParseHDrop(formats[1].Bytes));

        var htmlFmt = Assert.IsType<Win32RegisteredDragFormat>(formats[2]);
        Assert.Equal("HTML Format", htmlFmt.Name);
        Assert.Equal("<b>hello</b>", Win32ClipboardHtml.Decode(htmlFmt.Bytes));

        var urlFmt = Assert.IsType<Win32RegisteredDragFormat>(formats[3]);
        Assert.Equal(Win32DragDropLogic.InternetUrlFormat, urlFmt.Name);
        Assert.Equal("UniformResourceLocatorW", urlFmt.Name);
        Assert.Equal(uri.AbsoluteUri, Win32DragDropLogic.DecodeWideStringZ(urlFmt.Bytes));

        var customFmt = Assert.IsType<Win32RegisteredDragFormat>(formats[4]);
        Assert.Equal("application/x-awaui", customFmt.Name);
        Assert.Equal(custom, customFmt.Bytes);
    }

    [Fact]
    public void Html_without_text_is_offered_as_plain_text_and_html()
    {
        var formats = Win32DragDropLogic.SelectFormats(new DataTransfer { Html = "<b>bold</b> text" });

        Assert.Equal(2, formats.Count);
        Assert.IsType<Win32UnicodeTextDragFormat>(formats[0]);
        Assert.Contains("bold", Win32DragDropLogic.DecodeUnicodeText(formats[0].Bytes));
        Assert.Equal("HTML Format", Assert.IsType<Win32RegisteredDragFormat>(formats[1]).Name);
    }

    [Fact]
    public void Files_empty_formats_and_standard_name_collisions_are_skipped()
    {
        var data = new DataTransfer
        {
            Html = "<p>x</p>",
            Uris = new[] { new Uri("https://example.com/") },
        };
        data.Custom["HTML Format"] = new byte[] { 9 };              // 与已提供的标准 HTML 同名：忽略
        data.Custom[Win32DragDropLogic.InternetUrlFormat] = new byte[] { 9 }; // 与已提供的标准 URL 同名：忽略
        data.Custom[""] = new byte[] { 1 };                          // 空名称：忽略
        data.Custom["application/x-empty"] = Array.Empty<byte>();    // 空内容：忽略
        data.Custom[new string('n', Win32DragDropLogic.MaxFormatNameLength + 1)] = new byte[] { 1 }; // 名称过长：忽略
        data.Custom["application/x-ok"] = new byte[] { 7 };

        var formats = Win32DragDropLogic.SelectFormats(data);

        Assert.Equal(4, formats.Count);
        Assert.IsType<Win32UnicodeTextDragFormat>(formats[0]);
        Assert.Equal("HTML Format", Assert.IsType<Win32RegisteredDragFormat>(formats[1]).Name);
        Assert.Equal(Win32DragDropLogic.InternetUrlFormat, Assert.IsType<Win32RegisteredDragFormat>(formats[2]).Name);
        var okFmt = Assert.IsType<Win32RegisteredDragFormat>(formats[3]);
        Assert.Equal("application/x-ok", okFmt.Name);
        Assert.Equal(new byte[] { 7 }, okFmt.Bytes);
    }

    [Fact]
    public void Custom_format_may_reuse_a_standard_name_when_that_standard_format_is_absent()
    {
        var data = new DataTransfer();
        data.Custom[Win32DragDropLogic.InternetUrlFormat] = new byte[] { 1, 2, 3 };

        var formats = Win32DragDropLogic.SelectFormats(data);

        var format = Assert.IsType<Win32RegisteredDragFormat>(Assert.Single(formats));
        Assert.Equal(Win32DragDropLogic.InternetUrlFormat, format.Name);
        Assert.Equal(new byte[] { 1, 2, 3 }, format.Bytes);
    }

    [Fact]
    public void Empty_or_null_data_offers_no_formats()
    {
        Assert.Empty(Win32DragDropLogic.SelectFormats(null));
        Assert.Empty(Win32DragDropLogic.SelectFormats(new DataTransfer()));
        // 相对路径不是合法文件项，也没有其他内容
        Assert.Empty(Win32DragDropLogic.SelectFormats(new DataTransfer
        {
            Files = new StorageFile[] { new TestFile("relative.txt") },
        }));
    }

    [Fact]
    public void Wide_string_z_round_trips_and_rejects_empty_content()
    {
        const string url = "https://example.com/中文/😀?a=1";
        byte[] bytes = Win32DragDropLogic.EncodeWideStringZ(url);
        Assert.Equal(0, bytes[bytes.Length - 1]);
        Assert.Equal(0, bytes[bytes.Length - 2]);
        Assert.Equal(url, Win32DragDropLogic.DecodeWideStringZ(bytes));

        Assert.Null(Win32DragDropLogic.DecodeWideStringZ(null));
        Assert.Null(Win32DragDropLogic.DecodeWideStringZ(Array.Empty<byte>()));
        Assert.Null(Win32DragDropLogic.DecodeWideStringZ(new byte[] { 0, 0, 0, 0 }));
        Assert.Empty(Win32DragDropLogic.EncodeWideStringZ(null));
        Assert.Empty(Win32DragDropLogic.EncodeWideStringZ(""));
    }

    [Fact]
    public void FormatEtc_validation_enforces_content_aspect_lindex_and_hglobal_tymed()
    {
        var valid = new Win32FormatEtc
        {
            cfFormat = (ushort)Win32OleConstants.CF_UNICODETEXT,
            dwAspect = Win32OleConstants.DVASPECT_CONTENT,
            lindex = -1,
            tymed = Win32OleConstants.TYMED_HGLOBAL | 4u, // 允许请求位掩码包含 HGLOBAL
        };
        Assert.Equal(Win32OleConstants.S_OK, Win32DragDropLogic.ValidateHGlobalFormatEtc(valid));

        var badAspect = valid;
        badAspect.dwAspect = 2; // DVASPECT_THUMBNAIL
        Assert.Equal(Win32OleConstants.DV_E_DVASPECT, Win32DragDropLogic.ValidateHGlobalFormatEtc(badAspect));

        var badLindex = valid;
        badLindex.lindex = 0;
        Assert.Equal(Win32OleConstants.DV_E_LINDEX, Win32DragDropLogic.ValidateHGlobalFormatEtc(badLindex));

        var badTymed = valid;
        badTymed.tymed = 4; // TYMED_ISTREAM only
        Assert.Equal(Win32OleConstants.DV_E_TYMED, Win32DragDropLogic.ValidateHGlobalFormatEtc(badTymed));
    }

    [Fact]
    public void Com_object_stays_alive_after_host_dispose_until_external_com_refs_release()
    {
        // 模拟 #294：DoDragDrop 返回后宿主 using 立即 Dispose()，但 WebView2 / OLE 封送 stub 仍持有 AddRef 引用。
        var dropSource = new Win32DropSource();
        IntPtr ptr = dropSource.InterfacePointer;
        Assert.NotEqual(IntPtr.Zero, ptr);
        Assert.Equal(1, dropSource.ReferenceCount);
        Assert.True(dropSource.IsNativeAlive);

        // 外部 COM 客户端 AddRef
        Assert.Equal(2u, dropSource.AddRefCore());

        // 宿主 Dispose（幂等，重复调用不会多扣外部引用）
        dropSource.Dispose();
        dropSource.Dispose();
        Assert.Equal(1, dropSource.ReferenceCount);
        Assert.True(dropSource.IsNativeAlive);
        Assert.Equal(ptr, dropSource.InterfacePointer);

        // 宿主释放后外部 COM 持有者仍可 QueryInterface 与还原托管实例
        Guid iidDropSource = new("00000121-0000-0000-C000-000000000046");
        Assert.Equal(Win32OleConstants.S_OK, dropSource.QueryInterfaceCore(ref iidDropSource, out IntPtr qiPtr));
        Assert.Equal(ptr, qiPtr);
        Assert.Equal(2, dropSource.ReferenceCount);
        Assert.Same(dropSource, Win32ComObject.FromPointer<Win32DropSource>(ptr));

        // 释放 QI 引用与外部引用：降为 0 时释放原生块与 GCHandle
        Assert.Equal(1u, dropSource.ReleaseCore());
        Assert.True(dropSource.IsNativeAlive);
        Assert.Equal(0u, dropSource.ReleaseCore());
        Assert.False(dropSource.IsNativeAlive);
        Assert.Equal(IntPtr.Zero, dropSource.InterfacePointer);

        // 释放后 AddRef / QueryInterface 不会复活对象，多余 Release 不会下溢
        Assert.Equal(0u, dropSource.AddRefCore());
        Assert.Equal(0u, dropSource.ReleaseCore());
        Assert.Equal(Win32OleConstants.E_NOINTERFACE, dropSource.QueryInterfaceCore(ref iidDropSource, out IntPtr deadPtr));
        Assert.Equal(IntPtr.Zero, deadPtr);
    }

    [Fact]
    public void Format_enumerator_releases_native_resources_when_last_com_ref_drops()
    {
        var formats = new[]
        {
            new Win32FormatEtc
            {
                cfFormat = (ushort)Win32OleConstants.CF_UNICODETEXT,
                dwAspect = Win32OleConstants.DVASPECT_CONTENT,
                lindex = -1,
                tymed = Win32OleConstants.TYMED_HGLOBAL,
            },
        };
        var enumerator = new Win32FormatEnumerator(formats);
        IntPtr ptr = enumerator.InterfacePointer;
        Assert.NotEqual(IntPtr.Zero, ptr);
        Assert.Equal(1, enumerator.ReferenceCount);
        Assert.True(enumerator.IsNativeAlive);

        Assert.Equal(2u, enumerator.AddRefCore());
        Assert.Equal(1u, enumerator.ReleaseCore());
        Assert.True(enumerator.IsNativeAlive);
        Assert.Equal(0u, enumerator.ReleaseCore());
        Assert.False(enumerator.IsNativeAlive);
        Assert.Equal(IntPtr.Zero, enumerator.InterfacePointer);
    }

    sealed class TestFile : StorageFile
    {
        public TestFile(string path) => Path = path;

        public override string Name => System.IO.Path.GetFileName(Path);
        public override string Path { get; }
        public override System.Threading.Tasks.Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public override System.Threading.Tasks.Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
    }

    static void WriteUInt32(byte[] data, int offset, uint value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    static void WriteInt32(byte[] data, int offset, int value) => WriteUInt32(data, offset, unchecked((uint)value));
}
