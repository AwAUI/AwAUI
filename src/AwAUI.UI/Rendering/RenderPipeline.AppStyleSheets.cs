using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Cascade;

namespace AwAUI.UI;

/// <summary>应用级（程序集登记的）样式表的接入，见 <see cref="AppStyleSheets"/>。</summary>
public sealed partial class RenderPipeline
{
    /// <summary>一张已处理过的登记项：级联句柄与已加入的版本。</summary>
    sealed class AppliedAppSheet
    {
        public AppliedAppSheet(AppStyleSheet sheet) => Sheet = sheet;

        public AppStyleSheet Sheet { get; }

        /// <summary>已加入级联的样式表；尚未加入时为 null。</summary>
        public CascadeStyleSheet? Cascade;

        /// <summary>加入时的 <see cref="AppStyleSheet.Version"/>。</summary>
        public int Version = -1;
    }

    readonly List<AppliedAppSheet> _appSheets = new();
    long _appSheetsRevision = -1;
    // [0, _tailwindIndexedBefore) 的原始层规则。只在确实需要给后续表去重时构建。
    HashSet<StyleSheet.LayeredRuleSignature>? _tailwindPrefix;
    int _tailwindIndexedBefore;

    /// <summary>
    /// 是否在帧开始时把 <see cref="AppStyleSheets"/> 中的登记项（构建期生成的 Tailwind 样式表等）加入级联，默认 true。
    /// 在第一帧之前设为 false 才能完全不加入；已加入的不会移除。
    /// </summary>
    public bool IncludeAppStyleSheets { get; set; } = true;

    /// <summary>
    /// 把尚未加入的应用样式表按登记顺序加入（Author 来源），并替换内容变化过的样式表（<see cref="AppStyleSheet.Update"/>）。
    /// 每帧开始与加入组件样式表之前调用：<see cref="AppStyleSheets.Revision"/> 与登记数都没有变化时只做两次比较。
    /// 变化过的表用 <see cref="ReplaceStyleSheet"/> 原位替换；句柄已不在级联中时退回移除旧句柄并重新加入，因此级联里不会留下重复的旧规则。
    /// 当多个程序集各自登记了 <c>tailwind:*</c> 样式表时，后加载表会跳过与先加载表完全相同的无条件 <c>@layer base</c> /
    /// <c>@layer utilities</c> 基线规则，避免覆盖先加载组件库中的响应式与主题规则。
    /// 解析与级联的诊断（不支持的属性、选择器 ...）报告到 <see cref="UIRoot.Diagnostic"/>，与组件样式表相同：
    /// 构建期生成的 CSS 里 AwAUI 不支持的部分不会悄悄失效。
    /// </summary>
    void AddPendingAppStyleSheets(UIRoot? root)
    {
        if (!IncludeAppStyleSheets) return;
        var list = AppStyleSheets.Registered;
        long revision = AppStyleSheets.Revision;
        if (revision == _appSheetsRevision && list.Count == _appSheets.Count) return;

        bool earlierTailwindChanged = false;

        for (int i = 0; i < list.Count; i++)
        {
            var app = list[i];
            bool isTailwind = IsTailwindAppSheet(app);
            AppliedAppSheet state;
            if (i < _appSheets.Count && ReferenceEquals(_appSheets[i].Sheet, app))
            {
                state = _appSheets[i];
                int version = app.Version;
                bool versionChanged = state.Version != version;
                bool needsReapply = versionChanged || (isTailwind && earlierTailwindChanged);
                if (!needsReapply) continue;
                if (isTailwind && versionChanged) earlierTailwindChanged = true;

                var replacement = isTailwind ? FilterTailwindSheet(list, i) : app.StyleSheet;
                if (state.Cascade is not null)
                {
                    // 原位替换：多张应用样式表之间的登记顺序（以及它们相对组件样式表的位置）不因热重载改变
                    var replaced = ReplaceStyleSheet(state.Cascade, replacement);
                    if (replaced is not null)
                    {
                        state.Cascade = replaced;
                        state.Version = version;
                        if (root is not null)
                        {
                            foreach (var d in replacement.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
                            foreach (var d in replaced.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
                        }
                        continue;
                    }
                    RemoveStyleSheet(state.Cascade);
                }

                var readded = AddStyleSheet(replacement);
                state.Cascade = readded;
                state.Version = version;
                if (root is not null)
                {
                    foreach (var d in replacement.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
                    foreach (var d in readded.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
                }
                continue;
            }
            else
            {
                state = new AppliedAppSheet(app);
                _appSheets.Add(state);
            }

            if (isTailwind) earlierTailwindChanged = true;
            int initialVersion = app.Version;
            var effective = isTailwind ? FilterTailwindSheet(list, i) : app.StyleSheet;
            var added = AddStyleSheet(effective);
            state.Cascade = added;
            state.Version = initialVersion;
            if (root is null) continue;
            foreach (var d in effective.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
            foreach (var d in added.Diagnostics) ReportAppSheetDiagnostic(root, app, d);
        }
        _appSheetsRevision = revision;
    }

    StyleSheet FilterTailwindSheet(IReadOnlyList<AppStyleSheet> list, int index)
    {
        // 较早的表被替换：可能有规则被删除或改值，不能只追加签名。按登记顺序重建，
        // 后续表由 earlierTailwindChanged 触发重新过滤。末表本身永不进入自己的去重集合。
        if (index < _tailwindIndexedBefore)
        {
            _tailwindPrefix?.Clear();
            _tailwindIndexedBefore = 0;
        }
        for (; _tailwindIndexedBefore < index; _tailwindIndexedBefore++)
        {
            var earlier = list[_tailwindIndexedBefore];
            if (IsTailwindAppSheet(earlier))
                StyleSheet.CollectUnconditionalLayeredRules(earlier.StyleSheet, _tailwindPrefix ??= new());
        }
        var raw = list[index].StyleSheet;
        return _tailwindPrefix == null ? raw : StyleSheet.DeduplicateUnconditionalLayeredRules(raw, _tailwindPrefix);
    }

    static bool IsTailwindAppSheet(AppStyleSheet sheet) =>
        sheet.SourceName.StartsWith("tailwind:", StringComparison.Ordinal);

    static void ReportAppSheetDiagnostic(UIRoot root, AppStyleSheet sheet, AwAUI.Css.CssDiagnostic d) =>
        root.ReportDiagnostic(new UIDiagnostic(d.Code,
            d.Severity == AwAUI.Css.CssDiagnosticSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            "应用样式表（" + sheet.SourceName + "）：" + d.Message, null));
}
