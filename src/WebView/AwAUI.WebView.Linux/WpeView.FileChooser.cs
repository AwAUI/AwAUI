using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal sealed partial class WpeView
{
    IntPtr _chooser;

    internal unsafe void ChooseFiles(IntPtr request)
    {
        if (_disposed || _chooser != IntPtr.Zero || !_geometry.IsVisible || _window.StorageProvider is not { } provider)
        {
            webkit_file_chooser_request_cancel(request);
            return;
        }

        _chooser = g_object_ref(request);
        try
        {
            var options = new FilePickerOptions { AllowMultiple = webkit_file_chooser_request_get_select_multiple(request) != 0 };
            byte** types = webkit_file_chooser_request_get_mime_types(request);
            if (types != null && types[0] != null)
            {
                var filter = new FilePickerFileType(ReadUtf8(types[0]));
                for (int i = 0; i < 64 && types[i] != null; i++)
                    filter.MimeTypes.Add(ReadUtf8(types[i]));
                options.FileTypes.Add(filter);
            }
            _ = ChooseFilesAsync(provider, options);
        }
        catch (Exception ex)
        {
            LogFailure(ex.Message);
            CancelFileChooser();
        }
    }

    async Task ChooseFilesAsync(StorageProvider provider, FilePickerOptions options)
    {
        IReadOnlyList<StorageFile>? files = null;
        try { files = await provider.OpenFilesAsync(options).ConfigureAwait(false); }
        catch (Exception ex) { LogFailure(ex.Message); }
        _window.HostPlatform.Dispatcher.Post(() => CompleteFileChooser(files));
    }

    void CancelFileChooser() => CompleteFileChooser(null);

    unsafe void CompleteFileChooser(IReadOnlyList<StorageFile>? files)
    {
        if (_chooser == IntPtr.Zero) return;
        IntPtr request = _chooser;
        _chooser = IntPtr.Zero;
        try
        {
            if (_disposed || _window.IsClosed || files is not { Count: > 0 })
            {
                webkit_file_chooser_request_cancel(request);
                return;
            }

            // WebKit 在调用期间复制以 NULL 结尾的路径数组。
            var paths = new IntPtr[files.Count + 1];
            try
            {
                for (int i = 0; i < files.Count; i++)
                    paths[i] = Marshal.StringToCoTaskMemUTF8(files[i].Path);
                fixed (IntPtr* names = paths)
                    webkit_file_chooser_request_select_files(request, names);
            }
            finally
            {
                foreach (var path in paths) Marshal.FreeCoTaskMem(path);
            }
        }
        finally { g_object_unref(request); }
    }
}
