# 核心优化实现方案

## 1. 关键帧样式缓存优化

### 当前问题代码（CssAnimator.cs 第 592-604）

```csharp
void EnsureFrameStyles(CssAnimationState st, RunningAnimation a, CssKeyframes kf, ComputedStyle baseStyle)
{
    if (ReferenceEquals(a.CacheBase, baseStyle) && a.FrameStyles is not null) return;
    // ↑ 问题：只按引用相等缓存，对象重建时失效
    
    var groups = kf.Groups;
    var styles = new ComputedStyle?[groups.Count];
    for (int i = 0; i < groups.Count; i++)
    {
        if (groups[i].Frozen.Length == 0 || st.Element is null) continue;
        styles[i] = _engine.ComputeDeclarations(st.Element, baseStyle, st.Parent, groups[i].Frozen);
    }
    a.FrameStyles = styles;
    a.CacheBase = baseStyle;
}
```

### 优化后实现

```csharp
// 在 RunningAnimation 类中添加
class RunningAnimation
{
    // 原字段
    public ComputedStyle? CacheBase { get; set; }
    public ComputedStyle?[]? FrameStyles { get; set; }
    
    // 新字段：值哈希而非引用
    int _cacheHash;
    bool _cacheValid;
}

// CssAnimator.cs 中
void EnsureFrameStyles(CssAnimationState st, RunningAnimation a, CssKeyframes kf, ComputedStyle baseStyle)
{
    // 计算规范化哈希（只包含影响关键帧计算的属性）
    int hash = ComputeAnimationBaseHash(baseStyle);
    
    // 策略：
    // 1. 如果关键帧定义未变且哈希相同 → 复用缓存
    // 2. 如果是首次或哈希不同 → 重新计算
    
    if (a._cacheValid && a._cacheHash == hash && a.FrameStyles is not null)
        return;  // 缓存命中
    
    // 重新计算
    var groups = kf.Groups;
    var styles = a.FrameStyles ?? new ComputedStyle?[groups.Count];
    
    for (int i = 0; i < groups.Count; i++)
    {
        if (groups[i].Frozen.Length == 0 || st.Element is null) 
        {
            styles[i] = null;
            continue;
        }
        styles[i] = _engine.ComputeDeclarations(st.Element, baseStyle, st.Parent, groups[i].Frozen);
    }
    
    a.FrameStyles = styles;
    a._cacheHash = hash;
    a._cacheValid = true;
}

int ComputeAnimationBaseHash(ComputedStyle style)
{
    // 只哈希影响 em/rem/% 等相对单位的属性
    unchecked
    {
        int hash = 17;
        hash = hash * 31 + style.FontSize.GetHashCode();
        hash = hash * 31 + style.LineHeight.GetHashCode();
        hash = hash * 31 + style.Direction.GetHashCode();
        return hash;
    }
}

// ClearFrameCaches() 中标记失效
public void ClearFrameCaches()
{
    if (_transformCacheUsed && _transformCache is not null)
    {
        Array.Clear(_transformCache, 0, _transformCache.Length);
        _transformCacheUsed = false;
    }
    
    // 标记关键帧缓存无效
    foreach (var anim in _currentAnimations)
        anim._cacheValid = false;
    
    _engine.ClearAnimationFrameCaches();
}
```

---

## 2. 过渡计划 LRU 缓存

### 当前问题（CssAnimator.cs 第 739-746）

```csharp
TransitionPlan PlanFor(CssList<string> names)
{
    if (_plans.TryGetValue(names, out var plan)) return plan;
    if (_plans.Count >= MaxCachedPlans) _plans.Clear();  // ← 一次清空全部！
    // ...
}
```

### 优化实现

