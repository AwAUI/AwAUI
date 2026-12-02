// netstandard2.0 缺少 System.Collections.Generic.ReferenceEqualityComparer（.NET 5+）。
// 真实类型实现 IEqualityComparer<object>，借 IEqualityComparer<in T> 逆变为任意引用类型提供引用相等比较。
#if NETSTANDARD2_0 || NETFRAMEWORK
namespace System.Collections.Generic
{
    internal sealed class ReferenceEqualityComparer : IEqualityComparer<object>, IEqualityComparer
    {
        public static ReferenceEqualityComparer Instance { get; } = new ReferenceEqualityComparer();

        ReferenceEqualityComparer() { }

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
#endif
