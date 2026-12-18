using System;
using System.Collections.Generic;
using AwAUI.Svg;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 已解析静态 SVG 的有界内存缓存（仅用于开发时热重载）。生成代码以后可用
/// <see cref="GetOrParse(string, Func{string, SvgDocument})"/> 取代每个文件里的静态 <c>__svgN</c> 字段：
/// 同一段 XML 只解析一次，元数据更新时由 <see cref="AwAuiMetadataUpdateHandler.ClearCache"/> 清空，
/// 避免 EnC 无法替换只读静态字段导致内联 <c>&lt;svg&gt;</c> 内容过期。
/// </summary>
/// <remarks>线程安全。命中路径只做一次字典查找；未命中才会调用解析工厂。按最近最少使用淘汰。</remarks>
public static class SvgDocumentCache
{
    sealed class Entry(string xml, SvgDocument document)
    {
        public string Xml { get; } = xml;
        public SvgDocument Document { get; } = document;
    }

    /// <summary>默认缓存条目上限。</summary>
    public const int DefaultCapacity = 128;

    static readonly object s_gate = new();
    static readonly Dictionary<string, LinkedListNode<Entry>> s_entries = new(StringComparer.Ordinal);
    static readonly LinkedList<Entry> s_lru = new();

    static int s_capacity = DefaultCapacity;

    /// <summary>缓存容量上限（条目数）。调小后会立即丢弃最久未使用的条目；最小为 1。</summary>
    public static int Capacity
    {
        get
        {
            lock (s_gate)
                return s_capacity;
        }
        set
        {
            lock (s_gate)
            {
                s_capacity = value < 1 ? 1 : value;
                TrimLocked();
            }
        }
    }

    /// <summary>当前缓存的文档数量。</summary>
    public static int Count
    {
        get
        {
            lock (s_gate)
                return s_entries.Count;
        }
    }

    /// <summary>尝试读取已缓存的文档；命中时更新其最近使用顺序。</summary>
    public static bool TryGet(string xml, out SvgDocument? document)
    {
        if (xml is null) throw new ArgumentNullException(nameof(xml));

        lock (s_gate)
        {
            if (!s_entries.TryGetValue(xml, out var node))
            {
                document = null;
                return false;
            }

            s_lru.Remove(node);
            s_lru.AddFirst(node);
            document = node.Value.Document;
            return true;
        }
    }

    /// <summary>
    /// 读取 <paramref name="xml"/> 对应的已解析文档；未命中时调用 <paramref name="factory"/>（默认以 <see cref="ImagingSvgImageResolver.DefaultOptions"/> 调用 <see cref="SvgDocument.Parse(string, SvgParseOptions)"/>）
    /// 并写入缓存。解析在锁外进行，同一段 XML 的并发未命中最多各自解析一次，最终缓存只保留一份。
    /// </summary>
    public static SvgDocument GetOrParse(string xml, Func<string, SvgDocument>? factory = null)
    {
        if (xml is null) throw new ArgumentNullException(nameof(xml));
        if (TryGet(xml, out var cached))
            return cached!;

        // 与非热重载生成路径一致：用 ImagingSvgImageResolver 的默认选项，内联 <image> 的 data: 位图才能显示
        var parsed = factory is not null ? factory(xml) : SvgDocument.Parse(xml, ImagingSvgImageResolver.DefaultOptions);

        lock (s_gate)
        {
            // 解析期间可能已有别的线程写入：保留先到的那份，保证同一 XML 共享同一个文档实例。
            if (s_entries.TryGetValue(xml, out var existing))
            {
                s_lru.Remove(existing);
                s_lru.AddFirst(existing);
                return existing.Value.Document;
            }

            s_entries[xml] = s_lru.AddFirst(new Entry(xml, parsed));
            TrimLocked();
        }

        return parsed;
    }

    /// <summary>清空缓存（热重载元数据更新时调用，丢弃可能已过期的内联 SVG 解析结果）。</summary>
    public static void Clear()
    {
        lock (s_gate)
        {
            s_entries.Clear();
            s_lru.Clear();
        }
    }

    static void TrimLocked()
    {
        while (s_entries.Count > s_capacity)
        {
            var last = s_lru.Last;
            if (last is null) return;
            s_lru.RemoveLast();
            s_entries.Remove(last.Value.Xml);
        }
    }
}