```csharp
class TransitionPlanLru
{
    sealed class Node
    {
        public CssList<string> Key = null!;
        public TransitionPlan Value = null!;
        public Node? Prev, Next;
    }
    
    readonly Dictionary<CssList<string>, Node> _map = new();
    Node? _head, _tail;
    const int MaxCapacity = 256;
    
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
            _head = _tail = node;
        else
        {
            node.Next = _head;
            _head.Prev = node;
            _head = node;
        }
        
        if (_map.Count > MaxCapacity)
            RemoveLru();
    }
    
    void MoveToFront(Node node)
    {
        if (node == _head) return;
        
        if (node.Prev != null) node.Prev.Next = node.Next;
        if (node.Next != null) node.Next.Prev = node.Prev;
        if (node == _tail) _tail = node.Prev;
        
        node.Prev = null;
        node.Next = _head;
        _head!.Prev = node;
        _head = node;
    }
    
    void RemoveLru()
    {
        if (_tail == null) return;
        var lru = _tail;
        _tail = lru.Prev;
        if (_tail != null) _tail.Next = null;
        _map.Remove(lru.Key);
    }
    
    public void Clear()
    {
        _map.Clear();
        _head = _tail = null;
    }
}

// 在 CssAnimator 中使用
class CssAnimator
{
    readonly TransitionPlanLru _planLru = new();
    
    TransitionPlan PlanFor(CssList<string> names)
    {
        if (_planLru.TryGet(names, out var plan))
            return plan!;
        
        plan = new TransitionPlan(names);
        _planLru.Add(names, plan);
        return plan;
    }
}
```

---

## 3. 临时缓冲池化

### RasterContext 中的改进

```csharp
internal sealed partial class RasterContext
{
    // 现有
    readonly PolylinePool _polylines = new();
    readonly List<Vector2> _strokePoints = new();
    
    // 新增：帧级资源
    class FrameResources
    {
        public Stack<List<Vector2>> StrokePointsPool = new();
        public Stack<PolyList> PolyListPool = new();
        
        public List<Vector2> RentStrokePoints()
        {
            if (StrokePointsPool.Count > 0)
            {
                var list = StrokePointsPool.Pop();
                list.Clear();
                return list;
            }
            return new List<Vector2>();
        }
        
        public void ReturnStrokePoints(List<Vector2> list)
        {
            if (list.Count > 0)
                list.Clear();
            if (StrokePointsPool.Count < 16)  // 保留最多 16 个
                StrokePointsPool.Push(list);
        }
    }
    
    FrameResources _frameResources = new();
    
    // 在渲染循环的关键点
    void BeginFrame()
    {
        _reportedThisFrame.Clear();
        _transformCacheUsed = false;
        // 帧级缓冲不清空，只标记可重用
    }
    
    void EndFrame()
    {
        // 返回本帧使用的缓冲到池
        // （实际实现需追踪所有临时分配）
    }
}
```

---

## 4. 覆盖率数组缓存

### 实现 CoverageArrayPool

```csharp
// 在 RasterContext 中添加
internal class CoverageArrayPool
{
    struct PoolKey : IEquatable<PoolKey>
    {
        public int Width, Height;
        
        public override int GetHashCode() => Width.GetHashCode() ^ (Height.GetHashCode() * 397);
        public override bool Equals(object? obj) => obj is PoolKey other && Equals(other);
        public bool Equals(PoolKey other) => Width == other.Width && Height == other.Height;
    }
    
    readonly Dictionary<PoolKey, Stack<uint[]>> _pools = new();
    readonly int _maxPoolsPerSize = 4;
    
    public uint[] Rent(int width, int height)
    {
        var key = new PoolKey { Width = width, Height = height };
        if (_pools.TryGetValue(key, out var stack) && stack.Count > 0)
            return stack.Pop();
        
        return new uint[width * height];
    }
    
    public void Return(uint[] array, int width, int height)
    {
        if (array.Length != width * height) return;
        
        var key = new PoolKey { Width = width, Height = height };
        if (!_pools.TryGetValue(key, out var stack))
        {
            stack = new Stack<uint[]>(_maxPoolsPerSize);
            _pools[key] = stack;
        }
        
        if (stack.Count < _maxPoolsPerSize)
            stack.Push(array);
    }
    
    public void Clear() => _pools.Clear();
}

// 使用示例
class Blender
{
    uint[] GetCoverageArray(CoverageArrayPool pool, int width, int height)
    {
        return pool.Rent(width, height);
    }
    
    void ReturnCoverageArray(CoverageArrayPool pool, uint[] array, int width, int height)
    {
        pool.Return(array, width, height);
    }
}
```

