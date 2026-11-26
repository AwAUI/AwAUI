// C# 15 Union 类型在 .NET 11 之前目标框架上的编译器约定 Polyfill。
#if !NET11_0_OR_GREATER
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
    internal sealed class UnionAttribute : Attribute { }

    internal interface IUnion
    {
        object? Value { get; }
    }
}
#endif
