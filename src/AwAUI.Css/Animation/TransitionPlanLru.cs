using System;
using System.Collections.Generic;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary>
/// 过渡计划的 LRU 缓存（优化 P0）。
/// 当前问题：达到 MaxCachedPlans 时一次清空全部，导致性能抖动。
/// 优化后：使用真正的 LRU 策略，移除最旧的项而非清空全部。
/// </summary>
internal sealed class TransitionPlanLru
{
    sealed class Node
    {
        public CssList<string> Key = null!;
        public TransitionPlan Value = null!;
        public Node? Prev, Next;
    }

    readonly Dictionary<CssList<string>, Node> _map = new();
    Node? _head, _tail;

    /// <summary>缓存容量上限。</summary>
    const int MaxCapacity = 256;

    /// <summary>尝试从缓存获取过渡计划，并将其提升为最近使用。</summary>
    public bool TryGet(CssList<string> names, out TransitionPlan? plan)
    {
        if (_map.TryGetValue(names, out var node))
        {
            MoveToFront(node);
            plan = node.Value;
            return true;
        }
        plan = null;
        return false;
    }

    /// <summary>将新的过渡计划加入缓存。如果已存在相同的键，则更新并提升。</summary>
    public void Add(CssList<string> names, TransitionPlan plan)
    {
        if (_map.TryGetValue(names, out var existing))
        {
            existing.Value = plan;
            MoveToFront(existing);
            return;
        }

        var node = new Node { Key = names, Value = plan };
        _map[names] = node;

        if (_head == null)
        {
            _head = _tail = node;
        }
        else
        {
            node.Next = _head;
            _head.Prev = node;
            _head = node;
        }

        // 超出容量时移除最旧项（而不是一次清空）
        if (_map.Count > MaxCapacity)
            RemoveLru();
    }

    /// <summary>将指定节点移到链表头部（最近使用）。</summary>
    void MoveToFront(Node node)
    {
        if (node == _head) return;

        // 从链表中移除
        if (node.Prev != null) node.Prev.Next = node.Next;
        if (node.Next != null) node.Next.Prev = node.Prev;
        if (node == _tail) _tail = node.Prev;

        // 插入到头部
        node.Prev = null;
        node.Next = _head;
        if (_head != null) _head.Prev = node;
        _head = node;
    }

    /// <summary>移除最旧项（链表尾部）。</summary>
    void RemoveLru()
    {
        if (_tail == null) return;
        var lru = _tail;
        _tail = lru.Prev;
        if (_tail != null) _tail.Next = null;
        else _head = null;
        _map.Remove(lru.Key);
    }

    /// <summary>清空所有缓存项。</summary>
    public void Clear()
    {
        _map.Clear();
        _head = _tail = null;
    }
}