---

## 5. 快路径判定统一

### 在 SoftwareCompositor 中

```csharp
internal sealed class SoftwareCompositor
{
    enum FastPathKind
    {
        None,
        PureBlit,        // 仅平移
        SimpleOpacity,   // 平移 + 单一不透明度
        SimpleScale2x,   // 平移 + 2x 缩放
    }
    
    FastPathKind AnalyzePath(SceneFrame frame)
    {
        if (frame.Opacity < 0 || frame.Opacity > 1) 
            return FastPathKind.None;
        
        var transform = frame.Transform;
        
        // 检查滤镜和效果
        if (frame.BlurRadius > 0 || frame.HasBackdropFilter || frame.HasShadow)
            return FastPathKind.None;
        
        // 检查混合模式
        if (frame.BlendMode != BlendMode.SrcOver)
            return FastPathKind.None;
        
        // 分析变换
        if (transform.IsIdentity)
        {
            if (frame.Opacity == 1f)
                return FastPathKind.PureBlit;
            else
                return FastPathKind.SimpleOpacity;
        }
        
        if (transform.IsTranslation)
        {
            if (frame.Opacity == 1f)
                return FastPathKind.PureBlit;
            else
                return FastPathKind.SimpleOpacity;
        }
        
        // 检查 2x 缩放 + 平移
        if (IsScale2xTranslation(transform))
            return FastPathKind.SimpleScale2x;
        
        return FastPathKind.None;
    }
    
    bool IsScale2xTranslation(Matrix3x2 matrix)
    {
        return Math.Abs(matrix.M11 - 2.0) < 0.001 && 
               Math.Abs(matrix.M22 - 2.0) < 0.001 &&
               Math.Abs(matrix.M12) < 0.001 &&
               Math.Abs(matrix.M21) < 0.001;
    }
    
    void CompositeFrame(SceneFrame frame)
    {
        var path = AnalyzePath(frame);
        
        switch (path)
        {
            case FastPathKind.PureBlit:
                BlitFrame(frame);
                break;
            case FastPathKind.SimpleOpacity:
                BlendFrameOpacity(frame);
                break;
            case FastPathKind.SimpleScale2x:
                BlitScale2x(frame);
                break;
            default:
                CompositeFrameFull(frame);
                break;
        }
    }
}
```

---

## 验证测试

```csharp
[TestClass]
public class OptimizationTests
{
    [TestMethod]
    public void CachingEquivalence_AnimationFrameStyles()
    {
        var element = CreateTestElement();
        var baseStyle = ComputeStyle(element);
        var animation = new RunningAnimation("test", 0);
        
        // 第一次计算
        EnsureFrameStyles(state, animation, keyframes, baseStyle);
        var first = animation.FrameStyles;
        
        // 相同值、不同对象 → 应该命中缓存
        var baseStyle2 = CloneWithSameValues(baseStyle);
        EnsureFrameStyles(state, animation, keyframes, baseStyle2);
        var second = animation.FrameStyles;
        
        Assert.AreSame(first, second, "应该复用缓存");
    }
    
    [TestMethod]
    public void CoverageArrayPool_Reuse()
    {
        var pool = new CoverageArrayPool();
        
        var arr1 = pool.Rent(100, 100);
        pool.Return(arr1, 100, 100);
        
        var arr2 = pool.Rent(100, 100);
        Assert.AreSame(arr1, arr2, "应该复用相同尺寸数组");
    }
}
```
