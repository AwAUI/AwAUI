```

BenchmarkDotNet v0.15.0, macOS 27.2.1 (26B131) [Darwin 27.2.0]
Apple M5, 1 CPU, 10 logical and 10 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD
  Job-OCTRZA : .NET 10.0.14 (10.0.1426.52326), Arm64 RyuJIT AdvSIMD

IterationCount=5  WarmupCount=3  

```
| Method                     | Mean     | Error    | StdDev   | Gen0    | Gen1   | Allocated |
|--------------------------- |---------:|---------:|---------:|--------:|-------:|----------:|
| &#39;P0.1: 关键帧样式缓存 - 值哈希比较&#39;    | 39.73 μs | 0.424 μs | 0.110 μs | 57.3730 |      - | 468.75 KB |
| &#39;P0.2: 过渡计划 LRU - 256容量缓存&#39; | 80.30 μs | 1.501 μs | 0.232 μs | 32.2266 | 2.0752 | 263.81 KB |
