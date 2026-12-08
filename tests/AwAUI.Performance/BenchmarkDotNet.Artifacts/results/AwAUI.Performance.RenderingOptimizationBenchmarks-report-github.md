```

BenchmarkDotNet v0.15.0, macOS 27.2.1 (26B131) [Darwin 27.2.0]
Apple M5, 1 CPU, 10 logical and 10 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD
  Job-OCTRZA : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD

IterationCount=5  WarmupCount=3  

```
| Method                   | Mean       | Error     | StdDev    | Gen0   | Gen1   | Allocated |
|------------------------- |-----------:|----------:|----------:|-------:|-------:|----------:|
| &#39;P2.1: 梯度 LUT ArrayPool&#39; | 1,418.4 ns | 167.26 ns |  25.88 ns |      - |      - |         - |
| &#39;P2.2: 快路径判定统一&#39;          | 3,075.3 ns | 552.92 ns | 143.59 ns |      - |      - |         - |
| &#39;P2.3: SIMD 分支预测优化&#39;      |   525.2 ns |  47.45 ns |  12.32 ns | 0.9613 | 0.0067 |    8048 B |
