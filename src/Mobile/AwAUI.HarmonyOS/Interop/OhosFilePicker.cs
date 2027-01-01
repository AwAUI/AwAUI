using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

public sealed partial class OhosHostCallbacksBridge
{
    readonly object _pickerGate = new();
    // 排队中的请求归当前宿主管理。销毁时置空，后续请求不能再入队。
    HashSet<OhosFilePicker>? _queuedPickers = new();

    internal unsafe FilePickerCapabilities PickerCapabilities =>
        (_callbacks.OpenFiles != null ? FilePickerCapabilities.OpenFile | FilePickerCapabilities.OpenMultipleFiles : 0) |
        (_callbacks.SaveFile != null ? FilePickerCapabilities.SaveFile : 0) |
        (_callbacks.OpenFolder != null ? FilePickerCapabilities.OpenFolder : 0);

    public override async Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
    {
        if (!PickerCapabilities.HasFlag(FilePickerCapabilities.OpenFile)) return Array.Empty<StorageFile>();
        string[] paths = await PickAsync(FilePickerCapabilities.OpenFile, options).ConfigureAwait(false);
        // 开鸿 PC 的文件选择器在未选中文件时可能回传当前目录。
        return Array.ConvertAll(paths, static path => Directory.Exists(path)
            ? throw new InvalidDataException("The document picker returned a directory instead of a file.")
            : (StorageFile)new OhosStorageFile(path));
    }

    public override async Task<StorageFile?> SaveFileAsync(FilePickerOptions options)
    {
        if (!PickerCapabilities.HasFlag(FilePickerCapabilities.SaveFile)) return null;
        string[] paths = await PickAsync(FilePickerCapabilities.SaveFile, options).ConfigureAwait(false);
        return paths.Length == 0 ? null : new OhosStorageFile(paths[0]);
    }

    public override async Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options)
    {
        if (!PickerCapabilities.HasFlag(FilePickerCapabilities.OpenFolder)) return null;
        string[] paths = await PickAsync(FilePickerCapabilities.OpenFolder, options).ConfigureAwait(false);
        return paths.Length == 0 ? null : new OhosStorageFolder(paths[0]);
    }

    static string Suffixes(FilePickerOptions options)
    {
        var suffixes = new List<string>();
        foreach (var type in options.FileTypes)
        foreach (string pattern in type.Patterns)
        {
            if (pattern is "*" or "*.*") return string.Empty;
            if (MobileFileTypeMapping.NormalizeExtension(pattern) is string ext && !suffixes.Contains("." + ext))
                suffixes.Add("." + ext);
        }
        return string.Join(';', suffixes);
    }

    Task<string[]> PickAsync(FilePickerCapabilities operation, FilePickerOptions options)
    {
        byte[] title = Utf8(options.Title);
        byte[] filters = Utf8(Suffixes(options));
        byte[] name = operation == FilePickerCapabilities.SaveFile
            ? Utf8(MobileFileTypeMapping.ResolveSuggestedFileName(options.SuggestedFileName, options.DefaultExtension))
            : Array.Empty<byte>();
        byte multiple = Bool(options.AllowMultiple);
        return DispatchPicker(() =>
        {
            unsafe
            {
                fixed (byte* t = title, f = filters, n = name)
                {
                    switch (operation)
                    {
                        case FilePickerCapabilities.OpenFile: _callbacks.OpenFiles(t, title.Length, f, filters.Length, multiple); break;
                        case FilePickerCapabilities.SaveFile: _callbacks.SaveFile(t, title.Length, n, name.Length, f, filters.Length); break;
                        case FilePickerCapabilities.OpenFolder: _callbacks.OpenFolder(t, title.Length); break;
                    }
                }
            }
        });
    }

    Task<string[]> DispatchPicker(Action open)
    {
        var request = new OhosFilePicker(this);
        lock (_pickerGate)
        {
            if (_queuedPickers is null)
            {
                request.Cancel();
                return request.Completion;
            }
            _queuedPickers.Add(request);
            RunOnMainThread(Dispatch);
        }
        return request.Completion;

        void Dispatch()
        {
            lock (_pickerGate)
            {
                // 取出请求、登记到原生回传槽和同步调用宿主期间不能穿插销毁。
                if (_queuedPickers?.Remove(request) != true || !request.Start()) return;
                open();
                request.CheckAccepted();
            }
        }
    }

    internal void DisposeFilePickers()
    {
        lock (_pickerGate)
        {
            if (_queuedPickers is null) return;
            foreach (var request in _queuedPickers) request.Cancel();
            _queuedPickers = null;
            OhosFilePicker.CancelActive(this);
        }
    }
}

// 宿主回调表的三个选择器槽位没有请求号。ArkTS 在发起异步操作前同步领取编号，
// 主线程回调退出时即可识别缺少回传的宿主，用户选择文件的过程不设超时。
internal sealed class OhosFilePicker(OhosHostCallbacksBridge owner)
{
    static int s_nextId;
    static OhosFilePicker? s_pending;
    readonly OhosHostCallbacksBridge _owner = owner;
    readonly TaskCompletionSource<string[]> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _id;

    internal Task<string[]> Completion => _source.Task;

    internal bool Start()
    {
        if (Interlocked.CompareExchange(ref s_pending, this, null) is null) return true;
        _source.SetException(new InvalidOperationException("A document picker is already open."));
        return false;
    }

    internal void CheckAccepted()
    {
        if (_id == 0 && Interlocked.CompareExchange(ref s_pending, null, this) == this)
            _source.SetException(new NotSupportedException("The host did not accept the document picker request."));
    }

    internal void Cancel() => _source.SetCanceled();

    internal static void CancelActive(OhosHostCallbacksBridge owner)
    {
        var request = Volatile.Read(ref s_pending);
        if (request?._owner == owner && Interlocked.CompareExchange(ref s_pending, null, request) == request)
            request.Cancel();
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_begin_file_picker", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static int Begin()
    {
        var request = Volatile.Read(ref s_pending);
        if (request is null || request._id != 0) return 0;
        int id = Interlocked.Increment(ref s_nextId);
        request._id = id;
        return id;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_file_picker_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe byte Result(int id, byte* json, int length, int errorCode)
    {
        var request = Volatile.Read(ref s_pending);
        if (id == 0 || request?._id != id || Interlocked.CompareExchange(ref s_pending, null, request) != request)
            return 0;

        try
        {
            if (errorCode != 0) throw new IOException($"DocumentViewPicker failed (code {errorCode}).");
            if (json == null || length <= 0) throw new InvalidDataException("Missing document picker result.");
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(json, length));
            var paths = new string[doc.RootElement.GetArrayLength()];
            int i = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string? path = item.GetString();
                if (path is null || !path.StartsWith('/') || path.Contains('\0'))
                    throw new InvalidDataException("Invalid document picker path.");
                paths[i++] = path;
            }
            request._source.SetResult(paths);
        }
        catch (Exception e)
        {
            request._source.SetException(e);
        }
        return 1;
    }
}
