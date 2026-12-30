# 使用 CSS 构建原生应用：AwAUI 桌面开发入门

点一下「完成一轮」，卡片上的 **0 分钟** 变成 **25 分钟**，下一行同时显示「已完成 1 轮，还差 3 轮」。再把鼠标移出按钮，按钮恢复原色，分钟数保持不变。

这两个变化分别由谁负责？在 AwAUI 里，鼠标是否悬停由控件的交互状态决定，CSS 用 `:hover` 描述它的外观。完成了几轮则属于应用数据，由 C# 保存。我们用这张卡片看清两条更新路径，再用调试工具验证它们。

本文假设你读得懂基本的 C# 属性和 CSS 选择器。示例按每轮 25 分钟手动记账，关闭窗口后记录清空。

## 1. 从桌面窗口到组件

准备 .NET 10 SDK，在空目录中执行以下命令。为了方便对照代码，本文固定模板版本，并选择 Fluent 控件，直接在组件中写 CSS。

```sh
dotnet new install AwAUI.Templates@0.3.32
dotnet new awaui-app -n FocusLog --UiStack fluent --IncludeDevTools true
cd FocusLog
dotnet run
```

先确认模板主页能打开，然后关闭窗口。如果命令行提示不认识 `--UiStack`，用 `dotnet new awaui-app -h` 核对模板选项，检查第一条安装命令是否成功。

打开 `Program.cs`，从 `Main` 跟到 `App.CreateMainView()`。模板保留了应用层，下面是其中两处关键调用，**无需修改入口文件**。

```csharp
// Main 中的调用，省略了 Debug 下的 DevTools 注册
AwAppBuilder.Create().Run<App>(args);

// App 类中创建主视图的方法
protected override Node CreateMainView() => new MainPage();
```

`MainPage` 从哪里来？查看 `FocusLog.csproj`，会看到 `AwAUI.Markup`。构建时，源生成器把 `MainPage.awaui` 编译成 C# 组件类，因此入口可以直接调用它的构造函数。桌面入口包 `AwAUI.Desktop.App` 提供窗口和平台后端。

这里的「原生」指应用直接使用操作系统的窗口和输入能力。窗口里的按钮、文字和背景由 AwAUI 自绘。虽然标记里有 `div`，这个页面没有加载 HTML，也无需启动 WebView。CSS 选择器匹配的是 AwAUI 节点，布局和绘制也由框架执行。遇到不熟悉的 CSS 属性时，需要在目标版本中验证支持情况。

## 2. 写一个完整的单文件组件

用下面的内容完整替换 `MainPage.awaui`。先看最上面的四个子元素，再往下找它们引用的数据和样式。

```html
<div class="page">
    <div class="card">
        <text class="title">专注记录</text>
        <text class="total">@Total</text>
        <text class="hint">@Progress</text>
        <div class="actions">
            <Button Class="primary" @onclick="Complete">完成一轮</Button>
            <Button Class="reset" @onclick="Reset">清零</Button>
        </div>
    </div>
</div>

@code {
    const int MinutesPerRound = 25;
    const int Goal = 4;

    [State] int _rounds;

    [Computed] string Total => $"{Rounds * MinutesPerRound} 分钟";
    [Computed] string Progress => Rounds < Goal
        ? $"已完成 {Rounds} 轮，还差 {Goal - Rounds} 轮"
        : $"已完成 {Rounds} 轮，目标达成！";

    void Complete() => Rounds++;
    void Reset() => Rounds = 0;
}

<style>
    .page {
        display: flex;
        justify-content: center;
        align-items: center;
        width: 100%;
        height: 100%;
        padding: 24px;
        background-color: var(--aw-bg, #f1f5f9);
        color: var(--aw-text, #0f172a);
    }

    .card {
        display: flex;
        flex-direction: column;
        gap: 12px;
        width: 100%;
        max-width: 420px;
        padding: 24px;
        border: 1px solid var(--aw-border, #cbd5e1);
        border-radius: 16px;
        background-color: var(--aw-surface, #ffffff);
    }

    .title { font-size: 18px; font-weight: 600; }
    .total { font-size: 36px; font-weight: 700; }
    .hint { color: var(--aw-text-muted, #475569); }

    .actions {
        display: flex;
        flex-direction: row;
        gap: 10px;
    }

    .primary, .reset {
        height: 40px;
        padding: 0 16px;
        border-radius: 8px;
        cursor: pointer;
    }

    .primary { background-color: #4338ca; color: #ffffff; }
    .primary:hover { background-color: #3730a3; }
    .reset { border: 1px solid var(--aw-border, #cbd5e1); }
</style>
```

在项目目录执行 `dotnet run -- --devtools`。第一个 `--` 后面的参数会传给应用。按下表操作，重点看第 4 轮到第 5 轮的变化。

| 操作 | 累计时间 | 提示文案 |
| --- | ---: | --- |
| 刚启动 | 0 分钟 | 已完成 0 轮，还差 4 轮 |
| 点一次「完成一轮」 | 25 分钟 | 已完成 1 轮，还差 3 轮 |
| 再点三次 | 100 分钟 | 已完成 4 轮，目标达成！ |
| 再点一次 | 125 分钟 | 已完成 5 轮，目标达成！ |
| 点「清零」 | 0 分钟 | 已完成 0 轮，还差 4 轮 |

