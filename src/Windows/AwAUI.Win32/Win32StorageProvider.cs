using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 文件与目录选择器（design/04「文件对话框」）。文件打开、文件保存与目录选择均优先使用现代 Vista+ COM Common Item Dialog
/// （<c>IFileOpenDialog</c> / <c>IFileSaveDialog</c>，含左侧导航栏与搜索框，纯手写 COM vtable、无反射、NativeAOT 友好），
/// 仅在 COM 对话框创建失败时回退到经典的 comdlg32（<c>GetOpenFileNameW</c> / <c>GetSaveFileNameW</c>）与 shell32（<c>SHBrowseForFolderW</c>）。
/// 当 UI 线程未处于 STA（例如外部宿主遗漏 <c>[STAThread]</c> 导致 <c>OleInitialize</c> 返回 <c>RPC_E_CHANGED_MODE</c>）时，
/// 自动在专用 STA 线程上弹出模态对话框并在结束后恢复所有者窗口，避免静默失败。
/// 所有路径都经过绝对路径与长度/控制字符校验，坏输入返回 null / 空列表而不是抛异常。
/// </summary>
public sealed class Win32StorageProvider : StorageProvider
{
    /// <summary>打开对话框的多选缓冲区（字符数，UTF-16）。经典对话框的上限是 64K，对齐这一上限。</summary>
    const int OpenBufferChars = 65536;
    /// <summary>保存对话框缓冲区。</summary>
    const int SaveBufferChars = 32768;

    static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    static readonly Guid IidFileOpenDialog = new("D57C7288-D4AD-4768-BE02-9D969532D960");
    static readonly Guid ClsidFileSaveDialog = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");
    static readonly Guid IidFileSaveDialog = new("84BCCD23-5FDE-4CDB-AEA4-AF64B83D78AB");

    // FILEOPENDIALOGOPTIONS (shobjidl_core.h)
    const uint FOS_OVERWRITEPROMPT = 0x00000002;
    const uint FOS_NOCHANGEDIR = 0x00000008;
    const uint FOS_PICKFOLDERS = 0x00000020;
    const uint FOS_FORCEFILESYSTEM = 0x00000040;
    const uint FOS_ALLOWMULTISELECT = 0x00000200;
    const uint FOS_PATHMUSTEXIST = 0x00000800;
    const uint FOS_FILEMUSTEXIST = 0x00001000;

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct COMDLG_FILTERSPEC
    {
        public char* pszName;
        public char* pszSpec;
    }

    // SIGDN (shobjidl_core.h)
    const uint SIGDN_FILESYSPATH = 0x80058000;

    // HRESULT_FROM_WIN32(ERROR_CANCELLED)
    const int HR_ERROR_CANCELLED = unchecked((int)0x800704C7);

    readonly Win32Platform _platform;

    internal Win32StorageProvider(Win32Platform platform) => _platform = platform;

    public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
    {
        var opt = options ?? new FilePickerOptions();
        return RunDialogAsync("AwAUI.Win32.OpenFileDialog", owner => ShowOpenFilesDialogSta(owner, opt));
    }

