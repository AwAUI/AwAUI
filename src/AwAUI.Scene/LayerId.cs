using System;
using System.Globalization;

namespace AwAUI.Scene;

/// <summary>
/// 层的稳定标识（design/18）。跨帧稳定，通常由所属元素派生；软件合成器按它缓存位图。
/// <para>
/// 只要求「同一元素在相邻帧得到同一个值」；不保证与元素 ID 一一对应，也不保证值连续。
/// <see cref="None"/>（0）用作「没有层」的占位，正常层应使用非零值。
/// </para>
/// </summary>
public readonly struct LayerId : IEquatable<LayerId>
{
    public LayerId(long value) => Value = value;

    /// <summary>层的数值标识。</summary>
    public long Value { get; }

    /// <summary>没有层。</summary>
    public static LayerId None => default;

    public bool IsNone => Value == 0;

    /// <summary>由元素 ID 派生层 ID（默认的一一对应；需要复合层时由调用方分配新的稳定值）。</summary>
    public static LayerId FromElementId(long elementId) => new(elementId);

    public static bool operator ==(LayerId a, LayerId b) => a.Equals(b);
    public static bool operator !=(LayerId a, LayerId b) => !a.Equals(b);

    public bool Equals(LayerId other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is LayerId id && Equals(id);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Value, (int)(Value >> 32));
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
