using System;
using System.Runtime.InteropServices;
using AwAUI.Mobile;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;
using PlatformTextInputMode = AwAUI.Platform.TextInputMode;

namespace AwAUI.iOS;

/// <summary>AwAUI 文档中的 UTF-16 位置（UITextInput 的位置抽象）。</summary>
internal sealed class AwAUITextPosition : UITextPosition, INSCopying
{
    public AwAUITextPosition(int index) => Index = Math.Max(0, index);
    public int Index { get; }
    public NSObject Copy(NSZone? zone) => new AwAUITextPosition(Index);
}

/// <summary>AwAUI 文档中的 UTF-16 范围（UITextInput 的范围抽象）。</summary>
internal sealed class AwAUITextRange : UITextRange, INSCopying
{
    UITextPosition? _start;
    UITextPosition? _end;

    public AwAUITextRange(int start, int end)
    {
        var r = new TextInputRange(start, end);
        StartIndex = r.Start;
        EndIndex = r.End;
    }

    public int StartIndex { get; }
    public int EndIndex { get; }
    public override bool IsEmpty => StartIndex == EndIndex;
    public override UITextPosition Start => _start ??= new AwAUITextPosition(StartIndex);
    public override UITextPosition End => _end ??= new AwAUITextPosition(EndIndex);
    public NSObject Copy(NSZone? zone) => new AwAUITextRange(StartIndex, EndIndex);
}

/// <summary>单行选区矩形。客户端几何接口只暴露范围第一行，因此当前只能向 UIKit 报告这一段。</summary>
internal sealed class AwAUITextSelectionRect : UITextSelectionRect
{
    readonly CGRect _rect;
    readonly NSWritingDirection _writingDirection;

    public AwAUITextSelectionRect(CGRect rect, bool containsStart, bool containsEnd, NSWritingDirection writingDirection = NSWritingDirection.LeftToRight)
    {
        _rect = rect;
        ContainsStartValue = containsStart;
        ContainsEndValue = containsEnd;
        _writingDirection = writingDirection;
    }

    bool ContainsStartValue { get; }
    bool ContainsEndValue { get; }
    public override CGRect Rect => _rect;
    public override NSWritingDirection WritingDirection => _writingDirection;
    public override bool ContainsStart => ContainsStartValue;
    public override bool ContainsEnd => ContainsEndValue;
    public override bool IsVertical => false;
    public override CGAffineTransform Transform => CGAffineTransform.MakeIdentity();
}

[Adopts("UITextInput")]
[Adopts("UITextInputTraits")]
internal sealed partial class AwAUIView : IUITextInput
{
    static readonly IntPtr SelectionWillChangeSelector = Selector.GetHandle("selectionWillChange:");
    static readonly IntPtr SelectionDidChangeSelector = Selector.GetHandle("selectionDidChange:");
    static readonly IntPtr TextWillChangeSelector = Selector.GetHandle("textWillChange:");
    static readonly IntPtr TextDidChangeSelector = Selector.GetHandle("textDidChange:");
    static readonly UIView EmptyInputView = new(CGRect.Empty);

    readonly NSString _textInputContextIdentifier = new(Guid.NewGuid().ToString());
    UITextInputStringTokenizer? _tokenizer;
    NSObject? _inputDelegate;
    NSDictionary? _markedTextStyle;
    UIEditMenuInteraction? _editMenuInteraction;
    int _platformEditDepth;

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern void ObjcSend(IntPtr receiver, IntPtr selector, IntPtr arg);

    ITextInputClient? TextClient => _owner.TextInput?.Client;

    static int PositionIndex(UITextPosition? position) =>
        position is AwAUITextPosition p ? p.Index : 0;

    static TextInputRange RangeIndex(UITextRange? range, int length)
    {
        if (range is null) return new TextInputRange(0, 0);
        if (range is AwAUITextRange r) return new TextInputRange(r.StartIndex, r.EndIndex).Clamp(length);
        return new TextInputRange(PositionIndex(range.Start), PositionIndex(range.End)).Clamp(length);
    }

