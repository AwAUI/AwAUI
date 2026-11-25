// 光栅 / 录制热路径不依赖局部变量与 stackalloc 的零初始化（每个 stackalloc 缓冲都在读取前写满），
// 跳过 JIT 的清零前导代码。netstandard2.0 没有该特性，仅在 .NET 5+ 目标上启用。
#if NET5_0_OR_GREATER
[module: System.Runtime.CompilerServices.SkipLocalsInit]
#endif
