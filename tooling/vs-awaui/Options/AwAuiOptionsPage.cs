using System.ComponentModel;
using AwAUI.VisualStudio.Lsp;
using Microsoft.VisualStudio.Shell;

namespace AwAUI.VisualStudio.Options
{
    public enum DefaultDesignerLayout
    {
        SplitPreview,
        CodeOnly,
    }

    /// <summary>
    /// Visual Studio Tools -&gt; Options -&gt; AwAUI settings page.
    /// </summary>
    public sealed class AwAuiOptionsPage : DialogPage
    {
        [Category("Language Server")]
        [DisplayName("Custom awaui-lsp Path")]
        [Description("Optional path to awaui-lsp.dll or awaui-lsp.exe. Leave empty to use the bundled server automatically.")]
        public string CustomLspPath { get; set; } = string.Empty;

        [Category("Designer & Preview")]
        [DisplayName("Default Editor Layout")]
        [Description("Initial layout when opening a .awaui file: side-by-side Split Preview or pure native Code Only.")]
        public DefaultDesignerLayout DefaultLayout { get; set; } = DefaultDesignerLayout.SplitPreview;

        [Category("Designer & Preview")]
        [DisplayName("Live Update While Typing")]
        [Description("Stream unsaved .awaui and .css edits to the Live Preview artboard (150ms debounce, preserves State<T>).")]
        public bool LiveUpdateWhileTyping { get; set; } = true;

        [Category("Designer & Preview")]
        [DisplayName("Sync Code Caret & Design Selection")]
        [Description("Highlight the corresponding element on the Design Surface as you move the caret in .awaui markup.")]
        public bool SyncSelectionWithCode { get; set; } = true;

        [Category("Hot Reload")]
        [DisplayName("Auto Hot Reload on Save During F5 Debug")]
        [Description("Automatically push .awaui and .css patches to running AwAUI apps when saving during F5 debugging.")]
        public bool HotReloadOnSave { get; set; } = true;

        protected override void OnApply(PageApplyEventArgs e)
        {
            base.OnApply(e);
            AwAuiRpcService.Instance.Configure(null, CustomLspPath);
        }
    }
}
