using System;
using Android.Content;
using Android.Views;
using Android.Widget;
using AwAUI.Mobile;
using AwAUI.Platform;
using AndroidRect = Android.Graphics.Rect;

namespace AwAUI.Android;

/// <summary>
/// Android 原生输入框长按浮动菜单（<see cref="ActionModeType.Floating"/>：剪切 / 复制 / 粘贴 / 全选）
/// 与 API 28+ 光标放大镜（<see cref="Magnifier"/>）控制器。
/// </summary>
internal sealed class AndroidTextContextMenuController : IDisposable
{
    readonly AndroidWindow _window;
    readonly View _view;
    readonly GestureDetector _gestureDetector;
    readonly LongPressListener _listener;
    ActionMode? _actionMode;
    FloatingActionModeCallback? _actionModeCallback;
    Magnifier? _magnifier;
    bool _magnifierActive;
    bool _disposed;

    public AndroidTextContextMenuController(AndroidWindow window, View view)
    {
        _window = window;
        _view = view;
        _listener = new LongPressListener(this);
        _gestureDetector = new GestureDetector(view.Context, _listener)
        {
            IsLongpressEnabled = true,
        };
    }

    internal bool IsActive => _actionMode is not null || _magnifierActive;

    public void OnTouchEvent(MotionEvent e)
    {
        if (_disposed) return;

        var action = e.ActionMasked;
        if (action == MotionEventActions.Down)
        {
            // 在输入框外点击或开始新触摸前收起浮动菜单
            if (_actionMode is not null)
                Dismiss();
        }

        _gestureDetector.OnTouchEvent(e);

        if (_magnifierActive)
        {
            if (action == MotionEventActions.Move)
            {
                UpdateMagnifier(e.GetX(), e.GetY());
                UpdateCaretForMagnifier(e.GetX(), e.GetY());
            }
            else if (action is MotionEventActions.Up or MotionEventActions.Cancel)
            {
                DismissMagnifier();
                if (_window.TextInputMethod.Client is not null)
                    ShowEditMenu();
            }
        }
    }

    public void ShowEditMenu()
    {
        if (_disposed) return;
        var textInput = _window.TextInputMethod;
        var client = textInput.Client;
        if (client is null) return;

        bool hasClip = textInput.HasClipboardText();
        bool anyAction = MobileTextInputEditing.CanCut(client)
            || MobileTextInputEditing.CanCopy(client)
            || MobileTextInputEditing.CanPaste(client, hasClip)
            || MobileTextInputEditing.CanSelectAll(client);
        if (!anyAction)
        {
            Dismiss();
            return;
        }

        if (_actionMode is not null)
        {
            _actionMode.Invalidate();
            _actionMode.InvalidateContentRect();
            return;
        }

        _actionModeCallback ??= new FloatingActionModeCallback(this);
        _actionMode = _view.StartActionMode(_actionModeCallback, ActionModeType.Floating);
    }

    public void InvalidateRect()
    {
        if (_actionMode is not null)
            _actionMode.InvalidateContentRect();
    }

    public void Dismiss()
    {
        DismissMagnifier();
        if (_actionMode is not null)
        {
            var mode = _actionMode;
            _actionMode = null;
            mode.Finish();
        }
    }

    void OnLongPress(MotionEvent e)
    {
        var textInput = _window.TextInputMethod;
        var client = textInput.Client;
        if (client is null) return;

        double scale = _window.RenderScale;
        var point = new Point((float)(e.GetX() / scale), (float)(e.GetY() / scale));

        // 仅当长按落在当前输入框或其文本附近时触发原生编辑菜单
        if (client.Length > 0)
        {
            int index = MobileTextInputEditing.CharacterIndexAtPoint(client, point);
            var sel = client.Selection.Clamp(client.Length);
            if (sel.IsEmpty && !client.Options.IsPassword)
            {
                var word = MobileTextInputEditing.WordRangeAt(client, index);
                if (!word.IsEmpty)
                {
                    client.Selection = word;
                    textInput.NotifyEditorStateChanged(forceCursorAnchorInfo: true);
                }
            }
        }

        _view.PerformHapticFeedback(FeedbackConstants.LongPress);
        StartMagnifier(e.GetX(), e.GetY());
        ShowEditMenu();
    }

