```

BenchmarkDotNet v0.15.0, macOS 27.2.1 (26B131) [Darwin 27.2.0]
Apple M5, 1 CPU, 10 logical and 10 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD
  Job-OCTRZA : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD

IterationCount=5  WarmupCount=3  

```
| Method                      | Mean      | Error    | StdDev    | Gen0   | Gen1   | Allocated |
|---------------------------- |----------:|---------:|----------:|-------:|-------:|----------:|
| &#39;P1.1: 临时缓冲池化 - Vector2列表池&#39; |  4.719 μs | 2.247 μs | 0.5835 μs |      - |      - |         - |
| &#39;P1.2: 覆盖率数组缓存 - 分层大小池&#39;     | 11.038 μs | 2.387 μs | 0.6199 μs | 1.9836 | 0.0763 |   16600 B |
| &#39;P1.3: 采样循环优化 - bool[]位操作&#39;  | 27.250 μs | 7.942 μs | 2.0624 μs |      - |      - |         - |