    public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options)
    {
        var opt = options ?? new FilePickerOptions();
        return RunDialogAsync("AwAUI.Win32.SaveFileDialog", owner => ShowSaveFileDialogSta(owner, opt));
    }

    public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options)
    {
        var opt = options ?? new FilePickerOptions();
        string title = opt.Title ?? "Select folder";
        return RunDialogAsync("AwAUI.Win32.FolderDialog", owner => ShowFolderDialogSta(owner, title));
    }

    public override Task<StorageFile?> TryGetFileFromPathAsync(string path)
    {
        if (!Win32Path.IsSafeAbsolutePath(path)) return Task.FromResult<StorageFile?>(null);
        return Task.Run<StorageFile?>(() =>
        {
            try { return File.Exists(path) ? new Win32StorageFile(path) : null; }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        });
    }

    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path)
    {
        if (!Win32Path.IsSafeAbsolutePath(path)) return Task.FromResult<StorageFolder?>(null);
        return Task.Run<StorageFolder?>(() =>
        {
            try { return Directory.Exists(path) ? new Win32StorageFolder(path) : null; }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        });
    }

    static unsafe IReadOnlyList<StorageFile> ShowOpenFilesDialogSta(IntPtr owner, FilePickerOptions options)
    {
        if (TryShowModernOpenFilesDialog(owner, options, out var files))
            return files;
        return ShowLegacyOpenFiles(owner, options);
    }

    static unsafe StorageFile? ShowSaveFileDialogSta(IntPtr owner, FilePickerOptions options)
    {
        if (TryShowModernSaveFileDialog(owner, options, out var file))
            return file;
        return ShowLegacySaveFile(owner, options);
    }

    static unsafe IReadOnlyList<StorageFile> ShowLegacyOpenFiles(IntPtr owner, FilePickerOptions options)
    {
        var buffer = new char[OpenBufferChars];
        string filter = Win32Dialogs.BuildFilter(options.FileTypes);
        string title = options.Title ?? "Open";
        bool multiple = options.AllowMultiple;

        fixed (char* pFile = buffer)
        fixed (char* pFilter = filter)
        fixed (char* pTitle = title)
        {
            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)sizeof(OPENFILENAMEW),
                hwndOwner = owner,
                lpstrFilter = pFilter,
                nFilterIndex = 1,
                lpstrFile = pFile,
                nMaxFile = (uint)buffer.Length,
                lpstrTitle = pTitle,
                Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR |
                        (multiple ? OFN_ALLOWMULTISELECT : 0),
            };
            try
            {
                if (Comdlg32.GetOpenFileNameW(&ofn) == 0) return Array.Empty<StorageFile>();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return Array.Empty<StorageFile>();
            }
        }
        return ToFiles(Win32Dialogs.ParseOpenPaths(buffer, multiple));
    }

    static IReadOnlyList<StorageFile> ToFiles(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return Array.Empty<StorageFile>();
        var files = new List<StorageFile>(paths.Count);
        foreach (string path in paths) files.Add(new Win32StorageFile(path));
        return files;
    }

    static unsafe StorageFile? ShowLegacySaveFile(IntPtr owner, FilePickerOptions options)
    {
        var buffer = new char[SaveBufferChars];
        string filter = Win32Dialogs.BuildFilter(options.FileTypes);
        string title = options.Title ?? "Save";
        string suggested = SuggestedName(options.SuggestedFileName);
        string? extension = DefaultExtension(options.DefaultExtension);
        if (suggested.Length > 0) suggested.CopyTo(0, buffer, 0, Math.Min(suggested.Length, buffer.Length - 1));

        fixed (char* pFile = buffer)
        fixed (char* pFilter = filter)
        fixed (char* pTitle = title)
        {
            try
            {
                if (extension is not null)
                {
                    fixed (char* e = extension)
                    {
                        if (!SaveDialog(pFile, pFilter, pTitle, e, owner)) return null;
                    }
                }
                else if (!SaveDialog(pFile, pFilter, pTitle, null, owner))
                {
                    return null;
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }

        int end = IndexOfNul(buffer, 0);
        if (end <= 0) return null;
        string path = new string(buffer, 0, end);
        return Win32Path.IsSafeAbsolutePath(path) ? new Win32StorageFile(path) : null;
    }

    /// <summary>调用 GetSaveFileNameW；取消/失败返回 false。指针参数已由调用方固定。</summary>
    static unsafe bool SaveDialog(char* pFile, char* pFilter, char* pTitle, char* pExt, IntPtr owner)
    {
        var ofn = new OPENFILENAMEW
        {
            lStructSize = (uint)sizeof(OPENFILENAMEW),
            hwndOwner = owner,
            lpstrFilter = pFilter,
            nFilterIndex = 1,
            lpstrFile = pFile,
            nMaxFile = SaveBufferChars,
            lpstrTitle = pTitle,
            lpstrDefExt = pExt,
            Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR,
        };
        return Comdlg32.GetSaveFileNameW(&ofn) != 0;
    }

    Task<T> RunDialogAsync<T>(string threadName, Func<IntPtr, T> showSta)
    {
        if (_platform.Dispatcher.CheckAccess())
            return RunDialogOnUiThreadAsync(threadName, showSta);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform.Dispatcher.Post(() =>
        {
            RunDialogOnUiThreadAsync(threadName, showSta).ContinueWith(
                static (t, state) =>
                {
                    var sink = (TaskCompletionSource<T>)state!;
                    if (t.IsFaulted) sink.TrySetException(t.Exception!.InnerException ?? t.Exception);
                    else if (t.IsCanceled) sink.TrySetCanceled();
                    else sink.TrySetResult(t.Result);
                },
                tcs,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        });
        return tcs.Task;
    }

    Task<T> RunDialogOnUiThreadAsync<T>(string threadName, Func<IntPtr, T> showSta)
    {
        IntPtr owner = Owner();

        if (_platform.EnsureOleInitialized())
        {
            try
            {
                return Task.FromResult(showSta(owner));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return Task.FromException<T>(e);
            }
        }

        // UI 线程处于 MTA（宿主未标注 [STAThread]）：不能在 MTA 线程调用 IFileOpenDialog / IFileSaveDialog / BIF_USENEWUI。
        // 异步启动专用 STA 线程弹出对话框，期间暂时禁用所有者窗口维持模态而不阻塞 UI 线程消息泵。
        return RunDialogOnDedicatedStaThreadAsync(owner, threadName, showSta);
    }

    Task<T> RunDialogOnDedicatedStaThreadAsync<T>(IntPtr owner, string threadName, Func<IntPtr, T> showSta)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool disabledOwner = false;
        if (owner != IntPtr.Zero && User32.IsWindow(owner) != 0)
        {
            User32.EnableWindow(owner, 0);
            disabledOwner = true;
        }

        void RestoreOwnerAndFinish(T result, Exception? error)
        {
            void CompleteOnUi()
            {
                if (disabledOwner && owner != IntPtr.Zero && User32.IsWindow(owner) != 0)
                {
                    User32.EnableWindow(owner, 1);
                    User32.SetForegroundWindow(owner);
                }
                if (error is not null) tcs.TrySetException(error);
                else tcs.TrySetResult(result);
            }

            if (_platform.Dispatcher.CheckAccess()) CompleteOnUi();
            else _platform.Dispatcher.Post(CompleteOnUi);
        }

        var thread = new Thread(() =>
        {
            bool oleInit = false;
            try
            {
                try { oleInit = Ole32.OleInitialize(IntPtr.Zero) >= 0; }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }

                T value = showSta(owner);
                RestoreOwnerAndFinish(value, null);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                RestoreOwnerAndFinish(default!, e);
            }
            finally
            {
                if (oleInit)
                {
                    try { Ole32.OleUninitialize(); }
                    catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
                }
            }
        })
        {
            IsBackground = true,
            Name = threadName,
        };
#if NET5_0_OR_GREATER
        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.STA);
#else
        thread.SetApartmentState(ApartmentState.STA);
#endif
        thread.Start();
        return tcs.Task;
    }

    static unsafe bool TryShowModernOpenFilesDialog(IntPtr owner, FilePickerOptions options, out IReadOnlyList<StorageFile> files)
    {
        files = Array.Empty<StorageFile>();
        IntPtr dialog = IntPtr.Zero;
        IntPtr results = IntPtr.Zero;
        IntPtr singleItem = IntPtr.Zero;
        try
        {
            var clsid = ClsidFileOpenDialog;
            var iid = IidFileOpenDialog;
            int hr = Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out dialog);
            if (hr < 0 || dialog == IntPtr.Zero)
                return false;

            uint existingOptions = 0;
            _ = ComGetOptions(dialog, &existingOptions);
            uint desiredOptions = existingOptions | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST
                | (options.AllowMultiple ? FOS_ALLOWMULTISELECT : 0u);
            hr = ComSetOptions(dialog, desiredOptions);
            if (hr < 0)
                return false;

            ApplyComFileTypes(dialog, options.FileTypes);

            string title = options.Title ?? "Open";
            if (!string.IsNullOrEmpty(title))
            {
                fixed (char* pTitle = title)
                    _ = ComSetTitle(dialog, pTitle);
            }

            hr = ComShow(dialog, owner);
            if (hr == HR_ERROR_CANCELLED || hr < 0)
                return true;

            if (options.AllowMultiple)
            {
                hr = ComGetResults(dialog, &results);
                if (hr < 0 || results == IntPtr.Zero)
                    return true;

                uint count = 0;
                if (ComShellItemArrayGetCount(results, &count) < 0 || count == 0)
                    return true;

                int limit = (int)Math.Min(count, (uint)Win32Dialogs.MaxPickedFiles);
                var list = new List<StorageFile>(limit);
                for (uint i = 0; i < (uint)limit; i++)
                {
                    IntPtr item = IntPtr.Zero;
                    try
                    {
                        if (ComShellItemArrayGetItemAt(results, i, &item) >= 0 && item != IntPtr.Zero)
                        {
                            string? path = TryReadShellItemPath(item);
                            if (path is not null) list.Add(new Win32StorageFile(path));
                        }
                    }
                    finally
                    {
                        ComRelease(ref item);
                    }
                }
                files = list;
                return true;
            }

            hr = ComGetResult(dialog, &singleItem);
            if (hr >= 0 && singleItem != IntPtr.Zero)
            {
                string? path = TryReadShellItemPath(singleItem);
                if (path is not null) files = new StorageFile[] { new Win32StorageFile(path) };
            }
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            ComRelease(ref singleItem);
            ComRelease(ref results);
            ComRelease(ref dialog);
        }
    }

    static unsafe bool TryShowModernSaveFileDialog(IntPtr owner, FilePickerOptions options, out StorageFile? file)
    {
        file = null;
        IntPtr dialog = IntPtr.Zero;
        IntPtr shellItem = IntPtr.Zero;
        try
        {
            var clsid = ClsidFileSaveDialog;
            var iid = IidFileSaveDialog;
            int hr = Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out dialog);
            if (hr < 0 || dialog == IntPtr.Zero)
                return false;

            uint existingOptions = 0;
            _ = ComGetOptions(dialog, &existingOptions);
            uint desiredOptions = existingOptions | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST | FOS_OVERWRITEPROMPT;
            hr = ComSetOptions(dialog, desiredOptions);
            if (hr < 0)
                return false;

            ApplyComFileTypes(dialog, options.FileTypes);

            string title = options.Title ?? "Save";
            if (!string.IsNullOrEmpty(title))
            {
                fixed (char* pTitle = title)
                    _ = ComSetTitle(dialog, pTitle);
            }

            string suggested = SuggestedName(options.SuggestedFileName);
            if (suggested.Length > 0)
            {
                fixed (char* pName = suggested)
                    _ = ComSetFileName(dialog, pName);
            }

            string? extension = DefaultExtension(options.DefaultExtension);
            if (extension is not null)
            {
                fixed (char* pExt = extension)
                    _ = ComSetDefaultExtension(dialog, pExt);
            }

            hr = ComShow(dialog, owner);
            if (hr == HR_ERROR_CANCELLED || hr < 0)
                return true;

            hr = ComGetResult(dialog, &shellItem);
            if (hr >= 0 && shellItem != IntPtr.Zero)
            {
                string? path = TryReadShellItemPath(shellItem);
                if (path is not null) file = new Win32StorageFile(path);
            }
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            ComRelease(ref shellItem);
            ComRelease(ref dialog);
        }
    }

    static unsafe void ApplyComFileTypes(IntPtr dialog, IList<FilePickerFileType> fileTypes)
    {
        var pairs = Win32Dialogs.BuildFilterSpecs(fileTypes);
        if (pairs.Length == 0) return;

        var handles = new GCHandle[pairs.Length * 2];
        var specs = new COMDLG_FILTERSPEC[pairs.Length];
        int pinned = 0;
        try
        {
            for (int i = 0; i < pairs.Length; i++)
            {
                var hName = GCHandle.Alloc(pairs[i].Name, GCHandleType.Pinned);
                handles[pinned++] = hName;
                var hSpec = GCHandle.Alloc(pairs[i].Spec, GCHandleType.Pinned);
                handles[pinned++] = hSpec;
                specs[i] = new COMDLG_FILTERSPEC
                {
                    pszName = (char*)hName.AddrOfPinnedObject(),
                    pszSpec = (char*)hSpec.AddrOfPinnedObject(),
                };
            }
            fixed (COMDLG_FILTERSPEC* pSpecs = specs)
            {
                if (ComSetFileTypes(dialog, (uint)specs.Length, pSpecs) >= 0)
                    _ = ComSetFileTypeIndex(dialog, 1);
            }
        }
        finally
        {
            for (int i = 0; i < pinned; i++)
                handles[i].Free();
        }
    }

    static unsafe string? TryReadShellItemPath(IntPtr shellItem)
    {
        char* pszPath = null;
        try
        {
            int hr = ComGetDisplayName(shellItem, SIGDN_FILESYSPATH, &pszPath);
            if (hr < 0 || pszPath == null) return null;
            string path = new string(pszPath);
            return Win32Path.IsSafeAbsolutePath(path) ? path : null;
        }
        finally
        {
            if (pszPath != null) Ole32.CoTaskMemFree((IntPtr)pszPath);
        }
    }

    static unsafe StorageFolder? ShowFolderDialogSta(IntPtr owner, string title)
    {
        if (TryShowModernFolderDialog(owner, title, out var modernFolder))
            return modernFolder;
        return ShowLegacyBrowseForFolder(owner, title, useNewUi: true);
    }

    /// <summary>
    /// 使用现代 Vista/Win10/Win11 <c>IFileOpenDialog</c>（<c>FOS_PICKFOLDERS</c>）选择目录。
    /// 返回 <c>true</c> 表示对话框已创建并完成交互（用户确定或取消）；仅在 COM 创建失败时返回 <c>false</c> 以便回退。
    /// </summary>
    static unsafe bool TryShowModernFolderDialog(IntPtr owner, string title, out StorageFolder? folder)
    {
        folder = null;
        IntPtr dialog = IntPtr.Zero;
        IntPtr shellItem = IntPtr.Zero;
        char* pszPath = null;
        try
        {
            var clsid = ClsidFileOpenDialog;
            var iid = IidFileOpenDialog;
            int hr = Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out dialog);
            if (hr < 0 || dialog == IntPtr.Zero)
                return false;

            // IFileDialog::GetOptions (vtable slot 10) / SetOptions (slot 9)
            uint existingOptions = 0;
            _ = ComGetOptions(dialog, &existingOptions);
            uint desiredOptions = existingOptions | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST;
            hr = ComSetOptions(dialog, desiredOptions);
            if (hr < 0)
                return false;

            // IFileDialog::SetTitle (vtable slot 17)
            if (!string.IsNullOrEmpty(title))
            {
                fixed (char* pTitle = title)
                    _ = ComSetTitle(dialog, pTitle);
            }

            // IModalWindow::Show (vtable slot 3)
            hr = ComShow(dialog, owner);
            if (hr == HR_ERROR_CANCELLED)
                return true;
            if (hr < 0)
                return true;

            // IFileDialog::GetResult (vtable slot 20)
            hr = ComGetResult(dialog, &shellItem);
            if (hr < 0 || shellItem == IntPtr.Zero)
                return true;

            // IShellItem::GetDisplayName (vtable slot 5)
            hr = ComGetDisplayName(shellItem, SIGDN_FILESYSPATH, &pszPath);
            if (hr < 0 || pszPath == null)
                return true;

            string path = new string(pszPath);
            if (Win32Path.IsSafeAbsolutePath(path))
                folder = new Win32StorageFolder(path);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (pszPath != null) Ole32.CoTaskMemFree((IntPtr)pszPath);
            ComRelease(ref shellItem);
            ComRelease(ref dialog);
        }
    }

    static unsafe StorageFolder? ShowLegacyBrowseForFolder(IntPtr owner, string title, bool useNewUi)
    {
        var display = new char[260];
        var pathBuffer = new char[Win32Path.MaxPath];

        fixed (char* pDisplay = display)
        fixed (char* pTitle = title)
        {
            var info = new BROWSEINFOW
            {
                hwndOwner = owner,
                pszDisplayName = pDisplay,
                lpszTitle = pTitle,
                ulFlags = useNewUi ? (BIF_RETURNONLYFSDIRS | BIF_USENEWUI) : BIF_RETURNONLYFSDIRS,
            };
            IntPtr pidl;
            try
            {
                pidl = Shell32.SHBrowseForFolderW(&info);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
            if (pidl == IntPtr.Zero) return null;
            try
            {
                fixed (char* pPath = pathBuffer)
                {
                    if (Shell32.SHGetPathFromIDListW(pidl, pPath) == 0) return null;
                    int end = IndexOfNul(pathBuffer, 0);
                    if (end <= 0) return null;
                    string path = new string(pathBuffer, 0, end);
                    return Win32Path.IsSafeAbsolutePath(path) ? new Win32StorageFolder(path) : null;
                }
            }
            finally
            {
                Ole32.CoTaskMemFree(pidl);
            }
        }
    }

    // COM vtable 裸调用（无反射、NativeAOT 安全）：
    // IUnknown: 0 QI, 1 AddRef, 2 Release
    // IModalWindow: 3 Show
    // IFileDialog: 4 SetFileTypes, 5 SetFileTypeIndex, 9 SetOptions, 10 GetOptions, 15 SetFileName, 17 SetTitle, 20 GetResult, 22 SetDefaultExtension
    // IFileOpenDialog: 27 GetResults
    // IShellItemArray: 7 GetCount, 8 GetItemAt
    // IShellItem: 5 GetDisplayName
    static unsafe IntPtr VtableSlot(IntPtr obj, int index) => ((IntPtr*)*(IntPtr*)obj)[index];

    static unsafe void ComRelease(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        IntPtr p = obj;
        obj = IntPtr.Zero;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)VtableSlot(p, 2))(p);
    }

    static unsafe int ComShow(IntPtr dialog, IntPtr hwndOwner) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)VtableSlot(dialog, 3))(dialog, hwndOwner);

    static unsafe int ComSetFileTypes(IntPtr dialog, uint cFileTypes, COMDLG_FILTERSPEC* rgFilterSpec) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, COMDLG_FILTERSPEC*, int>)VtableSlot(dialog, 4))(dialog, cFileTypes, rgFilterSpec);

    static unsafe int ComSetFileTypeIndex(IntPtr dialog, uint iFileType) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)VtableSlot(dialog, 5))(dialog, iFileType);

    static unsafe int ComSetOptions(IntPtr dialog, uint fos) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)VtableSlot(dialog, 9))(dialog, fos);

    static unsafe int ComGetOptions(IntPtr dialog, uint* pfos) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)VtableSlot(dialog, 10))(dialog, pfos);

    static unsafe int ComSetFileName(IntPtr dialog, char* name) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, char*, int>)VtableSlot(dialog, 15))(dialog, name);

    static unsafe int ComSetTitle(IntPtr dialog, char* title) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, char*, int>)VtableSlot(dialog, 17))(dialog, title);

    static unsafe int ComGetResult(IntPtr dialog, IntPtr* ppsi) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtableSlot(dialog, 20))(dialog, ppsi);

    static unsafe int ComSetDefaultExtension(IntPtr dialog, char* ext) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, char*, int>)VtableSlot(dialog, 22))(dialog, ext);

    static unsafe int ComGetResults(IntPtr openDialog, IntPtr* ppenum) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtableSlot(openDialog, 27))(openDialog, ppenum);

    static unsafe int ComShellItemArrayGetCount(IntPtr array, uint* pdwNumItems) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)VtableSlot(array, 7))(array, pdwNumItems);

    static unsafe int ComShellItemArrayGetItemAt(IntPtr array, uint dwIndex, IntPtr* ppsi) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VtableSlot(array, 8))(array, dwIndex, ppsi);

    static unsafe int ComGetDisplayName(IntPtr shellItem, uint sigdnName, char** ppszName) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, char**, int>)VtableSlot(shellItem, 5))(shellItem, sigdnName, ppszName);

    static int IndexOfNul(char[] buffer, int start) =>
        start < 0 || start >= buffer.Length ? -1 : Array.IndexOf(buffer, '\0', start);

    static string SuggestedName(string? name)
    {
        if (name is null || name.Length == 0) return "";
        int nul = name.IndexOf('\0');
        if (nul >= 0) name = name.Substring(0, nul);
        for (int i = 0; i < name.Length; i++)
            if (char.IsControl(name[i])) return "";
        try { name = Path.GetFileName(name); }
        catch (Exception) { return ""; }
        return name is null ? "" : name.Length > 255 ? name.Substring(0, 255) : name;
    }

    static string? DefaultExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        string value = extension!.Trim().TrimStart('.');
        if (value.Length == 0 || value.Length > 64) return null;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')) return null;
        }
        return value;
    }

    IntPtr Owner()
    {
        var hwnd = User32.GetActiveWindow();
        if (hwnd != IntPtr.Zero && hwnd != _platform.MessageWindow && User32.IsWindow(hwnd) != 0)
            return hwnd;

        var windows = _platform.Windows;
        for (int i = 0; i < windows.Count; i++)
        {
            var candidate = windows[i].Handle;
            if (candidate != IntPtr.Zero && windows[i].IsVisible && User32.IsWindow(candidate) != 0)
                return candidate;
        }
        for (int i = 0; i < windows.Count; i++)
        {
            var candidate = windows[i].Handle;
            if (candidate != IntPtr.Zero && User32.IsWindow(candidate) != 0)
                return candidate;
        }
        return IntPtr.Zero;
    }
}