## 3. 沿着一次点击读生成代码

假设已经完成 3 轮。按钮上的 `@onclick="Complete"` 把点击交给 C# 方法。`Rounds++` 先读取 3，再写入 4。此时 `Total` 用乘法得到 100，`Progress` 的条件 `4 < 4` 为假，转到「目标达成」分支。两行文本依赖同一个整数，所以清零时只需一次赋值。

这里有个容易漏掉的细节。代码只声明了 `_rounds`，事件处理器却访问 `Rounds`。关掉应用，在项目目录执行一次完整重建，把生成代码写到磁盘。

```sh
dotnet build -t:Rebuild -p:EmitCompilerGeneratedFiles=true
```

在 `obj/Debug/net10.0/generated/` 下递归查找 `MainPage.awaui.*.g.cs`，搜索 `private int Rounds`。略去线程调度和完整命名空间后，这个属性的核心逻辑如下。

```csharp
private int Rounds
{
    get
    {
        __TrackStateSlot(0, 1);
        return _rounds;
    }
    set
    {
        if (EqualityComparer<int>.Default.Equals(_rounds, value)) return;
        _rounds = value;
        __NotifyStateSlot(0);
    }
}
```

读取属性时框架记录依赖，写入新值时框架通知依赖方。再搜 `Node.From`，可以找到标记中 `@Total` 和 `@Progress` 对应的节点构造代码。两个 `[Computed]` 属性在求值时都读取了 `Rounds`。

这也解释了两种看起来很像的「点击后没变化」。

- 在 0 轮时点「清零」，新旧值相等，setter 提前返回，符合预期。
- 如果把 `Complete` 改成 `_rounds++`，字段虽然变了，却绕过了通知。调试器里数值增加，界面可能仍显示旧值。恢复为 `Rounds++` 即可。

生成文件里的双下划线方法属于框架实现，名称和编号可能随版本变化。业务代码只需要使用生成的属性。

## 4. 把布局问题定位到具体容器

这张卡片里有三个 Flex 容器。判断一条规则影响谁，先找它的直接子节点。

| 容器 | 直接子节点 | 布局职责 |
| --- | --- | --- |
| `.page` | 卡片 | 占满窗口，在两个轴上居中卡片 |
| `.card` | 标题、分钟数、提示、操作区 | 沿纵轴排列，相邻项间隔 12px |
| `.actions` | 两个按钮 | 沿横轴排列，按钮间隔 10px |

试着把 `.card` 的 `gap` 调到 `32px`，重新运行。提示与操作区的距离会增加，两个按钮之间仍是 `10px`。要让按钮上下排列，只需给 `.actions` 设置 `flex-direction: column`。这时它的 `gap` 也会跟着主轴转为纵向间距。

再拖动窗口边缘。`width: 100%` 让卡片随可用宽度变化，`max-width: 420px` 限制它在大窗口中的宽度。缩小时还要留意页面和卡片各自的内边距。若两个按钮放不下，可以先改成纵排验证空间是否足够。

## 5. 用 DevTools 查一条样式为什么生效

Debug 下按 F12 拾取元素。Windows 和 Linux 用 `Ctrl+Shift+I` 开关面板，macOS 用 `Cmd+Option+I`。先选「完成一轮」，再选卡片，分别检查下面两组规则。

**按钮背景。** 标记中的普通容器用 `class`，这里的 C# 控件用 `Class`，样式表都用点号选择器。鼠标离开时，按钮匹配 `.primary`。悬停时它还匹配 `.primary:hover`。在同一作用域、同等重要性的这两条规则之间，后者多一个伪类，优先级更高。把鼠标移开再移入，观察颜色变化，同时确认轮数保持不变。

**卡片背景。** `var(--aw-surface, #ffffff)` 优先读取主题变量。试着把后备色改为亮粉色 `#ff00ff`。如果主题已经提供了有效的 `--aw-surface`，卡片颜色会保持原样。再把整个声明改成 `background-color: #ff00ff;`，就能单独验证选择器是否命中。实验后恢复原声明，让卡片继续跟随主题。

## 6. 练习：撤销最后一轮

在清零旁增加「撤销一轮」，要求连续撤销也不会出现负数。先想一想，是否需要单独修改累计分钟数和达标提示？

在 `.actions` 内加入按钮，在已有的 `@code` 块内加入方法。

```html
<Button Class="reset" @onclick="Undo">撤销一轮</Button>
```

```csharp
void Undo()
{
    if (Rounds > 0) Rounds--;
}
```

从第 4 轮撤销一次，应该看到 **75 分钟** 和「还差 1 轮」。一直撤销到 0，再点一次，仍然是 0 分钟。这个练习同时验证了达标分支能反向切换，以及数据下界由业务逻辑保证。第三个按钮也给了你一个重新测试窄窗口布局的理由。

想继续追踪实现，可以从[标记源生成器](../src/Markup/AwAUI.Markup.Generator/)进入，接着看 [CSS 层叠与变量解析](../src/AwAUI.Css/Cascade/)和[布局引擎](../src/AwAUI.Layout/)。需要调整窗口、渲染器或平台入口时，参阅[项目入门指南](getting-started.md)。
