using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

[Collection(nameof(OhosAppBuilderCollection))]
public sealed class HarmonyOsFilePickerTests
{
    static int s_id;
    static bool s_folderCalled;
    static string? s_filters, s_suggestedName;
    static byte s_multiple;

    static unsafe OhosHostCallbacksBridge Bridge() => new(new OhosHostCallbacks
    {
        OpenFiles = &Open,
        SaveFile = &Save,
        OpenFolder = &Folder,
    });

    static unsafe int Begin()
    {
        delegate* unmanaged[Cdecl]<int> begin = &OhosFilePicker.Begin;
        return begin();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void Open(byte* title, int tl, byte* filters, int fl, byte multiple)
    {
        s_multiple = multiple;
        s_filters = fl == 0 ? "" : Encoding.UTF8.GetString(filters, fl);
        s_id = Begin();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void Save(byte* title, int tl, byte* name, int nl, byte* filters, int fl)
    {
        s_suggestedName = Encoding.UTF8.GetString(name, nl);
        s_id = Begin();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void Folder(byte* title, int tl)
    {
        s_folderCalled = true;
        s_id = Begin();
    }

    static unsafe bool Reply(int id, string json, int code = 0)
    {
        delegate* unmanaged[Cdecl]<int, byte*, int, int, byte> result = &OhosFilePicker.Result;
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        fixed (byte* p = bytes) return result(id, p, bytes.Length, code) != 0;
    }

    [Fact]
    public async Task File_picker_maps_multiple_files_save_and_folder_through_native_callbacks()
    {
        var provider = new OhosStorageProvider(Bridge());
        var options = new FilePickerOptions { AllowMultiple = true, SuggestedFileName = "报告", DefaultExtension = "txt" };
        options.FileTypes.Add(new FilePickerFileType("文档") { Patterns = { "*.txt", "*.md" } });
        var open = provider.PickFilesAsync(options);
        Assert.False(open.IsCompleted);
        Assert.Equal(1, s_multiple);
        Assert.Equal(".txt;.md", s_filters);
        Assert.True(Reply(s_id, """["/docs/测试 1.txt","/docs/a;b.md"]"""));
        var files = await open;
        Assert.Equal(PickerStatus.Ok, files.Status);
        Assert.Equal(new[] { "测试 1.txt", "a;b.md" }, files.Value!.Select(f => f.Name));

        var save = provider.PickSaveFileAsync(options);
        Assert.Equal("报告.txt", s_suggestedName);
        Assert.True(Reply(s_id, """["/docs/报告.txt"]"""));
        Assert.Equal("/docs/报告.txt", (await save).Value!.Path);
        var folder = provider.PickFolderAsync(options);
        Assert.True(Reply(s_id, """["/docs/资料"]"""));
        Assert.Equal("资料", (await folder).Value!.Name);
    }

    [Fact]
    public async Task File_picker_rejects_a_directory_returned_as_a_file()
    {
        var provider = new OhosStorageProvider(Bridge());
        var open = provider.PickFilesAsync(new() { AllowMultiple = true });
        Assert.True(Reply(s_id, """["/"]"""));
        var result = await open;
        Assert.Equal(PickerStatus.Failed, result.Status);
        Assert.IsType<InvalidDataException>(result.Error);
    }

    [Fact]
    public async Task Cancellation_errors_and_late_results_are_distinct()
    {
        var provider = new OhosStorageProvider(Bridge());
        var open = provider.PickFilesAsync(new());
        int prior = s_id;
        Assert.Equal(PickerStatus.Failed, (await provider.PickFolderAsync(new())).Status);
        Assert.True(Reply(prior, "[]"));
        Assert.Equal(PickerStatus.Cancelled, (await open).Status);
        var save = provider.PickSaveFileAsync(new());
        Assert.False(Reply(prior, """["/docs/obsolete"]"""));
        Assert.False(save.IsCompleted);
        Assert.True(Reply(s_id, "[]", 13900042));
        var failure = await save;
        Assert.Equal(PickerStatus.Failed, failure.Status);
        Assert.Contains("13900042", failure.Error!.Message);
        var folder = provider.PickFolderAsync(new());
        Assert.True(Reply(s_id, """["relative"]"""));
        Assert.Equal(PickerStatus.Failed, (await folder).Status);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void NoResultChannel(byte* title, int tl) { }

    [Fact]
    public async Task Host_without_result_channel_does_not_leave_a_pending_task()
    {
        OhosHostCallbacks callbacks;
        unsafe { callbacks = new OhosHostCallbacks { OpenFolder = &NoResultChannel }; }
        var provider = new OhosStorageProvider(new OhosHostCallbacksBridge(callbacks));
        var task = provider.PickFolderAsync(new());
        Assert.True(task.IsCompleted);
        Assert.Equal(PickerStatus.Unsupported, (await task).Status);
        Assert.Equal(FilePickerCapabilities.OpenFolder, provider.Capabilities);
    }

    [Fact]
    public async Task Platform_disposal_releases_pending_picker_and_missing_handlers_are_unsupported()
    {
        var platform = new OhosPlatform(Bridge());
        var pending = platform.StorageProvider!.PickFolderAsync(new());
        platform.Dispose();
        Assert.Equal(PickerStatus.Cancelled, (await pending).Status);
        Assert.False(Reply(s_id, "[]"));
        var missing = new OhosStorageProvider(new OhosHostCallbacksBridge(new OhosHostCallbacks()));
        Assert.False(missing.IsSupported);
        Assert.Equal(PickerStatus.Unsupported, (await missing.PickFilesAsync(new())).Status);
    }

    static Task<PickerResult<StorageFolder>> QueueFolderPicker(OhosPlatform platform)
    {
        s_id = 0;
        s_folderCalled = false;
        Task<PickerResult<StorageFolder>>? pending = null;
        var worker = new Thread(() => pending = platform.StorageProvider!.PickFolderAsync(new()));
        worker.Start();
        worker.Join(); // 只等后台线程完成投递，主线程尚未排空队列。
        Assert.False(s_folderCalled);
        Assert.False(pending!.IsCompleted);
        return pending;
    }

    [Fact]
    public async Task Disposal_cancels_queued_picker_without_draining_dispatcher()
    {
        var platform = new OhosPlatform(Bridge());
        var pending = QueueFolderPicker(platform);
        platform.Dispose();

        Assert.Equal(PickerStatus.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(1))).Status);
    }

    [Fact]
    public async Task Draining_dispatcher_after_disposal_does_not_invoke_queued_picker()
    {
        var platform = new OhosPlatform(Bridge());
        var pending = QueueFolderPicker(platform);
        platform.Dispose();

        try
        {
            platform.DrainDispatcher();
            Assert.Equal(0, s_id);
            Assert.False(s_folderCalled);
            var afterDisposal = platform.StorageProvider!.PickFolderAsync(new());
            Assert.False(s_folderCalled);
            Assert.Equal(PickerStatus.Cancelled, (await afterDisposal.WaitAsync(TimeSpan.FromSeconds(1))).Status);
            Assert.Equal(PickerStatus.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(1))).Status);
        }
        finally
        {
            if (s_id != 0) Reply(s_id, "[]");
        }
    }
}
