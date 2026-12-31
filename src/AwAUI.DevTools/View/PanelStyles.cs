namespace AwAUI.DevTools;

/// <summary>
/// DevTools 独立设计系统样式表（完全隔离于宿主应用）：
/// 使用 CSS Custom Properties 定义语义化 Design Tokens，内置现代浅色（默认）与深色（<c>.dt-dark</c>）双主题。
/// 行高与 <see cref="InspectorModel.RowHeight"/> 保持一致。
/// </summary>
internal static class PanelStyles
{
    static string? s_dockedCss;

    /// <summary>停靠模式样式表：把基础字体与颜色限定在 <c>.dt</c> 上，不污染宿主应用的 <c>root</c>。</summary>
    public static string DockedCss => s_dockedCss ??= Css.Replace("root {", ".dt {");

    public const string Css = """
        root {
          font-family: sans-serif;
          font-size: 12px;
          color: #1e293b;
          background-color: #ffffff;
        }

        /* ==================== Design Tokens (Light Default) ==================== */
        .dt {
          --dt-bg: #ffffff;
          --dt-surface: #f8fafc;
          --dt-surface-2: #f1f5f9;
          --dt-surface-hover: #e2e8f0;
          --dt-row-hover: #f1f5f9;
          --dt-row-selected: #dbeafe;
          --dt-border: #e2e8f0;
          --dt-border-subtle: #edf2f7;
          --dt-text: #0f172a;
          --dt-text-secondary: #475569;
          --dt-text-muted: #94a3b8;
          --dt-accent: #2563eb;
          --dt-accent-hover: #1d4ed8;
          --dt-accent-soft: #eff6ff;
          --dt-accent-border: #93c5fd;
          --dt-ok: #16a34a;
          --dt-ok-soft: #f0fdf4;
          --dt-ok-border: #86efac;
          --dt-warn: #d97706;
          --dt-warn-soft: #fffbeb;
          --dt-warn-border: #fcd34d;
          --dt-danger: #dc2626;
          --dt-danger-soft: #fef2f2;
          --dt-danger-border: #fca5a5;
          --dt-syn-tag: #9333ea;
          --dt-syn-attr: #c2410c;
          --dt-syn-val: #1d4ed8;
          --dt-syn-prop: #be123c;
          --dt-syn-comp: #7c3aed;
          --dt-scroll-track: #f8fafc;
          --dt-scroll-thumb: #cbd5e1;
          --dt-scroll-thumb-hover: #94a3b8;
          --dt-shadow: 0 8px 24px rgba(15, 23, 42, 0.12);

          display: flex; flex-direction: column; height: 100%;
          background-color: var(--dt-bg); color: var(--dt-text);
        }

        /* ==================== Design Tokens (Modern Dark Theme) ==================== */
        .dt.dt-dark {
          --dt-bg: #16181d;
          --dt-surface: #1d2028;
          --dt-surface-2: #242834;
          --dt-surface-hover: #2d3343;
          --dt-row-hover: #222632;
          --dt-row-selected: #1e3a5f;
          --dt-border: #2c3240;
          --dt-border-subtle: #232733;
          --dt-text: #e2e8f0;
          --dt-text-secondary: #94a3b8;
          --dt-text-muted: #64748b;
          --dt-accent: #60a5fa;
          --dt-accent-hover: #3b82f6;
          --dt-accent-soft: #1e293b;
          --dt-accent-border: #3b82f6;
          --dt-ok: #4ade80;
          --dt-ok-soft: #14291f;
          --dt-ok-border: #22c55e;
          --dt-warn: #fbbf24;
          --dt-warn-soft: #2b2212;
          --dt-warn-border: #d97706;
          --dt-danger: #f87171;
          --dt-danger-soft: #2d1619;
          --dt-danger-border: #ef4444;
          --dt-syn-tag: #c084fc;
          --dt-syn-attr: #fb923c;
          --dt-syn-val: #7dd3fc;
          --dt-syn-prop: #fda4af;
          --dt-syn-comp: #a78bfa;
          --dt-scroll-track: #1a1d24;
          --dt-scroll-thumb: #3b4254;
          --dt-scroll-thumb-hover: #525c75;
          --dt-shadow: 0 10px 28px rgba(0, 0, 0, 0.45);
        }

        /* ==================== 顶部工具栏 ==================== */
        .dt-toolbar {
          display: flex; align-items: center; gap: 3px;
          height: 36px; padding: 0 10px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
        }
        .dt-toolbar-scroll {
          display: flex; align-items: center; gap: 3px;
          flex: 1; min-width: 0; height: 100%; overflow-x: auto; overflow-y: hidden;
        }
        .dt-dock-actions {
          display: flex; align-items: center; gap: 2px; flex-shrink: 0; padding-left: 4px;
        }
        .dt-tool {
          display: flex; align-items: center; gap: 5px;
          height: 26px; padding: 0 9px; border-radius: 6px; font-size: 12px; font-weight: 500;
          border: 1px solid transparent; background-color: transparent; color: var(--dt-text-secondary);
        }
        .dt-tool:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-tool.on { background-color: var(--dt-accent-soft); border-color: var(--dt-accent-border); color: var(--dt-accent); }
        .dt-icon-btn {
          display: flex; align-items: center; justify-content: center; flex-shrink: 0;
          width: 26px; height: 26px; padding: 0; margin-right: 4px; border-radius: 6px;
          border: 1px solid transparent; background-color: transparent; color: var(--dt-text-secondary);
        }
        .dt-icon-btn:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-pick-icon { width: 14px; height: 14px; flex-shrink: 0; }
        .dt-sep { width: 1px; height: 16px; margin: 0 6px; background-color: var(--dt-border); }
        .dt-panel-tab {
          display: flex; align-items: center; gap: 6px;
          height: 36px; padding: 0 11px; border: none; border-bottom: 2px solid transparent; border-radius: 0;
          background-color: transparent; color: var(--dt-text-secondary); font-size: 12px; font-weight: 500;
        }
        .dt-panel-tab:hover { color: var(--dt-text); background-color: var(--dt-surface-2); }
        .dt-panel-tab.on { color: var(--dt-accent); border-bottom-color: var(--dt-accent); font-weight: 600; }
        .dt-tab-dot { width: 6px; height: 6px; border-radius: 3px; background-color: var(--dt-danger); }
        .dt-tab-badge {
          padding: 0 5px; height: 15px; line-height: 15px; border-radius: 8px;
          font-size: 10px; font-weight: 600; font-family: monospace;
          background-color: var(--dt-danger-soft); color: var(--dt-danger); border: 1px solid var(--dt-danger-border);
        }
        .dt-spacer { flex: 1; }
        .dt-conn {
          min-width: 124px; justify-content: center;
          display: flex; align-items: center;
          height: 24px; padding: 0 9px; border-radius: 12px;
          background-color: var(--dt-surface-2);
          color: var(--dt-text-secondary); font-size: 11px;
        }
        .dt-dot { width: 7px; height: 7px; border-radius: 4px; margin-right: 6px; background-color: var(--dt-text-muted); }
        .dt-dot.ok { background-color: var(--dt-ok); }

        .dt-main { flex: 1; display: flex; min-height: 0; min-width: 0; overflow: hidden; background-color: var(--dt-bg); }
        .dt-main.stacked { flex-direction: column; }

        /* 面板内可拖拽分隔条 */
        .dt-vsplit {
          width: 5px; flex-shrink: 0; cursor: col-resize;
          background-color: var(--dt-border);
        }
        .dt-vsplit:hover { background-color: var(--dt-accent); }
        .dt-hsplit {
          height: 5px; flex-shrink: 0; cursor: row-resize;
          background-color: var(--dt-border);
        }
        .dt-hsplit:hover { background-color: var(--dt-accent); }

        /* ==================== Elements：左侧元素树 ==================== */
        .dt-left { min-width: 0; min-height: 0; display: flex; flex-direction: column; position: relative; background-color: var(--dt-bg); }
        .dt-tree {
          flex: 1; min-height: 0; position: relative; overflow: hidden;
          background-color: var(--dt-bg);
        }

        /* 搜索框与结果浮层 */
        .dt-search {
          position: relative; display: flex; align-items: center; gap: 5px; height: 32px; padding: 0 8px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
        }
        .dt-search-input {
          flex: 1; min-width: 0; height: 22px; padding: 0 8px; border-radius: 5px; font-size: 12px;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text);
        }
        .dt-search-input:focus { border-color: var(--dt-accent); }
        .dt-search-clear {
          width: 22px; height: 22px; padding: 0; font-size: 14px; line-height: 20px; border-radius: 5px;
          border: 1px solid transparent; background-color: transparent; color: var(--dt-text-secondary);
        }
        .dt-search-clear:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-search-results {
          position: absolute; left: 8px; right: 8px; top: 32px; max-height: 280px; overflow-y: auto; overflow-x: hidden; z-index: 20;
          border: 1px solid var(--dt-border); border-radius: 7px; background-color: var(--dt-bg);
          box-shadow: var(--dt-shadow);
        }
        .dt-search-result {
          display: flex; align-items: center; gap: 8px; width: 100%; height: 24px; padding: 0 8px; text-align: left;
          border: none; border-radius: 0; background-color: transparent; font-size: 12px;
        }
        .dt-search-result:hover { background-color: var(--dt-row-selected); }
        .dt-search-match { width: 58px; flex-shrink: 0; color: var(--dt-syn-comp); font-family: monospace; font-size: 11px; }
        .dt-search-label { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--dt-text); font-family: monospace; }
        .dt-search-note { padding: 8px 10px; color: var(--dt-text-muted); }

        .dt-rows { position: absolute; left: 0; right: 10px; }
        .dt-row {
          display: flex; align-items: center; height: 20px; padding-right: 8px;
          white-space: nowrap; overflow: hidden; cursor: default;
        }
        .dt-row:hover { background-color: var(--dt-row-hover); }
        .dt-row.selected { background-color: var(--dt-row-selected); }
        .dt-twisty { width: 14px; height: 20px; display: flex; align-items: center; justify-content: center; flex-shrink: 0; }
        .dt-arrow-right {
          width: 0; height: 0;
          border-left: 5px solid var(--dt-text-muted); border-top: 4px solid transparent; border-bottom: 4px solid transparent;
        }
        .dt-arrow-down {
          width: 0; height: 0;
          border-top: 5px solid var(--dt-text-muted); border-left: 4px solid transparent; border-right: 4px solid transparent;
        }
        .dt-label { font-family: monospace; font-size: 12px; white-space: pre; color: var(--dt-text); }
        .dt .t-tag { color: var(--dt-syn-tag); }
        .dt .t-attr { color: var(--dt-syn-attr); }
        .dt .t-val { color: var(--dt-syn-val); }
        .dt .t-text { color: var(--dt-text); }
        .dt .t-dim { color: var(--dt-text-muted); }
        .dt .t-comp { color: var(--dt-syn-comp); }
        .dt-empty { padding: 16px; color: var(--dt-text-muted); }

        .dt-scrollbar { position: absolute; top: 0; right: 0; bottom: 0; width: 10px; background-color: var(--dt-scroll-track); }
        .dt-thumb { position: absolute; left: 2px; right: 2px; border-radius: 3px; background-color: var(--dt-scroll-thumb); }
        .dt-thumb:hover { background-color: var(--dt-scroll-thumb-hover); }

        /* ==================== Elements：右侧 Inspector ==================== */
        .dt-side { flex: 1; min-width: 0; min-height: 0; overflow: hidden; display: flex; flex-direction: column; background-color: var(--dt-bg); }
        .dt-tabs {
          display: flex; align-items: flex-end; gap: 2px; height: 32px; padding: 0 8px; flex-shrink: 0;
          overflow-x: auto; overflow-y: hidden;
          border-bottom: 1px solid var(--dt-border); background-color: var(--dt-surface);
        }
        .dt-tab {
          height: 31px; padding: 0 8px; display: flex; align-items: center; color: var(--dt-text-secondary);
          border-bottom: 2px solid transparent; cursor: default; font-size: 11px; font-weight: 500; white-space: nowrap;
        }
        .dt-tab:hover { color: var(--dt-text); background-color: var(--dt-surface-2); }
        .dt-tab.on { color: var(--dt-accent); border-bottom-color: var(--dt-accent); font-weight: 600; }
        .dt-tab-spacer { flex: 1; }
        .dt-side-actions {
          display: flex; align-items: center; justify-content: space-between; gap: 6px;
          height: 28px; padding: 0 10px; flex-shrink: 0;
          overflow-x: auto; overflow-y: hidden;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border-subtle);
        }
        .dt-side-actions-label { font-size: 11px; color: var(--dt-text-muted); }
        .dt-computed-filter {
          flex: 1; min-width: 80px; height: 20px; padding: 0 6px; border-radius: 4px; font-size: 11px;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text);
        }
        .dt-computed-filter:focus { border-color: var(--dt-accent); }
        .dt-mini {
          height: 20px; padding: 0 8px; font-size: 11px; font-weight: 500; border-radius: 4px;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text-secondary);
        }
        .dt-mini:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-scroll { flex: 1; min-height: 0; position: relative; overflow: hidden; }
        .dt-scroll-content { position: absolute; left: 0; right: 0; }
        .dt-note { padding: 12px; color: var(--dt-text-muted); }
        .dt-error {
          margin: 8px 10px; padding: 7px 10px; border-radius: 6px;
          color: var(--dt-danger); background-color: var(--dt-danger-soft); border: 1px solid var(--dt-danger-border);
        }

        /* 样式规则 */
        .dt-section-title {
          padding: 6px 10px; font-size: 11px; font-weight: 600; color: var(--dt-text-secondary);
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border-subtle);
        }
        .dt-rule { padding: 6px 0 7px 0; border-bottom: 1px solid var(--dt-border-subtle); font-family: monospace; }
        .dt-rule-head { display: flex; align-items: center; gap: 6px; padding: 0 10px; height: 20px; min-width: 0; }
        .dt-selector-wrap { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .dt-selector { color: var(--dt-text); white-space: pre; }
        .dt-selector-dim { color: var(--dt-text-muted); white-space: pre; }
        .dt-source {
          flex-shrink: 0; padding: 1px 6px; border-radius: 4px;
          background-color: var(--dt-surface-2); color: var(--dt-text-secondary);
          font-size: 10px; white-space: nowrap; font-family: sans-serif;
        }
        .dt-brace { padding: 0 10px; height: 18px; color: var(--dt-text-muted); white-space: pre; }
        .dt-decl { position: relative; display: flex; align-items: center; height: 20px; padding-left: 14px; white-space: pre; }
        .dt-decl:hover { background-color: var(--dt-row-hover); }
        .dt-check {
          width: 12px; height: 12px; margin-right: 7px; flex-shrink: 0; border-radius: 3px;
          border: 1px solid var(--dt-text-muted); background-color: var(--dt-bg);
          display: flex; align-items: center; justify-content: center; cursor: pointer;
        }
        .dt-check:hover { border-color: var(--dt-accent); }
        .dt-check.on { background-color: var(--dt-accent); border-color: var(--dt-accent); }
        .dt-prop { color: var(--dt-syn-prop); white-space: pre; }
        .dt-colon { color: var(--dt-text-muted); white-space: pre; }
        .dt-value { color: var(--dt-text); white-space: pre; padding: 0 2px; border-radius: 3px; }
        .dt-value:hover { background-color: var(--dt-accent-soft); }
        .dt-swatch { width: 11px; height: 11px; margin-right: 5px; border-radius: 2px; border: 1px solid var(--dt-border); flex-shrink: 0; }
        .dt-decl.off .dt-prop, .dt-decl.off .dt-value, .dt-decl.off .dt-colon { color: var(--dt-text-muted); }
        .dt-decl.off .dt-swatch { opacity: 0.45; }
        .dt-decl.bad .dt-prop, .dt-decl.bad .dt-value { color: var(--dt-text-muted); }
        .dt-warn { margin-left: 6px; color: var(--dt-warn); font-family: sans-serif; font-size: 11px; white-space: nowrap; }
        .dt-strike { position: absolute; top: 50%; height: 1px; background-color: var(--dt-text-muted); }
        .dt-edit {
          min-width: 64px; height: 19px; padding: 0 4px; border-radius: 3px; font-family: monospace; font-size: 12px;
          border: 1px solid var(--dt-accent); background-color: var(--dt-bg); color: var(--dt-text);
        }
        .dt-decl-edit { height: auto; min-height: 20px; align-items: flex-start; padding-top: 1px; padding-bottom: 1px; }
        .dt-edit-wrap { display: flex; flex-direction: column; gap: 2px; min-width: 140px; }
        .dt-suggest-list {
          display: flex; flex-direction: column; border-radius: 4px; padding: 2px 0;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg);
        }
        .dt-suggest-item {
          padding: 2px 6px; font-family: monospace; font-size: 11px; color: var(--dt-text); cursor: default;
        }
        .dt-suggest-item:hover, .dt-suggest-item.on {
          background-color: var(--dt-accent-soft); color: var(--dt-accent);
        }
        .dt-add { height: 20px; padding-left: 33px; color: var(--dt-text-muted); font-family: sans-serif; font-size: 11px; display: flex; align-items: center; }
        .dt-add:hover { color: var(--dt-accent); }

        /* 强制伪状态 */
        .dt-pseudo-bar {
          display: flex; flex-direction: column; padding: 7px 10px;
          border-bottom: 1px solid var(--dt-border-subtle); background-color: var(--dt-surface);
        }
        .dt-pseudo-head { display: flex; align-items: center; margin-bottom: 5px; }
        .dt-pseudo-title { font-size: 11px; font-weight: 600; color: var(--dt-text-secondary); }
        .dt-pseudo-clear { font-size: 11px; color: var(--dt-accent); }
        .dt-pseudo-list { display: flex; flex-wrap: wrap; gap: 4px; }
        .dt-pseudo {
          height: 20px; padding: 0 7px; border-radius: 4px; font-family: monospace; font-size: 11px;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text-secondary);
        }
        .dt-pseudo:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-pseudo.on { background-color: var(--dt-accent-soft); border-color: var(--dt-accent-border); color: var(--dt-accent); }

        /* 属性编辑 */
        .dt-attr-row { display: flex; align-items: center; height: 22px; padding: 0 10px; white-space: nowrap; font-family: monospace; }
        .dt-attr-row:hover { background-color: var(--dt-row-hover); }
        .dt-attr-name { color: var(--dt-syn-attr); }
        .dt-attr-eq { padding: 0 2px; color: var(--dt-text-muted); }
        .dt-attr-value { padding: 0 3px; border-radius: 3px; color: var(--dt-syn-val); }
        .dt-attr-value:hover { background-color: var(--dt-accent-soft); }
        .dt-attr-remove {
          width: 18px; height: 18px; margin-left: 6px; padding: 0; font-size: 12px; line-height: 16px;
          border: none; border-radius: 4px; background-color: transparent; color: var(--dt-text-muted);
        }
        .dt-attr-remove:hover { color: var(--dt-danger); background-color: var(--dt-danger-soft); }
        .dt-attr-edit {
          min-width: 80px; height: 19px; padding: 0 4px; border-radius: 3px; font-family: monospace; font-size: 12px;
          border: 1px solid var(--dt-accent); background-color: var(--dt-bg); color: var(--dt-text);
        }
        .dt-attr-add { display: flex; align-items: center; height: 22px; padding-left: 10px; font-size: 11px; color: var(--dt-text-muted); }
        .dt-attr-add:hover { color: var(--dt-accent); }

        /* 计算值 */
        .dt-computed-row { display: flex; height: 21px; align-items: center; padding: 0 10px; font-family: monospace; white-space: pre; }
        .dt-computed-row:hover { background-color: var(--dt-row-hover); }
        .dt-computed-name { color: var(--dt-syn-prop); width: 46%; flex-shrink: 0; overflow: hidden; text-overflow: ellipsis; }
        .dt-computed-value { color: var(--dt-text); flex: 1; overflow: hidden; text-overflow: ellipsis; }
        .dt-computed-origin { color: var(--dt-text-muted); font-family: sans-serif; font-size: 11px; padding-left: 6px; }

        /* 协议事件日志 */
        .dt-log-row { display: flex; height: 20px; align-items: center; padding: 0 10px; white-space: pre; overflow: hidden; font-family: monospace; font-size: 11px; border-bottom: 1px solid var(--dt-border-subtle); }
        .dt-log-method { color: var(--dt-accent); width: 190px; flex-shrink: 0; overflow: hidden; text-overflow: ellipsis; }
        .dt-log-detail { color: var(--dt-text-secondary); overflow: hidden; text-overflow: ellipsis; }

        /* 可折叠盒模型图 */
        .dt-boxheader {
          display: flex; align-items: center; gap: 6px; height: 26px; padding: 0 10px; flex-shrink: 0;
          border-top: 1px solid var(--dt-border); background-color: var(--dt-surface);
          color: var(--dt-text-secondary); font-size: 11px; font-weight: 600; cursor: default;
        }
        .dt-boxheader:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-boxheader-dim { font-family: monospace; font-weight: 400; color: var(--dt-text-muted); margin-left: auto; }
        .dt-boxpane { flex-shrink: 0; height: 176px; border-top: 1px solid var(--dt-border-subtle); display: flex; align-items: center; justify-content: center; background-color: var(--dt-bg); }
        .dt-box { position: relative; display: flex; flex-direction: column; align-items: stretch; font-size: 11px; color: #1e293b; }
        .dt-box-margin { background-color: #fed7aa; border: 1px dashed #c2410c; border-radius: 4px; padding: 0 10px; }
        .dt-box-border { background-color: #fde68a; border: 1px solid #b45309; border-radius: 3px; padding: 0 10px; }
        .dt-box-padding { background-color: #bbf7d0; border: 1px dashed #15803d; border-radius: 3px; padding: 0 10px; }
        .dt-box-content { background-color: #bae6fd; border: 1px solid #0369a1; border-radius: 2px; height: 24px; min-width: 96px; display: flex; align-items: center; justify-content: center; padding: 0 8px; font-family: monospace; }
        .dt-box-row { display: flex; align-items: center; justify-content: center; height: 17px; }
        .dt-box-mid { display: flex; align-items: center; }
        .dt-box-side { width: 22px; text-align: center; flex-shrink: 0; font-family: monospace; }
        .dt-box-label { position: absolute; left: 5px; top: 2px; font-size: 10px; color: #334155; }
        .dt-box-wrap { position: relative; }
        .dt-box-inline-wrap { display: flex; align-items: center; gap: 12px; max-height: 170px; }
        .dt-box-inline { display: flex; flex-direction: column; gap: 1px; max-height: 164px; overflow: auto; font-size: 11px; color: var(--dt-text); }
        .dt-box-inline-title { font-weight: 600; color: var(--dt-text-secondary); }
        .dt-box-inline-row { white-space: nowrap; font-family: monospace; }

        /* 样式表编辑 */
        .dt-sheet-list { border-bottom: 1px solid var(--dt-border-subtle); }
        .dt-sheet-row {
          display: flex; align-items: center; gap: 6px; width: 100%; height: 24px; padding: 0 10px; text-align: left;
          border: none; border-radius: 0; background-color: transparent; font-size: 12px;
        }
        .dt-sheet-row:hover { background-color: var(--dt-row-hover); }
        .dt-sheet-row.on { background-color: var(--dt-row-selected); }
        .dt-sheet-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--dt-text); font-family: monospace; }
        .dt-sheet-origin { color: var(--dt-syn-comp); font-size: 10px; white-space: nowrap; }
        .dt-sheet-badge {
          padding: 1px 5px; border-radius: 4px; color: var(--dt-text-secondary); background-color: var(--dt-surface-2);
          font-size: 10px; white-space: nowrap;
        }
        .dt-sheet-editor-pane { display: flex; flex-direction: column; gap: 8px; padding: 8px 10px; }
        .dt-sheet-editor-title { color: var(--dt-text-secondary); font-size: 11px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .dt-sheet-editor {
          align-self: stretch; width: auto; height: 240px; padding: 6px 8px; border-radius: 6px; resize: none;
          border: 1px solid var(--dt-border); background-color: var(--dt-surface); color: var(--dt-text);
          font-family: monospace; font-size: 12px; line-height: 17px;
        }
        .dt-sheet-editor:focus { border-color: var(--dt-accent); }
        .dt-sheet-actions { display: flex; align-items: center; gap: 8px; }
        .dt-sheet-apply {
          height: 24px; padding: 0 12px; border-radius: 5px; font-size: 12px; font-weight: 500;
          border: 1px solid var(--dt-ok); background-color: var(--dt-ok); color: #ffffff;
        }
        .dt-sheet-apply:disabled { border-color: var(--dt-border); background-color: var(--dt-surface-2); color: var(--dt-text-muted); }
        .dt-sheet-dirty { color: var(--dt-warn); font-size: 11px; }
        .dt-sheet-note { color: var(--dt-text-muted); font-size: 11px; }
        .dt-sheet-diagnostics { display: flex; flex-direction: column; gap: 3px; }
        .dt-sheet-diag { display: flex; align-items: flex-start; gap: 6px; padding: 4px 8px; border-radius: 4px; font-size: 11px; white-space: pre-wrap; }
        .dt-sheet-diag.error { color: var(--dt-danger); background-color: var(--dt-danger-soft); }
        .dt-sheet-diag.warning { color: var(--dt-warn); background-color: var(--dt-warn-soft); }
        .dt-sheet-diag.info { color: var(--dt-accent); background-color: var(--dt-accent-soft); }
        .dt-sheet-diag-severity { font-weight: 600; text-transform: uppercase; font-size: 10px; flex-shrink: 0; }
        .dt-sheet-diag-code { font-family: monospace; flex-shrink: 0; }
        .dt-sheet-diag-pos { font-family: monospace; flex-shrink: 0; color: var(--dt-text-secondary); }
        .dt-sheet-diag-message { flex: 1; min-width: 0; }

        /* 组件实例 */
        .dt-component-list { padding: 3px 0; }
        .dt-component-row {
          display: flex; align-items: center; width: 100%; height: 22px; padding-right: 8px; text-align: left;
          border: none; border-radius: 0; background-color: transparent; white-space: nowrap; overflow: hidden;
        }
        .dt-component-row:hover { background-color: var(--dt-row-hover); }
        .dt-component-row.on { background-color: var(--dt-row-selected); }
        .dt-component-name { color: var(--dt-syn-comp); font-family: monospace; font-size: 12px; font-weight: 500; }
        .dt-component-node { color: var(--dt-text-secondary); font-family: monospace; font-size: 11px; overflow: hidden; }
        .dt-components-detail { padding: 5px 10px; color: var(--dt-text); font-family: monospace; font-size: 11px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .dt-component-source { padding: 2px 10px 5px; color: var(--dt-accent); font-family: monospace; font-size: 11px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .dt-component-values { padding: 3px 10px 8px; display: flex; flex-direction: column; gap: 3px; }
        .dt-component-kv { display: flex; align-items: baseline; font-family: monospace; font-size: 11px; white-space: nowrap; overflow: hidden; }
        .dt-component-type { color: var(--dt-text-muted); font-size: 10px; }

        /* 应用内停靠宿主 */
        .dt-dock-host {
          --dt-dock-border: #e2e8f0;
          --dt-dock-accent: #2563eb;
          display: flex; width: 100%; height: 100%; overflow: hidden; position: relative;
        }
        .dt-dock-host.dt-dark {
          --dt-dock-border: #2c3240;
          --dt-dock-accent: #60a5fa;
        }
        .dt-dock-host.row { flex-direction: row; }
        .dt-dock-host.column { flex-direction: column; }
        .dt-dock-app { flex: 1; min-width: 0; min-height: 0; overflow: hidden; display: flex; flex-direction: column; }
        .dt-dock-panel { flex-shrink: 0; min-width: 0; min-height: 0; overflow: hidden; display: flex; flex-direction: column; }
        .dt-dock-splitter { flex-shrink: 0; background-color: var(--dt-dock-border); }
        .dt-dock-splitter.vertical { width: 4px; cursor: ew-resize; }
        .dt-dock-splitter.horizontal { height: 4px; cursor: ns-resize; }
        .dt-dock-splitter:hover { background-color: var(--dt-dock-accent); }

        /* 浮动开关按钮（浏览器 / 移动端面板关闭时） */
        .dt-launcher {
          position: absolute; right: 16px; bottom: calc(16px + env(safe-area-inset-bottom, 0px));
          width: 40px; height: 40px; border-radius: 20px; padding: 0; margin: 0;
          display: flex; align-items: center; justify-content: center;
          background-color: #1e293b; border: 1px solid #334155; opacity: 0.85;
          box-shadow: 0 4px 14px rgba(15, 23, 42, 0.35); cursor: pointer;
        }
        .dt-launcher:hover { opacity: 1; background-color: #0f172a; }
        .dt-launcher.dt-launcher-touch { width: 48px; height: 48px; border-radius: 24px; }

        /* 触屏：加大点按区域；底部停靠时避开系统手势区 */
        .dt-touch .dt-dock-splitter.horizontal { height: 12px; }
        .dt-touch .dt-dock-splitter.vertical { width: 12px; }
        .dt-touch .dt-icon-btn { min-width: 36px; min-height: 36px; }
        .dt-touch .dt-tool { min-height: 36px; }
        .dt-touch .dt-panel-tab { min-height: 36px; }
        .dt-touch.column .dt-dock-panel { padding-bottom: env(safe-area-inset-bottom, 0px); }

        /* ==================== 通用子工具栏与按钮（Perf / Memory / Network / Console） ==================== */
        .dt-full-pane { flex: 1; min-width: 0; min-height: 0; display: flex; flex-direction: column; background-color: var(--dt-bg); }
        .dt-subbar {
          display: flex; align-items: center; gap: 6px; height: 36px; padding: 0 10px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
        }
        .dt-subbar-meta { color: var(--dt-text-secondary); font-size: 11px; white-space: nowrap; }
        .dt-btn {
          display: flex; align-items: center; gap: 5px;
          height: 24px; padding: 0 10px; border-radius: 5px; font-size: 11px; font-weight: 500;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text);
        }
        .dt-btn:hover { background-color: var(--dt-surface-2); }
        .dt-btn:disabled { color: var(--dt-text-muted); background-color: var(--dt-surface); border-color: var(--dt-border-subtle); }
        .dt-btn.on { background-color: var(--dt-accent-soft); border-color: var(--dt-accent-border); color: var(--dt-accent); }
        .dt-btn.primary { background-color: var(--dt-accent); border-color: var(--dt-accent); color: #ffffff; }
        .dt-btn.primary:hover { background-color: var(--dt-accent-hover); }
        .dt-btn.danger { background-color: var(--dt-danger); border-color: var(--dt-danger); color: #ffffff; }
        .dt-pill { padding: 2px 8px; border-radius: 10px; font-size: 11px; font-weight: 600; }
        .dt-pill.danger { color: var(--dt-danger); background-color: var(--dt-danger-soft); border: 1px solid var(--dt-danger-border); }
        .dt-pill.ok { color: var(--dt-ok); background-color: var(--dt-ok-soft); border: 1px solid var(--dt-ok-border); }
        .dt-pill.warn { color: var(--dt-warn); background-color: var(--dt-warn-soft); border: 1px solid var(--dt-warn-border); }
        .dt-pill.info { color: var(--dt-accent); background-color: var(--dt-accent-soft); border: 1px solid var(--dt-accent-border); }

        .dt-filter-group { display: flex; align-items: center; gap: 3px; }
        .dt-chip {
          height: 22px; padding: 0 8px; border-radius: 11px; font-size: 11px; font-weight: 500;
          border: 1px solid transparent; background-color: transparent; color: var(--dt-text-secondary);
        }
        .dt-chip:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-chip.on { background-color: var(--dt-accent-soft); border-color: var(--dt-accent-border); color: var(--dt-accent); }

        /* ==================== Network 面板 ==================== */
        .dt-net-split { flex: 1; min-height: 0; min-width: 0; display: flex; }
        .dt-net-table-wrap { flex: 1; min-width: 0; display: flex; flex-direction: column; }
        .dt-net-head {
          display: flex; align-items: center; height: 26px; padding: 0 10px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
          font-size: 11px; font-weight: 600; color: var(--dt-text-secondary);
        }
        .dt-net-row {
          display: flex; align-items: center; height: 26px; padding: 0 10px;
          border-bottom: 1px solid var(--dt-border-subtle); font-size: 11px; cursor: default;
        }
        .dt-net-row:hover { background-color: var(--dt-row-hover); }
        .dt-net-row.selected { background-color: var(--dt-row-selected); }
        .dt-net-row.err { color: var(--dt-danger); }
        .dt-net-col-name { flex: 3; min-width: 140px; display: flex; align-items: center; gap: 6px; overflow: hidden; padding-right: 8px; }
        .dt-net-name { font-family: monospace; font-weight: 500; color: var(--dt-text); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .dt-net-host { font-size: 10px; color: var(--dt-text-muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .dt-net-col-method { width: 58px; flex-shrink: 0; font-family: monospace; font-weight: 600; font-size: 10px; }
        .dt-net-col-status { width: 64px; flex-shrink: 0; display: flex; align-items: center; }
        .dt-net-col-type { width: 66px; flex-shrink: 0; color: var(--dt-text-secondary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .dt-net-col-size { width: 70px; flex-shrink: 0; text-align: right; font-family: monospace; color: var(--dt-text-secondary); padding-right: 8px; }
        .dt-net-col-time { width: 68px; flex-shrink: 0; text-align: right; font-family: monospace; color: var(--dt-text); padding-right: 8px; }
        .dt-net-col-wf { flex: 2; min-width: 110px; display: flex; align-items: center; height: 14px; }
        .dt-wf-track { position: relative; flex: 1; height: 8px; border-radius: 4px; background-color: var(--dt-surface-2); overflow: hidden; }
        .dt-wf-bar { position: absolute; top: 0; bottom: 0; display: flex; border-radius: 3px; overflow: hidden; min-width: 3px; }
        .dt-wf-seg-queue { background-color: #94a3b8; }
        .dt-wf-seg-dns { background-color: #06b6d4; }
        .dt-wf-seg-conn { background-color: #f97316; }
        .dt-wf-seg-tls { background-color: #a855f7; }
        .dt-wf-seg-send { background-color: #3b82f6; }
        .dt-wf-seg-wait { background-color: #22c55e; }
        .dt-wf-seg-recv { background-color: #0ea5e9; }
        .dt-wf-seg-err { background-color: var(--dt-danger); }

        .dt-method-get { color: var(--dt-accent); }
        .dt-method-post { color: var(--dt-ok); }
        .dt-method-put { color: var(--dt-warn); }
        .dt-method-delete { color: var(--dt-danger); }

        .dt-status-badge {
          padding: 1px 6px; border-radius: 4px; font-family: monospace; font-size: 10px; font-weight: 600;
        }
        .dt-status-badge.s2 { background-color: var(--dt-ok-soft); color: var(--dt-ok); }
        .dt-status-badge.s3 { background-color: var(--dt-accent-soft); color: var(--dt-accent); }
        .dt-status-badge.s4 { background-color: var(--dt-warn-soft); color: var(--dt-warn); }
        .dt-status-badge.s5 { background-color: var(--dt-danger-soft); color: var(--dt-danger); }
        .dt-status-badge.pending { background-color: var(--dt-surface-2); color: var(--dt-text-muted); }

        .dt-net-detail {
          width: 420px; flex-shrink: 0; display: flex; flex-direction: column;
          border-left: 1px solid var(--dt-border); background-color: var(--dt-bg);
        }
        .dt-net-detail-head {
          display: flex; align-items: center; gap: 4px; height: 32px; padding: 0 8px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
        }
        .dt-net-detail-body { flex: 1; min-height: 0; overflow: auto; padding: 10px 12px; display: flex; flex-direction: column; gap: 10px; }
        .dt-net-card { border: 1px solid var(--dt-border); border-radius: 6px; overflow: hidden; background-color: var(--dt-bg); }
        .dt-net-card-title {
          padding: 6px 10px; font-size: 11px; font-weight: 600; color: var(--dt-text-secondary);
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border-subtle);
        }
        .dt-net-kv { display: flex; gap: 8px; padding: 4px 10px; border-bottom: 1px solid var(--dt-border-subtle); font-size: 11px; font-family: monospace; }
        .dt-net-kv-k { width: 130px; flex-shrink: 0; color: var(--dt-text-secondary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .dt-net-kv-v { flex: 1; min-width: 0; color: var(--dt-text); white-space: pre-wrap; }
        .dt-net-code {
          padding: 10px; border-radius: 6px; border: 1px solid var(--dt-border);
          background-color: var(--dt-surface); color: var(--dt-text);
          font-family: monospace; font-size: 11px; line-height: 16px; white-space: pre-wrap;
        }
        .dt-net-summary {
          display: flex; align-items: center; gap: 14px; height: 24px; padding: 0 10px; flex-shrink: 0;
          border-top: 1px solid var(--dt-border); background-color: var(--dt-surface);
          font-size: 11px; color: var(--dt-text-secondary); font-family: monospace;
        }
        .dt-net-empty {
          padding: 36px 24px; display: flex; flex-direction: column; align-items: center; gap: 6px;
          color: var(--dt-text-muted); text-align: center;
        }
        .dt-net-empty-title { font-size: 13px; font-weight: 600; color: var(--dt-text-secondary); }

        /* ==================== Console 面板 ==================== */
        .dt-console-list { flex: 1; min-height: 0; overflow: auto; background-color: var(--dt-bg); }
        .dt-console-row {
          display: flex; align-items: flex-start; gap: 8px; padding: 5px 10px;
          border-bottom: 1px solid var(--dt-border-subtle); font-family: monospace; font-size: 12px;
        }
        .dt-console-row.error { background-color: var(--dt-danger-soft); color: var(--dt-danger); }
        .dt-console-row.warning { background-color: var(--dt-warn-soft); color: var(--dt-warn); }
        .dt-console-row.command { color: var(--dt-accent); font-weight: 600; }
        .dt-console-row.result { color: var(--dt-ok); }
        .dt-console-row.debug { color: var(--dt-text-muted); }
        .dt-console-lvl {
          width: 46px; flex-shrink: 0; font-size: 10px; font-weight: 600; text-transform: uppercase;
          padding: 1px 5px; border-radius: 3px; text-align: center; background-color: var(--dt-surface-2); color: var(--dt-text-secondary);
        }
        .dt-console-msg { flex: 1; min-width: 0; white-space: pre-wrap; }
        .dt-console-src { flex-shrink: 0; font-size: 11px; color: var(--dt-text-muted); }
        .dt-console-prompt {
          display: flex; align-items: center; gap: 6px; height: 34px; padding: 0 10px; flex-shrink: 0;
          border-top: 1px solid var(--dt-border); background-color: var(--dt-surface);
        }
        .dt-console-caret { font-family: monospace; font-weight: 700; color: var(--dt-accent); }
        .dt-console-input {
          flex: 1; min-width: 0; height: 24px; padding: 0 6px; border-radius: 4px;
          border: 1px solid transparent; background-color: transparent; color: var(--dt-text);
          font-family: monospace; font-size: 12px;
        }
        .dt-console-input:focus { border-color: var(--dt-accent); background-color: var(--dt-bg); }

        /* ==================== 性能与内存监控面板 ==================== */
        .dt-pane-body { display: flex; flex-direction: column; gap: 10px; padding: 12px 14px 20px; }
        .dt-kpi-grid { display: flex; flex-wrap: wrap; gap: 10px; }
        .dt-kpi {
          flex: 1; min-width: 150px; padding: 10px 12px; border-radius: 8px;
          border: 1px solid var(--dt-border); background-color: var(--dt-surface);
          display: flex; flex-direction: column; gap: 3px;
        }
        .dt-kpi.ok { border-color: var(--dt-ok-border); background-color: var(--dt-ok-soft); }
        .dt-kpi.warn { border-color: var(--dt-warn-border); background-color: var(--dt-warn-soft); }
        .dt-kpi.bad { border-color: var(--dt-danger-border); background-color: var(--dt-danger-soft); }
        .dt-kpi-label { font-size: 11px; color: var(--dt-text-secondary); font-weight: 500; }
        .dt-kpi-value { font-size: 19px; font-weight: 700; font-family: monospace; color: var(--dt-text); }
        .dt-kpi-sub { font-size: 11px; color: var(--dt-text-secondary); font-family: monospace; }

        .dt-banner {
          padding: 8px 12px; border-radius: 7px; font-size: 11px;
          display: flex; flex-direction: column; gap: 4px;
        }
        .dt-banner.info { background-color: var(--dt-accent-soft); border: 1px solid var(--dt-accent-border); color: var(--dt-accent); }
        .dt-banner.ok { background-color: var(--dt-ok-soft); border: 1px solid var(--dt-ok-border); color: var(--dt-ok); }
        .dt-banner.warn { background-color: var(--dt-warn-soft); border: 1px solid var(--dt-warn-border); color: var(--dt-warn); }
        .dt-leak-title { font-weight: 700; font-size: 12px; color: var(--dt-warn); }
        .dt-leak-row { display: flex; align-items: center; gap: 6px; }
        .dt-leak-badge {
          padding: 1px 5px; border-radius: 3px; font-family: monospace; font-size: 10px; font-weight: 600;
          background-color: var(--dt-surface-2); color: var(--dt-text); flex-shrink: 0;
        }
        .dt-leak-badge.warning { background-color: var(--dt-danger-soft); color: var(--dt-danger); }
        .dt-leak-badge.info { background-color: var(--dt-accent-soft); color: var(--dt-accent); }
        .dt-leak-msg { color: var(--dt-text); }

        .dt-section { border: 1px solid var(--dt-border); border-radius: 8px; overflow: hidden; background-color: var(--dt-bg); }
        .dt-slowmo-bar { background-color: var(--dt-surface-2); border-bottom: 1px solid var(--dt-border); gap: 5px; }
        .dt-slowmo-label { font-size: 11px; font-weight: 600; color: var(--dt-text-secondary); margin-right: 2px; flex-shrink: 0; }
        .dt-perf-bar, .dt-slowmo-bar { height: auto; min-height: 36px; padding: 5px 10px; flex-wrap: wrap; }

        .dt-filmstrip-title { padding: 0; border-bottom: none; background-color: transparent; }
        .dt-filmstrip-preview {
          display: flex; flex-direction: column; align-items: center; gap: 8px;
          padding: 12px 14px; background-color: var(--dt-surface);
          border-top: 1px solid var(--dt-border-subtle);
        }
        .dt-filmstrip-img {
          max-width: 100%; max-height: 420px; border-radius: 6px;
          border: 1px solid var(--dt-border); object-fit: contain;
          background-color: var(--dt-surface-2); cursor: pointer;
        }
        .dt-filmstrip-img:hover { border-color: var(--dt-accent); }
        .dt-filmstrip-placeholder {
          width: 360px; height: 200px; display: flex; align-items: center; justify-content: center;
          border-radius: 6px; border: 1px dashed var(--dt-border); color: var(--dt-text-muted); font-size: 11px;
        }
        .dt-filmstrip-caption { font-family: monospace; font-size: 11px; color: var(--dt-text-secondary); }
        .dt-filmstrip-strip {
          display: flex; align-items: stretch; gap: 8px; padding: 6px 10px;
          overflow-x: auto; overflow-y: hidden; background-color: var(--dt-bg);
        }
        .dt-filmstrip-card {
          display: flex; flex-direction: column; align-items: center; gap: 4px;
          padding: 4px; border-radius: 6px; flex-shrink: 0; width: 128px; cursor: pointer;
          border: 1px solid var(--dt-border); background-color: var(--dt-surface);
        }
        .dt-filmstrip-card:hover { border-color: var(--dt-accent-border); background-color: var(--dt-row-hover); }
        .dt-filmstrip-card.selected { border-color: var(--dt-accent); background-color: var(--dt-accent-soft); }
        .dt-filmstrip-thumb {
          width: 118px; height: 68px; border-radius: 3px; object-fit: contain;
          background-color: var(--dt-surface-2);
        }
        .dt-filmstrip-thumb-empty {
          display: flex; align-items: center; justify-content: center;
          font-family: monospace; font-size: 10px; color: var(--dt-text-muted);
        }
        .dt-filmstrip-meta {
          font-family: monospace; font-size: 10px; color: var(--dt-text-secondary);
          white-space: nowrap; overflow: hidden;
        }
        .dt-lightbox {
          position: fixed; inset: 0; z-index: 9999;
          display: flex; flex-direction: column;
          background-color: rgba(15, 23, 42, 0.88);
        }
        .dt-lightbox-bar {
          display: flex; align-items: center; gap: 6px; flex-wrap: wrap;
          min-height: 40px; padding: 6px 12px; flex-shrink: 0;
          background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border);
        }
        .dt-lightbox-meta {
          font-family: monospace; font-size: 12px; color: var(--dt-text);
          white-space: nowrap; overflow: hidden;
        }
        .dt-lightbox-stage {
          flex: 1; min-height: 0; overflow: auto;
          display: flex; align-items: center; justify-content: center;
          padding: 16px;
        }
        .dt-lightbox-stage.actual { align-items: flex-start; justify-content: flex-start; }
        .dt-lightbox-img {
          max-width: 100%; max-height: 100%; object-fit: contain;
          border-radius: 6px; border: 1px solid var(--dt-border);
          background-color: var(--dt-bg); box-shadow: var(--dt-shadow); cursor: pointer;
        }
        .dt-lightbox-img.actual { max-width: none; max-height: none; flex-shrink: 0; }

        .dt-chart-wrap {
          position: relative; height: 110px; padding: 8px 12px 4px; background-color: var(--dt-surface);
          border-bottom: 1px solid var(--dt-border-subtle); display: flex; align-items: flex-end;
        }
        .dt-chart-budget {
          position: absolute; left: 0; right: 0; height: 1px; background-color: var(--dt-accent); opacity: 0.45;
        }
        .dt-chart-bars { display: flex; align-items: flex-end; gap: 2px; width: 100%; height: 96px; }
        .dt-sample { display: flex; flex-direction: column; justify-content: flex-end; flex: 1; height: 96px; min-width: 1px; cursor: pointer; }
        .dt-sample:hover { background-color: var(--dt-accent-soft); }
        .dt-sample.selected { background-color: var(--dt-accent-soft); border-top: 3px solid var(--dt-accent); }
        .dt-bar { width: 100%; border-radius: 2px 2px 0 0; }
        .dt-bar.ok { background-color: var(--dt-accent); }
        .dt-bar.warn { background-color: var(--dt-warn); }
        .dt-bar.bad { background-color: var(--dt-danger); }
        .dt-legend { display: flex; align-items: center; gap: 12px; padding: 6px 12px; font-size: 11px; color: var(--dt-text-secondary); }
        .dt-legend-item { display: flex; align-items: center; gap: 5px; }
        .dt-legend-dot { width: 8px; height: 8px; border-radius: 2px; }
        .dt-legend-dot.ok { background-color: var(--dt-accent); }
        .dt-legend-dot.warn { background-color: var(--dt-warn); }
        .dt-legend-dot.bad { background-color: var(--dt-danger); }
        .dt-legend-scale { font-family: monospace; color: var(--dt-text-muted); }

        .dt-phase-list { display: flex; flex-direction: column; gap: 6px; padding: 10px 12px; }
        .dt-phase-row { display: flex; align-items: center; gap: 8px; height: 18px; }
        .dt-phase-name { width: 78px; flex-shrink: 0; color: var(--dt-text); font-size: 11px; font-weight: 500; }
        .dt-phase-track { flex: 1; height: 8px; border-radius: 4px; background-color: var(--dt-surface-2); overflow: hidden; }
        .dt-phase-fill { height: 8px; border-radius: 4px; }
        .dt-phase-val { width: 72px; text-align: right; flex-shrink: 0; font-family: monospace; font-size: 11px; color: var(--dt-text); }
        .dt-dirty-bar {
          display: flex; align-items: center; gap: 14px; padding: 6px 12px;
          border-top: 1px solid var(--dt-border-subtle); background-color: var(--dt-surface);
          font-family: monospace; font-size: 11px; color: var(--dt-text-secondary);
        }

        .dt-kv-grid { display: flex; flex-direction: column; }
        .dt-kv-row {
          display: flex; align-items: center; justify-content: space-between;
          height: 26px; padding: 0 12px; border-bottom: 1px solid var(--dt-border-subtle); font-size: 11px;
        }
        .dt-kv-label { color: var(--dt-text-secondary); }
        .dt-kv-value { color: var(--dt-text); font-family: monospace; }
        .dt-delta { font-family: monospace; font-weight: 600; padding: 1px 6px; border-radius: 4px; }
        .dt-delta.up { color: var(--dt-danger); background-color: var(--dt-danger-soft); }
        .dt-delta.down { color: var(--dt-ok); background-color: var(--dt-ok-soft); }
        .dt-delta.flat { color: var(--dt-text-secondary); background-color: var(--dt-surface-2); }
        .dt-delta-sub { border-top: 1px solid var(--dt-border); }
        .dt-sub-heading { padding: 6px 12px; font-size: 11px; font-weight: 600; color: var(--dt-text); background-color: var(--dt-surface); border-bottom: 1px solid var(--dt-border-subtle); }

        .dt-snap-list { display: flex; flex-direction: column; }
        .dt-snap-row {
          display: flex; align-items: center; gap: 8px; height: 28px; padding: 0 12px;
          border-bottom: 1px solid var(--dt-border-subtle); font-size: 11px; white-space: nowrap;
        }
        .dt-snap-row:hover { background-color: var(--dt-row-hover); }
        .dt-snap-row.on { background-color: var(--dt-row-selected); }
        .dt-mem-label { width: 138px; min-width: 92px; max-width: 160px; height: 24px; }
        .dt-snap-label { font-weight: 600; color: var(--dt-text); min-width: 96px; }
        .dt-snap-stat { font-family: monospace; color: var(--dt-text-secondary); font-size: 11px; }
        .dt-snap-btn {
          height: 20px; padding: 0 7px; border-radius: 4px; font-size: 10px;
          border: 1px solid var(--dt-border); background-color: var(--dt-bg); color: var(--dt-text-secondary);
        }
        .dt-snap-btn.on { background-color: var(--dt-accent); border-color: var(--dt-accent); color: #ffffff; }

        /* ==================== 状态栏 ==================== */
        .dt-status {
          display: flex; align-items: center; gap: 12px; height: 24px; padding: 0 10px; flex-shrink: 0;
          border-top: 1px solid var(--dt-border); background-color: var(--dt-surface);
          color: var(--dt-text-secondary); font-size: 11px; white-space: nowrap; overflow: hidden;
        }
        .dt-reason { padding: 4px 9px; color: var(--dt-text-secondary); font-size: 11px; }
        .dt-related { justify-content: flex-start; text-align: left; border-radius: 0; }
        .dt-crumb { flex: 1; min-width: 0; overflow: hidden; color: var(--dt-text); font-family: monospace; }
        .dt-crumb-bar {
          flex: 1; min-width: 0; display: flex; align-items: center; gap: 2px;
          overflow-x: auto; overflow-y: hidden;
        }
        .dt-crumb-btn {
          height: 18px; padding: 0 5px; border: none; border-radius: 3px; flex-shrink: 0;
          background-color: transparent; color: var(--dt-text-secondary);
          font-family: monospace; font-size: 11px; white-space: nowrap;
        }
        .dt-crumb-btn:hover { background-color: var(--dt-surface-2); color: var(--dt-text); }
        .dt-crumb-btn.on { color: var(--dt-accent); font-weight: 600; }
        .dt-crumb-sep { color: var(--dt-text-muted); font-size: 11px; flex-shrink: 0; }
        .dt-source-btn {
          border: none; padding: 0 3px; border-radius: 3px; background-color: transparent;
          color: var(--dt-accent); font-family: monospace; font-size: 11px; cursor: pointer;
        }
        .dt-source-btn:hover { background-color: var(--dt-accent-soft); }
        .dt-conn-btn {
          min-width: 110px; justify-content: center; gap: 5px;
          display: flex; align-items: center; flex-shrink: 0;
          height: 24px; padding: 0 9px; border-radius: 12px;
          border: 1px solid var(--dt-border); background-color: var(--dt-surface-2);
          color: var(--dt-text-secondary); font-size: 11px;
        }
        .dt-conn-btn:hover { border-color: var(--dt-accent-border); color: var(--dt-text); }
        .dt-side-actions-btns { display: flex; align-items: center; gap: 4px; flex-shrink: 0; }
        """;
}
