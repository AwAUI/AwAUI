using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 应用自定义剪贴板格式：格式名经 <c>RegisterClipboardFormatW</c> 注册。GlobalAlloc 会把块大小向上取整，
/// 所以数据前带 4 字节小端长度前缀，读取时以前缀与 GlobalSize 中较小者为界。
/// </summary>
public sealed unsafe partial class Win32Clipboard
{
    static readonly ConcurrentDictionary<string, uint> s_customFormats = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public override ClipboardFormats SupportedFormats =>
        ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Image | ClipboardFormats.Files | ClipboardFormats.Custom;

    static uint CustomFormat(string name) => s_customFormats.GetOrAdd(name, static n =>
    {
        try
        {
            fixed (char* p = n) return User32.RegisterClipboardFormatW(p);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    });

    public override Task<byte[]?> GetDataAsync(string format)
    {
        ValidateFormat(format);
        return OnUiThread(() => ReadCustom(format));
    }

    public override Task<bool> SetDataAsync(string format, byte[] data, string? text = null)
    {
        ValidateFormat(format);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > MaxDataLength) return Task.FromResult(false);
        var copy = (byte[])data.Clone();
        return OnUiThread(() => WriteCustom(format, copy, text));
    }

    byte[]? ReadCustom(string name)
    {
        uint format = CustomFormat(name);
        if (format == 0 || User32.IsClipboardFormatAvailable(format) == 0 || !Open()) return null;
        try
        {
            var handle = User32.GetClipboardData(format);
            if (handle == IntPtr.Zero) return null;
            var p = Kernel32.GlobalLock(handle);
            if (p == null) return null;
            try
            {
                long size = (long)(ulong)Kernel32.GlobalSize(handle);
                if (size < 4) return null;
                long length = *(uint*)p;
                if (length > size - 4 || length > MaxDataLength) return null;
                var bytes = new byte[length];
                Marshal.Copy((IntPtr)((byte*)p + 4), bytes, 0, (int)length);
                return bytes;
            }
            finally
            {
                Kernel32.GlobalUnlock(handle);
            }
        }
        finally
        {
            User32.CloseClipboard();
        }
    }

    bool WriteCustom(string name, byte[] data, string? text)
    {
        uint format = CustomFormat(name);
        if (format == 0) return false;
        var payload = new byte[data.Length + 4];
        BitConverter.TryWriteBytes(payload.AsSpan(0, 4), (uint)data.Length);
        data.CopyTo(payload, 4);
        byte[]? textData = text is null ? null : EncodeUtf16Z(Win32ClipboardText.ToCrLf(LimitLength(text)));

        if (!Open()) return false;
        try
        {
            if (User32.EmptyClipboard() == 0) return false;
            if (!SetBytes(format, payload)) return false;
            return textData is null || SetBytes(CF_UNICODETEXT, textData);
        }
        finally
        {
            User32.CloseClipboard();
        }
    }
}
