namespace PureCSharpTodo;

/// <summary>
/// 样式仍是标准 CSS（与 .awaui 的 &lt;style&gt; 同一套引擎）。
/// 颜色使用 Fluent 主题的 CSS 变量，因此明暗主题切换不需要改任何 C# 代码。
/// </summary>
public static class AppStyles
{
    public const string Css = """
        .page {
            width: 100%;
            height: 100%;
            display: flex;
            justify-content: center;
            padding: 28px 20px;
            overflow-y: auto;
            background-color: var(--aw-bg);
            color: var(--aw-text);
        }

        .panel {
            width: 100%;
            max-width: 620px;
            align-self: flex-start;
            display: flex;
            flex-direction: column;
            gap: 16px;
            padding: 24px;
            border: 1px solid var(--aw-border);
            border-radius: 12px;
            background-color: var(--aw-surface);
        }

        .header {
            display: flex;
            align-items: flex-start;
            justify-content: space-between;
            gap: 12px;
        }

        .heading {
            display: flex;
            flex-direction: column;
            gap: 4px;
        }

        .title {
            font-size: 22px;
            font-weight: 600;
        }

        .subtitle {
            font-size: 12px;
            color: var(--aw-text-muted);
        }

        .summary-badge {
            padding: 4px 10px;
            border: 1px solid var(--aw-border);
            border-radius: 999px;
            background-color: var(--aw-bg);
            font-size: 12px;
            font-weight: 600;
            white-space: nowrap;
        }

        .composer {
            display: flex;
            align-items: center;
            gap: 8px;
        }

        .draft-input {
            flex: 1;
            min-width: 0;
        }

        .toolbar {
            display: flex;
            align-items: center;
            justify-content: space-between;
            flex-wrap: wrap;
            gap: 8px;
        }

        .filters,
        .bulk-actions {
            display: flex;
            align-items: center;
            gap: 6px;
        }

        .filter-btn.is-selected {
            background-color: var(--aw-accent);
            border-color: var(--aw-accent);
            color: var(--aw-accent-text);
        }

        .list {
            display: flex;
            flex-direction: column;
            gap: 8px;
        }

        .todo-row {
            display: flex;
            align-items: center;
            gap: 10px;
            padding: 10px 12px;
            border: 1px solid var(--aw-border);
            border-radius: 8px;
            background-color: var(--aw-control);
        }

        .todo-title {
            flex: 1;
            min-width: 0;
        }

        .todo-row.is-done .todo-title {
            color: var(--aw-text-muted);
            text-decoration: line-through;
        }

        .delete-btn {
            background-color: transparent;
            border-color: transparent;
            color: var(--aw-text-muted);
        }

        .delete-btn:hover {
            background-color: transparent;
            border-color: transparent;
            color: var(--aw-danger);
        }

        .empty {
            display: flex;
            flex-direction: column;
            align-items: center;
            gap: 4px;
            padding: 28px 16px;
            border: 1px dashed var(--aw-border);
            border-radius: 8px;
        }

        .empty-title {
            font-weight: 600;
        }

        .empty-hint,
        .hint {
            font-size: 12px;
            color: var(--aw-text-muted);
        }

        .footer {
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            padding-top: 12px;
            border-top: 1px solid var(--aw-border);
        }
        """;
}
