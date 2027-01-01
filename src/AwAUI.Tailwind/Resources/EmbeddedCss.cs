namespace AwAUI.Tailwind.Resources;

/// <summary>内置的样式表（<c>@import "tailwindcss"</c> 等由它们解析，不访问文件系统）。</summary>
internal static partial class EmbeddedCss
{
    /// <summary><c>@import "tailwindcss"</c>，原版 preflight：逐字等于 Tailwind 发布的 <c>index.css</c>。</summary>
    public static string Index => OriginalIndex.Text;

    /// <summary><c>@import "tailwindcss"</c>，AwAUI preflight：<c>@layer base</c> 换成 <see cref="AwAUIPreflight"/>。</summary>
    public static string IndexAwAUI => AwAUIIndex.Text;

    // 不把大段 CSS 声明为 const：除了常量元数据，编译器还会把两份完整入口折叠成独立字符串。
    // 按 preflight 分开初始化，只为实际使用的版本拼接一次；编译器之间仅共享不可变文本。
    static class OriginalIndex
    {
        internal static readonly string Text = IndexHead + "\n" + IndexBase + "\n" + IndexTail;
    }

    static class AwAUIIndex
    {
        internal static readonly string Text = IndexHead + "\n@import \"tailwindcss/preflight.css\" layer(base);\n\n" + IndexTail;
    }

    /// <summary><c>@import "tailwindcss/utilities.css"</c>。</summary>
    public const string Utilities = "@tailwind utilities;\n";

    /// <summary>
    /// AwAUI 的 preflight：由 Tailwind v4.3.5 的 preflight 裁剪而来。与原版的差异（逐条）：
    /// <list type="number">
    /// <item>全局重置只针对 <c>*, ::before, ::after</c>：去掉 <c>::backdrop</c> 与 <c>::file-selector-button</c>（AwAUI 没有这两个伪元素，未知伪元素会让整条规则失效）。</item>
    /// <item><c>html, :host</c> 规则改为 <c>:root</c>（AwAUI 的根元素标签是 <c>root</c>，没有 <c>html</c>；无 Shadow DOM），去掉 <c>-webkit-text-size-adjust</c>
    /// 与 <c>-webkit-tap-highlight-color</c>（浏览器专有），并加上 <c>font-size: 16px</c>：AwAUI 的默认样式表把根字号设为 14px（桌面界面习惯），
    /// 而 Tailwind 的 rem 刻度（<c>--spacing: 0.25rem</c>、<c>text-sm</c> ...）以浏览器默认的 16px 为准，不改则全部尺寸缩小到 87.5%。</item>
    /// <item>删除只为修正浏览器差异的规则：<c>abbr[title]</c>、<c>:-moz-focusring</c>、<c>progress</c>、<c>summary</c>、<c>:-moz-ui-invalid</c>、
    /// <c>::-webkit-*</c> 系列、<c>select</c> 的 <c>optgroup</c> 缩进、<c>appearance: button</c> 修正、<c>textarea { resize }</c>。</item>
    /// <item>替换元素只列 AwAUI 支持的 <c>img, svg, canvas</c>（去掉 video / audio / iframe / embed / object）。</item>
    /// <item>表单控件重置只针对 <c>button, input, select, textarea</c>（去掉 <c>optgroup</c> 与 <c>::file-selector-button</c>）。</item>
    /// <item><c>::placeholder</c> 的颜色直接用 <c>color-mix()</c>，不再包在浏览器探测用的 <c>@supports</c> 里（AwAUI 引擎原生支持 color-mix 是第 1 步目标）。</item>
    /// <item><c>[hidden]</c> 不再排除 <c>until-found</c>（AwAUI 没有页内查找）。</item>
    /// <item>去掉所有 <c>-webkit-</c> 前缀的重复声明（如 <c>-webkit-text-decoration</c>）。</item>
    /// </list>
    /// 需要逐字的 v4 preflight 时，用 <see cref="TailwindOptions.Preflight"/> = <see cref="PreflightKind.Tailwind"/>。
    /// </summary>
    public static string AwAUIPreflight => """
*,
::before,
::after {
  box-sizing: border-box;
  margin: 0;
  padding: 0;
  border: 0 solid;
}

:root {
  font-size: 16px;
  line-height: 1.5;
  tab-size: 4;
  font-family: --theme(
    --default-font-family,
    -apple-system,
    BlinkMacSystemFont,
    'Segoe UI',
    Roboto,
    'Helvetica Neue',
    'Noto Sans',
    Arial,
    sans-serif,
    'Apple Color Emoji',
    'Segoe UI Emoji',
    'Segoe UI Symbol',
    'Noto Color Emoji'
  );
  font-feature-settings: --theme(--default-font-feature-settings, normal);
  font-variation-settings: --theme(--default-font-variation-settings, normal);
}

hr {
  height: 0;
  color: inherit;
  border-top-width: 1px;
}

h1,
h2,
h3,
h4,
h5,
h6 {
  font-size: inherit;
  font-weight: inherit;
}

a {
  color: inherit;
  text-decoration: inherit;
}

b,
strong {
  font-weight: bolder;
}

code,
kbd,
samp,
pre {
  font-family: --theme(
    --default-mono-font-family,
    ui-monospace,
    SFMono-Regular,
    Menlo,
    Monaco,
    Consolas,
    'Liberation Mono',
    'Courier New',
    monospace
  );
  font-feature-settings: --theme(--default-mono-font-feature-settings, normal);
  font-variation-settings: --theme(--default-mono-font-variation-settings, normal);
  font-size: 1em;
}

small {
  font-size: 80%;
}

sub,
sup {
  font-size: 75%;
  line-height: 0;
  position: relative;
  vertical-align: baseline;
}

sub {
  bottom: -0.25em;
}

sup {
  top: -0.5em;
}

table {
  text-indent: 0;
  border-color: inherit;
  border-collapse: collapse;
}

ol,
ul,
menu {
  list-style: none;
}

img,
svg,
canvas {
  display: block;
  vertical-align: middle;
}

img {
  max-width: 100%;
  height: auto;
}

button,
input,
select,
textarea {
  font: inherit;
  font-feature-settings: inherit;
  font-variation-settings: inherit;
  letter-spacing: inherit;
  color: inherit;
  border-radius: 0;
  background-color: transparent;
  opacity: 1;
}

::placeholder {
  opacity: 1;
  color: color-mix(in oklab, currentcolor 50%, transparent);
}

[hidden] {
  display: none !important;
}
""";
}
