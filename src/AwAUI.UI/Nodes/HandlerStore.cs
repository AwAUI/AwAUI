using System;
using System.Runtime.CompilerServices;

namespace AwAUI.UI;

internal readonly record struct SingleHandler(EventKind Kind, Delegate Handler);

/// <summary>
/// 事件处理器的零数组单元素内联存储（C# 15 自定义 <see cref="UnionAttribute"/> + <see cref="IUnion"/>）：
/// 绝大多数交互节点仅绑定单个事件（如 <c>@onclick</c>、<c>@oninput</c>），直接内联保存 <c>(EventKind, Delegate)</c>，
/// 避免在每次组件 <c>Build()</c> 与挂载时分配稀疏 <c>Delegate?[]</c> 数组。
/// </summary>
[Union]
internal struct HandlerStore : IUnion
{
    const byte TagEmpty = 0;
    const byte TagSingle = 1;
    const byte TagArray = 2;

    object? _obj;
    EventKind _kind;
    byte _tag;

    public HandlerStore(SingleHandler single)
    {
        _obj = single.Handler;
        _kind = single.Kind;
        _tag = TagSingle;
    }

    public HandlerStore(Delegate?[] array)
    {
        _obj = array;
        _kind = default;
        _tag = TagArray;
    }

    public readonly bool HasValue => _tag != TagEmpty;

    public readonly object? Value => _tag switch
    {
        TagSingle => new SingleHandler(_kind, (Delegate)_obj!),
        TagArray => (Delegate?[])_obj!,
        _ => null,
    };

    public readonly bool TryGetValue(out SingleHandler value)
    {
        if (_tag == TagSingle)
        {
            value = new SingleHandler(_kind, (Delegate)_obj!);
            return true;
        }
        value = default;
        return false;
    }

    public readonly bool TryGetValue(out Delegate?[] value)
    {
        if (_tag == TagArray)
        {
            value = (Delegate?[])_obj!;
            return true;
        }
        value = null!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Delegate? Get(EventKind kind)
    {
        if (_tag == TagEmpty) return null;
        if (_tag == TagSingle) return _kind == kind ? (Delegate)_obj! : null;
        var handlers = (Delegate?[])_obj!;
        int index = (int)kind;
        return (uint)index < (uint)handlers.Length ? handlers[index] : null;
    }

    public void Set(EventKind kind, Delegate? handler)
    {
        if (handler is null)
        {
            if (_tag == TagEmpty) return;
            if (_tag == TagSingle)
            {
                if (_kind == kind) this = default;
                return;
            }
            var arr = (Delegate?[])_obj!;
            int idx = (int)kind;
            if ((uint)idx >= (uint)arr.Length) return;
            arr[idx] = null;
            int length = arr.Length;
            while (length > 0 && arr[length - 1] is null) length--;
            if (length == 0)
            {
                this = default;
            }
            else if (length != arr.Length)
            {
                Array.Resize(ref arr, length);
                _obj = arr;
            }
            return;
        }

        if (_tag == TagEmpty)
        {
            _obj = handler;
            _kind = kind;
            _tag = TagSingle;
            return;
        }

        if (_tag == TagSingle)
        {
            if (_kind == kind)
            {
                _obj = handler;
                return;
            }
            int existingIdx = (int)_kind;
            int newIdx = (int)kind;
            var arr = new Delegate?[Math.Max(existingIdx, newIdx) + 1];
            arr[existingIdx] = (Delegate)_obj!;
            arr[newIdx] = handler;
            _obj = arr;
            _kind = default;
            _tag = TagArray;
            return;
        }

        var handlers = (Delegate?[])_obj!;
        int index = (int)kind;
        if (index >= handlers.Length)
        {
            int size = Math.Min((int)EventKind.Count, Math.Max(index + 1, handlers.Length * 2));
            Array.Resize(ref handlers, size);
            _obj = handlers;
        }
        handlers[index] = handler;
    }

    public void CopyFrom(in HandlerStore source)
    {
        if (source._tag == TagEmpty)
        {
            if (_tag == TagArray)
            {
                var arr = (Delegate?[])_obj!;
                Array.Clear(arr, 0, arr.Length);
            }
            else
            {
                this = default;
            }
            return;
        }

        if (source._tag == TagSingle)
        {
            this = source;
            return;
        }

        var src = (Delegate?[])source._obj!;
        if (_tag != TagArray)
        {
            var copy = new Delegate?[src.Length];
            Array.Copy(src, copy, src.Length);
            _obj = copy;
            _kind = default;
            _tag = TagArray;
            return;
        }

        var existing = (Delegate?[])_obj!;
        if (existing.Length < src.Length)
        {
            Array.Resize(ref existing, src.Length);
            _obj = existing;
        }
        Array.Copy(src, existing, src.Length);
        if (existing.Length > src.Length)
            Array.Clear(existing, src.Length, existing.Length - src.Length);
    }
}