    static int NsLocationToOffset(NSRange range, int fallback)
    {
        if (range.Location == NSRange.NotFound || range.Location > int.MaxValue) return fallback;
        return Math.Max(0, (int)range.Location);
    }

    static int ClampNint(nint value)
    {
        if (value > int.MaxValue) return int.MaxValue;
        if (value < int.MinValue) return int.MinValue;
        return (int)value;
    }

    static CGRect ToCGRect(Rect rect)
    {
        if (!rect.IsFinite) return CGRect.Empty;
        return new CGRect(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));
    }

    void SendInputDelegate(IntPtr selector)
    {
        if (_inputDelegate is null) return;
        ObjcSend((IntPtr)_inputDelegate.Handle, selector, (IntPtr)Handle);
    }

    /// <summary>平台发起的编辑：按 UITextInputDelegate 约定包住 will/did 通知，并抑制客户端状态变化造成的重入通知。</summary>
    void PerformTextInputEdit(Action action)
    {
        bool notify = _platformEditDepth == 0 && _inputDelegate is not null;
        if (notify)
        {
            SendInputDelegate(TextWillChangeSelector);
            SendInputDelegate(SelectionWillChangeSelector);
        }
        _platformEditDepth++;
        try
        {
            action();
        }
        finally
        {
            _platformEditDepth--;
            if (notify)
            {
                SendInputDelegate(TextDidChangeSelector);
                SendInputDelegate(SelectionDidChangeSelector);
            }
        }
    }

    /// <summary>客户端自行改内容 / 选区后同步给 UIKit 文本系统。</summary>
    internal void NotifyTextInputClientStateChanged()
    {
        if (_platformEditDepth != 0 || _inputDelegate is null) return;
        SendInputDelegate(TextWillChangeSelector);
        SendInputDelegate(TextDidChangeSelector);
        SendInputDelegate(SelectionWillChangeSelector);
        SendInputDelegate(SelectionDidChangeSelector);
    }

    // UITextInputTraits：按客户端 TextInputOptions 配置软键盘。
    [Export("autocapitalizationType")]
    public UITextAutocapitalizationType AutocapitalizationType => TextClient?.Options.AutoCapitalization switch
    {
        TextInputAutoCapitalization.Sentences => UITextAutocapitalizationType.Sentences,
        TextInputAutoCapitalization.Words => UITextAutocapitalizationType.Words,
        TextInputAutoCapitalization.Characters => UITextAutocapitalizationType.AllCharacters,
        _ => UITextAutocapitalizationType.None,
    };

    [Export("autocorrectionType")]
    public UITextAutocorrectionType AutocorrectionType
    {
        get
        {
            var options = TextClient?.Options ?? default;
            return options.AutoCorrect && options.ShowSuggestions && !options.IsSensitive
                ? UITextAutocorrectionType.Yes
                : UITextAutocorrectionType.No;
        }
    }

    [Export("keyboardType")]
    public UIKeyboardType KeyboardType
    {
        get
        {
            var options = TextClient?.Options ?? default;
            if (options.InputMode != PlatformTextInputMode.Default)
            {
                return options.InputMode switch
                {
                    PlatformTextInputMode.Decimal => UIKeyboardType.DecimalPad,
                    PlatformTextInputMode.Numeric => UIKeyboardType.NumberPad,
                    PlatformTextInputMode.Tel => UIKeyboardType.PhonePad,
                    PlatformTextInputMode.Email => UIKeyboardType.EmailAddress,
                    PlatformTextInputMode.Url => UIKeyboardType.Url,
                    PlatformTextInputMode.Search => UIKeyboardType.WebSearch,
                    _ => UIKeyboardType.Default,
                };
            }
            return options.ContentType switch
            {
                TextInputContentType.Number => UIKeyboardType.DecimalPad,
                TextInputContentType.OneTimeCode => UIKeyboardType.NumberPad,
                TextInputContentType.Email => UIKeyboardType.EmailAddress,
                TextInputContentType.Url => UIKeyboardType.Url,
                TextInputContentType.Search => UIKeyboardType.WebSearch,
                TextInputContentType.Phone => UIKeyboardType.PhonePad,
                _ => UIKeyboardType.Default,
            };
        }
    }

    [Export("keyboardAppearance")]
    public UIKeyboardAppearance KeyboardAppearance => UIKeyboardAppearance.Default;

    [Export("returnKeyType")]
    public UIReturnKeyType ReturnKeyType => TextClient?.Options.ReturnKeyType switch
    {
        TextInputReturnKeyType.Done => UIReturnKeyType.Done,
        TextInputReturnKeyType.Go => UIReturnKeyType.Go,
        TextInputReturnKeyType.Next => UIReturnKeyType.Next,
        TextInputReturnKeyType.Search => UIReturnKeyType.Search,
        TextInputReturnKeyType.Send => UIReturnKeyType.Send,
        _ => UIReturnKeyType.Default,
    };

    [Export("enablesReturnKeyAutomatically")]
    public bool EnablesReturnKeyAutomatically => false;

    [Export("isSecureTextEntry")]
    public bool SecureTextEntry => TextClient?.Options.IsPassword == true;

    [Export("spellCheckingType")]
    public UITextSpellCheckingType SpellCheckingType
    {
        get
        {
            var options = TextClient?.Options ?? default;
            return options.AutoCorrect && options.ShowSuggestions && !options.IsSensitive
                ? UITextSpellCheckingType.Yes
                : UITextSpellCheckingType.No;
        }
    }

    [Export("textContentType")]
    public NSString TextContentType => TextClient?.Options.ContentType switch
    {
        TextInputContentType.Password => UITextContentType.Password,
        TextInputContentType.NewPassword => UITextContentType.NewPassword,
        TextInputContentType.Username => UITextContentType.Username,
        TextInputContentType.OneTimeCode => UITextContentType.OneTimeCode,
        TextInputContentType.Email => UITextContentType.EmailAddress,
        TextInputContentType.Url => UITextContentType.Url,
        TextInputContentType.Phone => UITextContentType.TelephoneNumber,
        _ => null!,
    };

    [Export("smartQuotesType")]
    public UITextSmartQuotesType SmartQuotesType => TextClient?.Options.IsSensitive == true ? UITextSmartQuotesType.No : UITextSmartQuotesType.Default;

    [Export("smartDashesType")]
    public UITextSmartDashesType SmartDashesType => TextClient?.Options.IsSensitive == true ? UITextSmartDashesType.No : UITextSmartDashesType.Default;

    [Export("smartInsertDeleteType")]
    public UITextSmartInsertDeleteType SmartInsertDeleteType => UITextSmartInsertDeleteType.Default;

    [Export("passwordRules")]
    public UITextInputPasswordRules? PasswordRules => null;

    public override UIEditingInteractionConfiguration EditingInteractionConfiguration => UIEditingInteractionConfiguration.Default;
    public override NSString TextInputContextIdentifier => _textInputContextIdentifier;

    public override UIView InputView =>
        TextClient is { Options: { IsReadOnly: true } or { InputMode: PlatformTextInputMode.None } }
            ? EmptyInputView
            : base.InputView!;

    [Export("textInputView")]
    public UIView TextInputView => this;

    /// <summary>
    /// 不要在这里挂 UITextInteraction：它给整个根视图加上 UIKit 的文本手势，单击被识别后会取消视图的原始触摸
    /// （TouchesCancelled 代替 TouchesEnded），所有按钮都不再触发点击。软键盘与输入法只依赖 IUITextInput 与第一响应者，
    /// 光标、选区由 AwAUI 自己绘制，长按选词与编辑菜单见 <see cref="HandleTextLongPress"/>。
    /// </summary>
    internal void InitializeTextInteractions()
    {
        if (OperatingSystem.IsIOSVersionAtLeast(16))
        {
            _editMenuInteraction = new UIEditMenuInteraction(null);
            AddInteraction(_editMenuInteraction);
        }
    }

    public override bool CanPerform(Selector action, NSObject? withSender)
    {
        if (action is null) return false;
        var client = TextClient;
        if (client is not null)
        {
            switch (action.Name)
            {
                case "cut:":
                    return MobileTextInputEditing.CanCut(client);
                case "copy:":
                    return MobileTextInputEditing.CanCopy(client);
                case "paste:":
                    return MobileTextInputEditing.CanPaste(client, UIPasteboard.General.HasStrings);
                case "selectAll:":
                    return MobileTextInputEditing.CanSelectAll(client);
                case "select:":
                    return client.Length > 0
                        && !client.Options.IsPassword
                        && client.Selection.Clamp(client.Length).IsEmpty;
            }
        }
        return base.CanPerform(action, withSender);
    }

    [Export("cut:")]
    public void PerformCut(NSObject? sender)
    {
        if (TextClient is not { } client) return;
        string cutText = string.Empty;
        PerformTextInputEdit(() => MobileTextInputEditing.TryCutSelection(client, out cutText));
        if (cutText.Length > 0)
            UIPasteboard.General.String = Clipboard.LimitLength(cutText);
        DismissTextEditMenu();
    }

    [Export("copy:")]
    public void PerformCopy(NSObject? sender)
    {
        if (TextClient is not { } client) return;
        if (MobileTextInputEditing.TryCopySelection(client, out string text))
            UIPasteboard.General.String = Clipboard.LimitLength(text);
        DismissTextEditMenu();
    }

    [Export("paste:")]
    public void PerformPaste(NSObject? sender)
    {
        if (TextClient is not { } client) return;
        string? text = UIPasteboard.General.String;
        if (string.IsNullOrEmpty(text)) return;
        PerformTextInputEdit(() => MobileTextInputEditing.PasteText(client, text));
        DismissTextEditMenu();
    }

    [Export("selectAll:")]
    public void PerformSelectAll(NSObject? sender)
    {
        if (TextClient is not { } client) return;
        PerformTextInputEdit(() => MobileTextInputEditing.SelectAll(client));
        PresentTextEditMenu();
    }

    [Export("select:")]
    public void PerformSelectWord(NSObject? sender)
    {
        if (TextClient is not { } client || client.Options.IsPassword || client.Length == 0) return;
        PerformTextInputEdit(() =>
        {
            var sel = client.Selection.Clamp(client.Length);
            var word = MobileTextInputEditing.WordRangeAt(client, sel.Start);
            if (!word.IsEmpty)
                client.Selection = word;
        });
        PresentTextEditMenu();
    }

    internal void HandleTextLongPress(UILongPressGestureRecognizer recognizer)
    {
        if (recognizer.State != UIGestureRecognizerState.Began) return;
        if (TextClient is not { } client) return;

        var pt = recognizer.LocationInView(this);
        if (client.Length > 0 && !client.Options.IsPassword)
        {
            var sel = client.Selection.Clamp(client.Length);
            if (sel.IsEmpty)
            {
                int index = MobileTextInputEditing.CharacterIndexAtPoint(client, new Point((float)pt.X, (float)pt.Y));
                var word = MobileTextInputEditing.WordRangeAt(client, index);
                if (!word.IsEmpty)
                    PerformTextInputEdit(() => client.Selection = word);
            }
        }

        if (!IsFirstResponder)
            BecomeFirstResponder();
        PresentTextEditMenu(pt);
    }

    internal void PresentTextEditMenu(CGPoint? explicitPoint = null)
    {
        if (TextClient is not { } client) return;
        bool anyAction = MobileTextInputEditing.CanCut(client)
            || MobileTextInputEditing.CanCopy(client)
            || MobileTextInputEditing.CanPaste(client, UIPasteboard.General.HasStrings)
            || MobileTextInputEditing.CanSelectAll(client);
        if (!anyAction)
        {
            DismissTextEditMenu();
            return;
        }

        var sel = client.Selection.Clamp(client.Length);
        var bounds = ToCGRect(sel.IsEmpty ? client.GetCaretRect() : client.GetTextBounds(sel));
        var anchor = explicitPoint ?? (bounds.IsEmpty
            ? new CGPoint(Bounds.GetMidX(), Bounds.GetMidY())
            : new CGPoint(bounds.GetMidX(), bounds.Top));

        if (OperatingSystem.IsIOSVersionAtLeast(16) && _editMenuInteraction is not null)
        {
            var config = UIEditMenuConfiguration.Create(null, anchor);
            _editMenuInteraction.PresentEditMenu(config);
        }
        else
        {
#pragma warning disable CA1422 // iOS 15 回退使用 UIMenuController
            var targetRect = bounds.IsEmpty ? new CGRect(anchor.X, anchor.Y, 1, 1) : bounds;
            var menu = UIMenuController.SharedMenuController;
            menu.ShowMenu(this, targetRect);
#pragma warning restore CA1422
        }
    }

    internal void DismissTextEditMenu()
    {
        if (OperatingSystem.IsIOSVersionAtLeast(16) && _editMenuInteraction is not null)
        {
            _editMenuInteraction.DismissMenu();
        }
        else
        {
#pragma warning disable CA1422 // iOS 15 回退使用 UIMenuController
            UIMenuController.SharedMenuController.HideMenu(this);
#pragma warning restore CA1422
        }
    }

    // UITextInput：文本查询与替换。
    public string TextInRange(UITextRange range)
    {
        if (TextClient is not { } client) return string.Empty;
        return client.GetText(RangeIndex(range, client.Length));
    }

    public void ReplaceText(UITextRange range, string text)
    {
        if (TextClient is not { } client) return;
        PerformTextInputEdit(() => client.ReplaceRange(RangeIndex(range, client.Length), text ?? string.Empty));
    }

    // marked text 生命周期：组合文本是客户端文档的一部分，范围直接来自 ITextInputClient.Composition。
    public void SetMarkedText(string markedText, NSRange selectedRange)
    {
        if (TextClient is not { } client) return;
        string text = markedText ?? string.Empty;
        PerformTextInputEdit(() =>
        {
            // 密码框通过 secureTextEntry 关闭组合；若 IME 仍送来预编辑则忽略，最终候选会经 insertText 提交。
            // 不能把每次更新的预编辑直接 Commit，否则 "n" -> "ni" 会插入成 "nni"。
            if (client.Options.IsPassword) return;
            int location = NsLocationToOffset(selectedRange, text.Length);
            int length = selectedRange.Length > int.MaxValue ? 0 : (int)selectedRange.Length;
            location = Math.Min(location, text.Length);
            var selection = new TextInputRange(location, Math.Min(text.Length, location + Math.Max(0, length)));
            client.SetComposition(text, selection);
        });
    }

    public void UnmarkText()
    {
        if (TextClient is not { } client || client.Composition is not { } composition) return;
        PerformTextInputEdit(() => client.Commit(client.GetText(composition)));
    }

    public UITextRange? SelectedTextRange
    {
        get
        {
            if (TextClient is not { } client) return null;
            var sel = client.Selection.Clamp(client.Length);
            return new AwAUITextRange(sel.Start, sel.End);
        }
        set
        {
            if (TextClient is not { } client) return;
            PerformTextInputEdit(() => client.Selection = RangeIndex(value, client.Length));
        }
    }

    public NSDictionary? MarkedTextStyle
    {
        get => _markedTextStyle!;
        set => _markedTextStyle = value;
    }

    public UITextRange MarkedTextRange
    {
        get
        {
            if (TextClient?.Composition is not { } composition) return null!;
            return new AwAUITextRange(composition.Start, composition.End);
        }
    }

    public UITextPosition BeginningOfDocument => new AwAUITextPosition(0);
    public UITextPosition EndOfDocument => new AwAUITextPosition(TextClient?.Length ?? 0);

    public NSObject? WeakInputDelegate
    {
        get => _inputDelegate!;
        set => _inputDelegate = value;
    }

    public NSObject WeakTokenizer => _tokenizer ??= new UITextInputStringTokenizer(this);

    // UITextInput：位置 / 范围换算。移动以字素簇为单位，不拆 UTF-16 代理对、组合字符与 emoji 序列。
    public UITextRange GetTextRange(UITextPosition fromPosition, UITextPosition toPosition) =>
        new AwAUITextRange(PositionIndex(fromPosition), PositionIndex(toPosition));

    public UITextPosition GetPosition(UITextPosition fromPosition, nint offset)
    {
        if (TextClient is not { } client || fromPosition is not AwAUITextPosition position) return null!;
        var moved = MobileTextInputEditing.MoveByGraphemes(client, position.Index, ClampNint(offset));
        return moved is { } index ? new AwAUITextPosition(index) : null!;
    }

    public UITextPosition GetPosition(UITextPosition fromPosition, UITextLayoutDirection inDirection, nint offset)
    {
        if (TextClient is not { } client || fromPosition is not AwAUITextPosition position) return null!;
        bool forward = inDirection is UITextLayoutDirection.Right or UITextLayoutDirection.Down;
        int index = MobileTextInputEditing.MoveInDirection(client, position.Index, forward, ClampNint(offset));
        return new AwAUITextPosition(index);
    }

    public NSComparisonResult ComparePosition(UITextPosition first, UITextPosition second)
    {
        int a = PositionIndex(first), b = PositionIndex(second);
        return a < b ? NSComparisonResult.Ascending : a > b ? NSComparisonResult.Descending : NSComparisonResult.Same;
    }

    public nint GetOffsetFromPosition(UITextPosition fromPosition, UITextPosition toPosition) =>
        PositionIndex(toPosition) - PositionIndex(fromPosition);

    public UITextPosition GetPositionWithinRange(UITextRange range, UITextLayoutDirection direction)
    {
        var r = RangeIndex(range, TextClient?.Length ?? 0);
        bool end = direction is UITextLayoutDirection.Right or UITextLayoutDirection.Down;
        return new AwAUITextPosition(end ? r.End : r.Start);
    }

    public UITextRange GetCharacterRange(UITextPosition byExtendingPosition, UITextLayoutDirection direction)
    {
        if (TextClient is not { } client) return new AwAUITextRange(0, 0);
        int length = Math.Max(0, client.Length);
        int position = Math.Min(PositionIndex(byExtendingPosition), length);
        bool forward = direction is UITextLayoutDirection.Right or UITextLayoutDirection.Down;
        if (forward)
        {
            int end = MobileTextInputEditing.NextGraphemeBoundary(client, position);
            return new AwAUITextRange(position, end);
        }
        int start = MobileTextInputEditing.PreviousGraphemeBoundary(client, position);
        return new AwAUITextRange(start, position);
    }

    public NSWritingDirection GetBaseWritingDirection(UITextPosition forPosition, UITextStorageDirection direction)
    {
        if (TextClient is not { } client) return NSWritingDirection.LeftToRight;
        int length = Math.Max(0, client.Length);
        if (length == 0) return NSWritingDirection.LeftToRight;
        int pos = Math.Clamp(PositionIndex(forPosition), 0, length);
        const int radius = 64;
        int winStart = Math.Max(0, pos - radius);
        int winEnd = Math.Min(length, pos + radius);
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        return MobileAccessibilityMapping.IsRightToLeftAt(slice, pos - winStart)
            ? NSWritingDirection.RightToLeft
            : NSWritingDirection.LeftToRight;
    }

    public void SetBaseWritingDirectionforRange(NSWritingDirection writingDirection, UITextRange range)
    {
        // 文本方向由 AwAUI 文本栈按 Unicode bidi 算法决定，平台桥不覆盖。
    }

    // UITextInput：几何查询，坐标已经是 UIView 使用的客户区逻辑坐标。
    public CGRect GetFirstRectForRange(UITextRange range)
    {
        if (TextClient is not { } client) return CGRect.Empty;
        return ToCGRect(client.GetTextBounds(RangeIndex(range, client.Length)));
    }

    public CGRect GetCaretRectForPosition(UITextPosition? position)
    {
        if (TextClient is not { } client) return CGRect.Empty;
        int index = PositionIndex(position);
        var selection = client.Selection.Clamp(client.Length);
        return ToCGRect(index == selection.End || index == selection.Start
            ? client.GetCaretRect()
            : client.GetTextBounds(TextInputRange.Caret(index)));
    }

    public UITextPosition GetClosestPositionToPoint(CGPoint point)
    {
        if (TextClient is not { } client) return new AwAUITextPosition(0);
        int index = MobileTextInputEditing.CharacterIndexAtPoint(client, new Point((float)point.X, (float)point.Y));
        return new AwAUITextPosition(index);
    }

    public UITextPosition GetClosestPositionToPoint(CGPoint point, UITextRange withinRange)
    {
        if (TextClient is not { } client) return new AwAUITextPosition(0);
        int index = MobileTextInputEditing.CharacterIndexAtPoint(client, new Point((float)point.X, (float)point.Y));
        var range = RangeIndex(withinRange, client.Length);
        return new AwAUITextPosition(Math.Min(range.End, Math.Max(range.Start, index)));
    }

    public UITextRange GetCharacterRangeAtPoint(CGPoint point)
    {
        if (TextClient is not { } client) return new AwAUITextRange(0, 0);
        int index = MobileTextInputEditing.CharacterIndexAtPoint(client, new Point((float)point.X, (float)point.Y));
        var grapheme = MobileTextInputEditing.GraphemeRangeAt(client, index);
        return new AwAUITextRange(grapheme.Start, grapheme.End);
    }

    [Export("selectionRectsForRange:")]
    public UITextSelectionRect[] GetSelectionRects(UITextRange range)
    {
        if (TextClient is not { } client) return Array.Empty<UITextSelectionRect>();
        var r = RangeIndex(range, client.Length);
        if (r.IsEmpty)
        {
            var caret = ToCGRect(client.GetTextBounds(r));
            if (caret.IsEmpty) return Array.Empty<UITextSelectionRect>();
            return new UITextSelectionRect[] { new AwAUITextSelectionRect(caret, containsStart: true, containsEnd: true) };
        }

        string selectedText = client.GetText(r);
        if (selectedText.IndexOf('\n') < 0)
        {
            var rect = ToCGRect(client.GetTextBounds(r));
            if (rect.IsEmpty) return Array.Empty<UITextSelectionRect>();
            var dir = MobileAccessibilityMapping.IsRightToLeftAt(selectedText, 0)
                ? NSWritingDirection.RightToLeft
                : NSWritingDirection.LeftToRight;
            return new UITextSelectionRect[] { new AwAUITextSelectionRect(rect, containsStart: true, containsEnd: true, dir) };
        }

        var rects = new System.Collections.Generic.List<UITextSelectionRect>();
        int segStart = 0;
        while (segStart <= selectedText.Length)
        {
            int nl = selectedText.IndexOf('\n', segStart);
            int segEnd = nl >= 0 ? nl : selectedText.Length;
            var segRange = new TextInputRange(r.Start + segStart, r.Start + segEnd);
            var segRect = ToCGRect(client.GetTextBounds(segRange));
            if (!segRect.IsEmpty)
            {
                bool isFirst = rects.Count == 0;
                bool isLast = nl < 0;
                var dir = MobileAccessibilityMapping.IsRightToLeftAt(selectedText, segStart)
                    ? NSWritingDirection.RightToLeft
                    : NSWritingDirection.LeftToRight;
                rects.Add(new AwAUITextSelectionRect(segRect, containsStart: isFirst, containsEnd: isLast, dir));
            }
            if (nl < 0) break;
            segStart = nl + 1;
        }
        return rects.ToArray();
    }

    [Export("shouldChangeTextInRange:replacementText:")]
    public bool ShouldChangeTextInRange(UITextRange range, string replacementText) => TextClient is not null;
}

internal sealed partial class IosTextInput
{
    public override void NotifyStateChanged()
    {
        if (_view is AwAUIView view) view.NotifyTextInputClientStateChanged();
    }

    public override void ResetComposition()
    {
        if (_view is AwAUIView view) view.DismissTextEditMenu();
        _view.ReloadInputViews();
    }
}