/// <summary>System.IO 之上的文件句柄。</summary>
internal sealed class Win32StorageFile : StorageFile
{
    public Win32StorageFile(string path)
    {
        Path = path;
        Name = GetName(path);
    }

    public override string Name { get; }
    public override string Path { get; }

    static string GetName(string path)
    {
        try
        {
            string name = System.IO.Path.GetFileName(path);
            return name.Length == 0 ? path : name;
        }
        catch (Exception)
        {
            return path;
        }
    }

    public override Task<Stream> OpenReadAsync() =>
        Task.Run<Stream>(() => new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read));

    public override Task<Stream> OpenWriteAsync() =>
        Task.Run<Stream>(() => new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None));

    public override Task<long> GetSizeAsync() => Task.Run(() =>
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists ? info.Length : -1L;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return -1L;
        }
    });
}

/// <summary>System.IO 之上的目录句柄。</summary>
internal sealed class Win32StorageFolder : StorageFolder
{
    public Win32StorageFolder(string path)
    {
        Path = path;
        Name = GetName(path);
    }

    public override string Name { get; }
    public override string Path { get; }

    static string GetName(string path)
    {
        try
        {
            string trimmed = path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            string name = System.IO.Path.GetFileName(trimmed);
            return name.Length == 0 ? path : name;
        }
        catch (Exception)
        {
            return path;
        }
    }

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() => Task.Run<IReadOnlyList<StorageFile>>(() =>
    {
        var files = new List<StorageFile>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(Path))
            {
                if (files.Count >= 100000) break;
                files.Add(new Win32StorageFile(path));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
        return files;
    });

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync() => Task.Run<IReadOnlyList<StorageFolder>>(() =>
    {
        var folders = new List<StorageFolder>();
        try
        {
            foreach (string path in Directory.EnumerateDirectories(Path))
            {
                if (folders.Count >= 100000) break;
                folders.Add(new Win32StorageFolder(path));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
        return folders;
    });
}
