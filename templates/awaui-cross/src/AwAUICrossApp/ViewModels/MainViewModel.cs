using AwAUI.Mvvm;

namespace AwAUICrossApp.ViewModels;

/// <summary>
/// 跨端示例 ViewModel：搭配 <see cref="ObservableStateAdapter.For{TSource, T}"/> 使用并在 <c>OnUnmount()</c> 释放，避免长生命周期 VM 订阅泄漏。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    int _counter;

    public int Counter
    {
        get => _counter;
        set => SetProperty(ref _counter, value);
    }
}
