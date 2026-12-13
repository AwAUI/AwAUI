using System;
using System.Collections.Generic;
using AwAUI.Mvvm;

namespace AwAUIMvvmApp.ViewModels;

public sealed record CatalogItem(int Id, string Name, string Category);

/// <summary>
/// 强类型、NativeAOT 友好的 ViewModel：搭配 <see cref="ObservableStateAdapter.For{TSource, T}"/> 桥接到视图并在 <c>OnUnmount</c> 释放。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    readonly List<CatalogItem> _all = new();
    string _query = string.Empty;
    IReadOnlyList<CatalogItem> _filtered = Array.Empty<CatalogItem>();

    public MainViewModel()
    {
        for (int i = 1; i <= 500; i++)
            _all.Add(new CatalogItem(i, $"Record #{i:000}", i % 2 == 0 ? "Core" : "Plugin"));
        ApplyFilter();
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
                ApplyFilter();
        }
    }

    public IReadOnlyList<CatalogItem> Filtered
    {
        get => _filtered;
        private set => SetProperty(ref _filtered, value);
    }

    void ApplyFilter()
    {
        string q = _query.Trim();
        if (q.Length == 0)
        {
            Filtered = _all.ToArray();
            return;
        }
        var list = new List<CatalogItem>();
        foreach (var item in _all)
        {
            if (item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || item.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
                list.Add(item);
        }
        Filtered = list;
    }
}