    void StartMagnifier(float xPx, float yPx)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(28)) return;
        EnsureMagnifier();
        if (_magnifier is null) return;
        _magnifierActive = true;
        _magnifier.Show(xPx, yPx);
    }

    void UpdateMagnifier(float xPx, float yPx)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(28) || _magnifier is null) return;
        _magnifier.Show(xPx, yPx);
    }

    void UpdateCaretForMagnifier(float xPx, float yPx)
    {
        var client = _window.TextInputMethod.Client;
        if (client is null || client.Length == 0) return;
        double scale = _window.RenderScale;
        int index = MobileTextInputEditing.CharacterIndexAtPoint(client, new Point((float)(xPx / scale), (float)(yPx / scale)));
        client.Selection = TextInputRange.Caret(index);
        _window.TextInputMethod.NotifyEditorStateChanged(forceCursorAnchorInfo: true);
    }

    void DismissMagnifier()
    {
        _magnifierActive = false;
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
            _magnifier?.Dismiss();
    }

    void EnsureMagnifier()
    {
        if (_magnifier is not null || !OperatingSystem.IsAndroidVersionAtLeast(28)) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            using var builder = new Magnifier.Builder(_view);
            _magnifier = builder.Build();
        }
        else
        {
#pragma warning disable CA1422 // API 28 回退构造函数
            _magnifier = new Magnifier(_view);
#pragma warning restore CA1422
        }
    }

    void PopulateMenu(IMenu menu)
    {
        menu.Clear();
        var textInput = _window.TextInputMethod;
        var client = textInput.Client;
        if (client is null) return;

        bool hasClip = textInput.HasClipboardText();
        int order = 0;
        if (MobileTextInputEditing.CanCut(client))
            menu.Add(0, global::Android.Resource.Id.Cut, order++, global::Android.Resource.String.Cut);
        if (MobileTextInputEditing.CanCopy(client))
            menu.Add(0, global::Android.Resource.Id.Copy, order++, global::Android.Resource.String.Copy);
        if (MobileTextInputEditing.CanPaste(client, hasClip))
            menu.Add(0, global::Android.Resource.Id.Paste, order++, global::Android.Resource.String.Paste);
        if (MobileTextInputEditing.CanSelectAll(client))
            menu.Add(0, global::Android.Resource.Id.SelectAll, order++, global::Android.Resource.String.SelectAll);
    }

    bool HandleMenuItemClick(int itemId, ActionMode mode)
    {
        var textInput = _window.TextInputMethod;
        switch (itemId)
        {
            case global::Android.Resource.Id.Cut:
                textInput.CutSelection();
                mode.Finish();
                return true;

            case global::Android.Resource.Id.Copy:
                textInput.CopySelection();
                mode.Finish();
                return true;

            case global::Android.Resource.Id.Paste:
            case global::Android.Resource.Id.PasteAsPlainText:
                textInput.PasteFromClipboard();
                mode.Finish();
                return true;

            case global::Android.Resource.Id.SelectAll:
                textInput.SelectAll();
                mode.Invalidate();
                mode.InvalidateContentRect();
                return true;

            default:
                return false;
        }
    }

    void ComputeAnchorRect(AndroidRect outRect)
    {
        var client = _window.TextInputMethod.Client;
        if (client is null)
        {
            outRect.Set(0, 0, 0, 0);
            return;
        }
        var sel = client.Selection.Clamp(client.Length);
        var bounds = sel.IsEmpty ? client.GetCaretRect() : client.GetTextBounds(sel);
        if (!bounds.IsFinite)
            bounds = client.GetCaretRect();

        double scale = _window.RenderScale;
        if (!bounds.IsFinite)
        {
            outRect.Set(0, 0, 1, 1);
            return;
        }
        int left = (int)Math.Floor(bounds.X * scale);
        int top = (int)Math.Floor(bounds.Y * scale);
        int right = Math.Max(left + 1, (int)Math.Ceiling(bounds.Right * scale));
        int bottom = Math.Max(top + 1, (int)Math.Ceiling(bounds.Bottom * scale));
        outRect.Set(left, top, right, bottom);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Dismiss();
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            _magnifier?.Dispose();
            _magnifier = null;
        }
        _actionModeCallback?.Dispose();
        _actionModeCallback = null;
        _gestureDetector.Dispose();
        _listener.Dispose();
    }

    sealed class LongPressListener : GestureDetector.SimpleOnGestureListener
    {
        readonly AndroidTextContextMenuController _owner;
        public LongPressListener(AndroidTextContextMenuController owner) => _owner = owner;
        public override void OnLongPress(MotionEvent e) => _owner.OnLongPress(e);
    }

    sealed class FloatingActionModeCallback : ActionMode.Callback2
    {
        readonly AndroidTextContextMenuController _owner;
        public FloatingActionModeCallback(AndroidTextContextMenuController owner) => _owner = owner;

        public override bool OnCreateActionMode(ActionMode? mode, IMenu? menu)
        {
            if (menu is null) return false;
            _owner.PopulateMenu(menu);
            return menu.Size() > 0;
        }

        public override bool OnPrepareActionMode(ActionMode? mode, IMenu? menu)
        {
            if (menu is null) return false;
            _owner.PopulateMenu(menu);
            return menu.Size() > 0;
        }

        public override bool OnActionItemClicked(ActionMode? mode, IMenuItem? item) =>
            mode is not null && item is not null && _owner.HandleMenuItemClick(item.ItemId, mode);

        public override void OnDestroyActionMode(ActionMode? mode)
        {
            if (ReferenceEquals(_owner._actionMode, mode))
                _owner._actionMode = null;
        }

        public override void OnGetContentRect(ActionMode? mode, View? view, AndroidRect? outRect)
        {
            if (outRect is not null)
                _owner.ComputeAnchorRect(outRect);
        }
    }
}
