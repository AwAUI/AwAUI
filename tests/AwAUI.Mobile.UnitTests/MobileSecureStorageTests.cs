using AwAUI.Mobile;

namespace AwAUI.Mobile.UnitTests;

public class MobileSecureStorageTests
{
    // 模拟系统存储复制输入、每次读取返回独立缓冲区的语义。
    sealed class Store(Dictionary<string, byte[]> items) : MobileSecureStorage
    {
        public Action? BeforeWrite { get; init; }
        public byte[]? LastBuffer { get; private set; }

        protected override byte[]? Read(string id) =>
            LastBuffer = items.TryGetValue(id, out var data) ? data.ToArray() : null;

        protected override void Write(string id, byte[] value)
        {
            LastBuffer = value;
            BeforeWrite?.Invoke();
            items[id] = value.ToArray();
        }

        protected override bool Remove(string id) => items.Remove(id);
        protected override void Clear() => items.Clear();
    }

    [Fact]
    public async Task Keys_are_opaque_path_safe_and_stable_across_instances()
    {
        var items = new Dictionary<string, byte[]>();
        var first = new Store(items);
        var second = new Store(items);
        string[] keys = ["../a/b", "A", "a", "凭据", "a\0b", new string('x', 4096)];
        foreach (string key in keys)
            await first.SetAsync(key, key);
        Assert.Equal(keys.Length, items.Count);
        Assert.All(items.Keys, id => Assert.Matches("^[0-9A-F]{64}$", id));
        foreach (string key in keys)
            Assert.Equal(key, await second.GetAsync(key));
    }

    [Fact]
    public async Task Distinguishes_empty_and_missing_and_clears_items_from_a_previous_instance()
    {
        var items = new Dictionary<string, byte[]>();
        var first = new Store(items);
        await first.SetAsync("empty", "");
        await first.SetAsync("other", "before");
        await first.SetAsync("other", "更新 🔐");
        var second = new Store(items);
        Assert.Equal("", await second.GetAsync("empty"));
        Assert.True(await second.RemoveAsync("empty"));
        Assert.False(await second.RemoveAsync("empty"));
        Assert.Null(await second.GetAsync("empty"));
        Assert.Equal("更新 🔐", await second.GetAsync("other"));
        await second.ClearAsync();
        await second.ClearAsync();
        Assert.Null(await first.GetAsync("other"));
    }

    [Fact]
    public async Task Invalid_arguments_are_rejected_before_storage_access()
    {
        var items = new Dictionary<string, byte[]>();
        var store = new Store(items);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.GetAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync("", "value"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveAsync(""));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SetAsync("key", null!));
        Assert.Empty(items);
    }

    [Fact]
    public async Task A_failed_write_keeps_the_previous_value_and_clears_temporary_buffers()
    {
        var items = new Dictionary<string, byte[]>();
        var store = new Store(items);
        await store.SetAsync("key", "original");
        Assert.All(store.LastBuffer!, b => Assert.Equal(0, b));
        var failing = new Store(items) { BeforeWrite = () => throw new IOException() };
        await Assert.ThrowsAsync<IOException>(() => failing.SetAsync("key", "replacement"));
        Assert.All(failing.LastBuffer!, b => Assert.Equal(0, b));
        Assert.Equal("original", await store.GetAsync("key"));
        Assert.All(store.LastBuffer!, b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task Pre_cancelled_operations_leave_existing_data_untouched()
    {
        var store = new Store(new());
        await store.SetAsync("key", "original");
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetAsync("key", cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SetAsync("key", "new", cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RemoveAsync("key", cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ClearAsync(cancelled));
        Assert.Equal("original", await store.GetAsync("key"));
    }

    [Fact]
    public async Task Cancellation_while_waiting_does_not_interrupt_a_native_write_or_touch_other_items()
    {
        var items = new Dictionary<string, byte[]>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var first = new Store(items)
        {
            BeforeWrite = () =>
            {
                started.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            },
        };
        var second = new Store(items);
        using var source = new CancellationTokenSource();
        Task write = first.SetAsync("key", "value", source.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task clear = second.ClearAsync(source.Token);
            Assert.False(clear.IsCompleted);
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clear);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.RemoveAsync("key", source.Token));
        }
        finally
        {
            release.Set();
            await write;
        }
        Assert.Equal("value", await second.GetAsync("key"));
    }
}
