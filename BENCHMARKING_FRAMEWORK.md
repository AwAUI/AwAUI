# AwAUI 性能基准测试框架 - 实施指南

## 🎯 目标

建立性能基准测试框架，量化P0+P1+P2+P3.1优化的实际收益。

---

## 📊 基准测试指标设计

### 核心性能指标

| 指标 | 单位 | 基准 | 预期 | 备注 |
|------|------|------|------|------|
| 动画帧率(P0) | FPS | 50 | 70-85 | TodoApp场景 |
| 渲染帧率(P1+P2) | FPS | 60 | 84-105 | WorkspaceApp场景 |
| GC分配(P1) | KB/帧 | 200 | 90-120 | -50-65%减少 |
| 分支失败率(P2.3) | % | 8-12 | 3-5 | -60%改善 |
| 布局耗时(P3.1) | ms | - | -3-5% | 池预热收益 |
| 缓存命中率(P0) | % | 40 | 85+ | 关键帧缓存 |

---

## 🏗️ 实施方案

### Phase 1: 基础框架（2-3小时）

#### 创建Performance Project

```
tests/
└── AwAUI.Performance/
    ├── AwAUI.Performance.csproj
    ├── AnimationBenchmarks.cs
    ├── RenderingBenchmarks.cs
    ├── LayoutBenchmarks.cs
    └── Helpers/
        ├── PerformanceMonitor.cs
        ├── BenchmarkRunner.cs
        └── ResultsCollector.cs
```

#### .csproj 配置

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="$(RepoRoot)build/Tests.props" />
  
  <ItemGroup>
    <ProjectReference Include="../../src/AwAUI.Css/AwAUI.Css.csproj" />
    <ProjectReference Include="../../src/AwAUI.Render/AwAUI.Render.csproj" />
    <ProjectReference Include="../../src/AwAUI.Layout/AwAUI.Layout.csproj" />
  </ItemGroup>
  
  <!-- 或使用 BenchmarkDotNet (可选) -->
  <!-- <PackageReference Include="BenchmarkDotNet" Version="0.13.2" /> -->
</Project>
```

### Phase 2: 测试场景实现（4-6小时）

#### P0 动画性能基准

```csharp
class AnimationBenchmarks
{
    private CssAnimator _animator;
    
    [Setup]
    public void Setup()
    {
        _animator = new CssAnimator();
    }
    
    public void KeyframeCache_P0_1()
    {
        // 测试关键帧缓存命中率
        // 场景：同一动画多次播放
        for (int i = 0; i < 1000; i++)
        {
            _animator.UpdateAnimations(...);
        }
    }
    
    public void TransitionPlanLRU_P0_2()
    {
        // 测试过渡计划LRU缓存
        // 场景：频繁改变transition-property
        for (int i = 0; i < 100; i++)
        {
            ApplyDifferentTransitions();
        }
    }
}
```

#### P1+P2 渲染性能基准

```csharp
class RenderingBenchmarks
{
    private RasterContext _context;
    
    public void SrcOverSolid_P1_P2()
    {
        // 测试SIMD优化效果
        // 场景：大量纯色SrcOver操作
        var coverage = new float[1000];
        var dst = new byte[4000];
        
        _context.SrcOverSolid(dst, bgra: false, color, coverage);
    }
    
    public void CoverageArray_P1_2()
    {
        // 测试覆盖率数组缓存
        // 场景：光栅化多个图形
    }
}
```

#### P3.1 布局性能基准

```csharp
class LayoutBenchmarks
{
    private LayoutEngine _engine;
    
    public void RecursiveLayout_P3_1()
    {
        // 测试列表池预热效果
        // 场景：深层嵌套布局（模拟表格行）
        var tree = BuildDeepLayoutTree(depth: 10, width: 1000);
        _engine.Compute(tree, ...);
    }
}
```

---

## 📈 数据收集方案

### 方式1：手动计时（简单）

```csharp
class PerformanceMonitor
{
    private Stopwatch _sw = new();
    private List<long> _measurements = new();
    
    public void Start() => _sw.Restart();
    public void Stop() => _measurements.Add(_sw.ElapsedMilliseconds);
    
    public void PrintStats()
    {
        var avg = _measurements.Average();
        var min = _measurements.Min();
        var max = _measurements.Max();
        Console.WriteLine($"Avg: {avg}ms, Min: {min}ms, Max: {max}ms");
    }
}
```

### 方式2：GC统计

```csharp
class GCMonitor
{
    public void MeasureAllocations(Action test)
    {
        GC.Collect();
        var before = GC.GetTotalMemory(false);
        
        test();
        
        GC.Collect();
        var after = GC.GetTotalMemory(false);
        
        Console.WriteLine($"Allocated: {(after - before) / 1024}KB");
    }
}
```

### 方式3：BenchmarkDotNet（推荐，需添加依赖）

```csharp
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, targetCount: 5)]
public class OptimizationBenchmarks
{
    [Benchmark]
    public void P0_1_KeyframeCache() { }
    
    [Benchmark]
    public void P2_3_SIMDBranch() { }
}

// 运行：dotnet run -c Release -- --runtests
```

---

## 🎯 验证计划

### Step 1: 建立基线（无优化版本）

```bash
# 创建两个分支
git checkout -b bench/baseline
git revert HEAD~20  # 回到P0前

dotnet run -c Release
# 记录基线数值
```

### Step 2: 对比当前版本

```bash
git checkout main

dotnet run -c Release
# 记录优化后数值
# 计算改善百分比
```

### Step 3: 单个优化验证

```bash
git checkout -b bench/p0-only
# 仅应用P0优化
# 测试结果
```

---

## 📊 预期结果汇总表

```
优化         | 基准    | 预期    | 实际    | 状态
------------|--------|--------|--------|--------
P0.1 缓存   | 40%    | 85%+   | ?      | 验证中
P0.2 LRU    | 抖动   | 消除   | ?      | 验证中
P1.1 池     | -      | 10-20% | ?      | 验证中
P1.2 覆盖率 | 50%    | 15%    | ?      | 验证中
P1.3 位操作 | -      | 2-5%   | ?      | 验证中
P2.1 Array  | -      | 20-30% | ?      | 验证中
P2.2 快路径 | -      | 分支优 | ?      | 验证中
P2.3 SIMD   | 8-12%  | 3-5%   | ?      | 验证中
P3.1 池预热 | -      | 3-5%   | ?      | 验证中
```

---

## 🚀 实施时间表

```
Day 1 (4小时):
├─ 创建Performance项目 (1h)
├─ 实现P0基准 (1h)
└─ 实现P1+P2基准 (2h)

Day 2 (3小时):
├─ P3.1基准 (1h)
├─ 数据收集脚本 (1h)
└─ 基线对比分析 (1h)

Day 3 (2小时):
├─ BenchmarkDotNet集成（可选） (1h)
└─ 生成性能报告 (1h)
```

---

## 📝 推荐执行方案

### 立即启动

**选项A：简单框架（1-2天）**
```
使用手动计时 + GC.GetTotalMemory
创建基准测试项目
对比基线与当前版本
输出性能报告
```

**选项B：完整框架（2-3天）**
```
集成BenchmarkDotNet
完整的基准套件
自动化测试运行
详细的性能分析
```

**推荐：** 选项A（快速验证）→ 选项B（完整分析）

---

## ✅ 建议

**现在应该：**
1. 创建 AwAUI.Performance 项目
2. 实现 P0+P1+P2+P3.1 基准测试
3. 运行测试获取实际数据
4. 生成性能改善报告

**预期成果：**
- ✅ 量化所有优化实际效果
- ✅ 确认优化方向是否正确
- ✅ 指导后续 P3.2/P3.4 实施
- ✅ 建立持续性能监控基线

---

**状态：准备实施性能基准测试框架？**

*这将为所有优化提供数据支撑*
