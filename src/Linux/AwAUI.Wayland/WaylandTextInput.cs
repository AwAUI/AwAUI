using System;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>
/// zwp_text_input_v3 bridge. Protocol state is double-buffered: preedit, commit and delete events are collected and
/// applied only at done. The UTF-8 byte/UTF-16 index conversion and surrounding-text extraction are in
/// <see cref="WaylandTextInputLogic"/> for unit testing.
/// </summary>
internal sealed unsafe class WaylandTextInput : TextInputMethod, IDisposable
{
    readonly WaylandWindow _window;
    readonly WaylandPlatform _platform;
    IntPtr _object;
    IntPtr* _listener;
    GCHandle _selfHandle;
    bool _entered;
    bool _enabled;
    uint _commitSerial;

    string? _pendingPreedit;
    bool _hasPreedit;
    int _preeditCursorBegin = -1;
    int _preeditCursorEnd = -1;
    string? _pendingCommit;
    bool _hasCommit;
    uint _deleteBefore;
    uint _deleteAfter;
    bool _hasDelete;

    string? _lastDocument;
    TextInputRange _lastSelection;
    TextInputRange? _lastComposition;
    Rect _lastCaret;
    TextInputOptions _lastOptions;
    bool _hasPushedState;

    // Keep delegates alive for the lifetime of the native proxy.
    readonly EnterDelegate _enterCb;
    readonly LeaveDelegate _leaveCb;
    readonly PreeditDelegate _preeditCb;
    readonly CommitDelegate _commitCb;
    readonly DeleteDelegate _deleteCb;
    readonly DoneDelegate _doneCb;
    readonly IntPtr _enterPtr;
    readonly IntPtr _leavePtr;
    readonly IntPtr _preeditPtr;
    readonly IntPtr _commitPtr;
    readonly IntPtr _deletePtr;
    readonly IntPtr _donePtr;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void EnterDelegate(IntPtr data, IntPtr obj, IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LeaveDelegate(IntPtr data, IntPtr obj, IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PreeditDelegate(IntPtr data, IntPtr obj, byte* text, int cursorBegin, int cursorEnd);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void CommitDelegate(IntPtr data, IntPtr obj, byte* text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DeleteDelegate(IntPtr data, IntPtr obj, uint before, uint after);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DoneDelegate(IntPtr data, IntPtr obj, uint serial);

    public WaylandTextInput(WaylandWindow window, WaylandPlatform platform)
    {
        _window = window;
        _platform = platform;
        _enterCb = OnEnterStatic;
        _leaveCb = OnLeaveStatic;
        _preeditCb = OnPreeditStatic;
        _commitCb = OnCommitStatic;
        _deleteCb = OnDeleteStatic;
        _doneCb = OnDoneStatic;
        _enterPtr = Marshal.GetFunctionPointerForDelegate(_enterCb);
        _leavePtr = Marshal.GetFunctionPointerForDelegate(_leaveCb);
        _preeditPtr = Marshal.GetFunctionPointerForDelegate(_preeditCb);
        _commitPtr = Marshal.GetFunctionPointerForDelegate(_commitCb);
        _deletePtr = Marshal.GetFunctionPointerForDelegate(_deleteCb);
        _donePtr = Marshal.GetFunctionPointerForDelegate(_doneCb);
    }

    void EnsureObject()
    {
        if (_object != IntPtr.Zero || _platform.TextInputManager == IntPtr.Zero || _platform.Seat == IntPtr.Zero) return;
        _object = MarshalConstructor(_platform.TextInputManager, ZWP_TEXT_INPUT_MANAGER_V3_GET_TEXT_INPUT,
            WlProtocols.ZwpTextInputV3, wl_proxy_get_version(_platform.TextInputManager),
            default, WlArgument.FromPointer(_platform.Seat));
        if (_object == IntPtr.Zero) return;
        _selfHandle = GCHandle.Alloc(this);
        _listener = AllocListenerTable();
        wl_proxy_add_listener(_object, _listener, GCHandle.ToIntPtr(_selfHandle));
    }

    IntPtr* AllocListenerTable()
    {
        var table = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 6);
        table[0] = _enterPtr;
        table[1] = _leavePtr;
        table[2] = _preeditPtr;
        table[3] = _commitPtr;
        table[4] = _deletePtr;
        table[5] = _donePtr;
        return table;
    }

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        if (newClient is null)
        {
            Disable();
        }
        else
        {
            EnsureObject();
            if (_entered) EnableAndPushState(forceEnable: true);
        }
    }

    public override void NotifyStateChanged()
    {
        if (!_enabled || Client is null) return;
        PushState(externalCause: true);
    }

    public override void ResetComposition()
    {
        ClearPending();
        if (_enabled) PushState(externalCause: true);
    }

    void EnableAndPushState(bool forceEnable = false)
    {
        if (_object == IntPtr.Zero) return;
        // text-input-v3 requires enable for every focused text-input change, even within one surface;
        // it also resets the input-method state for the new client.
        if (!_enabled || forceEnable)
        {
            MarshalVoid(_object, ZWP_TEXT_INPUT_V3_ENABLE);
            _enabled = true;
        }
        PushState(force: true);
    }

    void Disable()
    {
        if (_object == IntPtr.Zero || !_enabled) return;
        MarshalVoid(_object, ZWP_TEXT_INPUT_V3_DISABLE);
        CommitRequest();
        _enabled = false;
        _hasPushedState = false;
        ClearPending();
    }

    void PushState(bool force = false, bool externalCause = false)
    {
        if (_object == IntPtr.Zero || Client is not { } client) return;
        var document = client.GetText(new TextInputRange(0, client.Length));
        var selection = client.Selection;
        var composition = client.Composition;
        var caretRect = client.GetCaretRect();
        var options = client.Options;
        if (!force && _hasPushedState
            && string.Equals(document, _lastDocument, StringComparison.Ordinal)
            && selection == _lastSelection && composition == _lastComposition
            && caretRect == _lastCaret && options.Equals(_lastOptions))
            return;

        if (externalCause)
            MarshalVoid(_object, ZWP_TEXT_INPUT_V3_SET_TEXT_CHANGE_CAUSE, WlArgument.FromUint(1)); // other, not input_method
        var surrounding = WaylandTextInputLogic.CreateSurroundingText(document, selection, composition);
        IntPtr text = AllocUtf8(surrounding.Text);
        try
        {
            MarshalVoid(_object, ZWP_TEXT_INPUT_V3_SET_SURROUNDING_TEXT,
                new WlArgument { s = text },
                WlArgument.FromInt(surrounding.CursorUtf8Index),
                WlArgument.FromInt(surrounding.AnchorUtf8Index));
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }

        var (hint, purpose) = WaylandTextInputLogic.MapContentType(options);
        MarshalVoid(_object, ZWP_TEXT_INPUT_V3_SET_CONTENT_TYPE, WlArgument.FromUint(hint), WlArgument.FromUint(purpose));
        var caret = caretRect;
        MarshalVoid(_object, ZWP_TEXT_INPUT_V3_SET_CURSOR_RECTANGLE,
            WlArgument.FromInt((int)Math.Round(caret.X)), WlArgument.FromInt((int)Math.Round(caret.Y)),
            WlArgument.FromInt(Math.Max(0, (int)Math.Round(caret.Width))), WlArgument.FromInt(Math.Max(0, (int)Math.Round(caret.Height))));
        _lastDocument = document;
        _lastSelection = selection;
        _lastComposition = composition;
        _lastCaret = caretRect;
        _lastOptions = options;
        _hasPushedState = true;
        CommitRequest();
    }

    void CommitRequest()
    {
        MarshalVoid(_object, ZWP_TEXT_INPUT_V3_COMMIT);
        unchecked { _commitSerial++; }
    }

    static IntPtr AllocUtf8(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        IntPtr result = Marshal.AllocHGlobal(bytes.Length + 1);
        if (bytes.Length != 0) Marshal.Copy(bytes, 0, result, bytes.Length);
        Marshal.WriteByte(result, bytes.Length, 0);
        return result;
    }

    void OnEnter(IntPtr surface)
    {
        if (surface != _window.WlSurface) return;
        _entered = true;
        if (Client is not null)
        {
            EnsureObject();
            EnableAndPushState();
        }
    }

    void OnLeave(IntPtr surface)
    {
        if (surface != _window.WlSurface) return;
        _entered = false;
        Disable();
    }

    void OnPreedit(byte* text, int cursorBegin, int cursorEnd)
    {
        _hasPreedit = true;
        _pendingPreedit = PtrToStringUtf8(text);
        _preeditCursorBegin = cursorBegin;
        _preeditCursorEnd = cursorEnd;
    }

    void OnCommit(byte* text)
    {
        _hasCommit = true;
        _pendingCommit = PtrToStringUtf8(text);
    }

    void OnDelete(uint before, uint after)
    {
        _hasDelete = true;
        _deleteBefore = before;
        _deleteAfter = after;
    }

    void OnDone(uint serial)
    {
        var client = Client;
        if (client is null || !_enabled)
        {
            ClearPending();
            return;
        }

        // The done serial is the number of commit requests the compositor has seen. If the client has since sent
        // newer state, apply input-method edits but do not echo stale surrounding text back.
        bool current = serial == _commitSerial;

        if ((_hasDelete || _hasCommit || _hasPreedit) && client.Composition is not null)
        {
            // Protocol ordering step 1: the old preedit is conceptually replaced by the cursor before
            // delete_surrounding_text byte counts are interpreted or a commit/new preedit is inserted.
            client.SetComposition(string.Empty, default);
        }

        if (_hasDelete)
        {
            string document = client.GetText(new TextInputRange(0, client.Length));
            int caret = client.Selection.End;
            var range = WaylandTextInputLogic.DeleteRange(document, caret, _deleteBefore, _deleteAfter);
            if (!range.IsEmpty) client.ReplaceRange(range, string.Empty);
        }

        if (_hasCommit && !string.IsNullOrEmpty(_pendingCommit))
            client.Commit(_pendingCommit!);

        if (_hasPreedit)
        {
            string preedit = _pendingPreedit ?? string.Empty;
            if (preedit.Length == 0)
                client.SetComposition(string.Empty, default);
            else
                client.SetComposition(preedit, WaylandTextInputLogic.PreeditSelection(preedit, _preeditCursorBegin, _preeditCursorEnd));
        }

        ClearPending();
        if (current) PushState();
    }

    void ClearPending()
    {
        _pendingPreedit = null;
        _hasPreedit = false;
        _preeditCursorBegin = _preeditCursorEnd = -1;
        _pendingCommit = null;
        _hasCommit = false;
        _deleteBefore = _deleteAfter = 0;
        _hasDelete = false;
    }

    static WaylandTextInput? FromData(IntPtr data) =>
        data != IntPtr.Zero && GCHandle.FromIntPtr(data).Target is WaylandTextInput input ? input : null;

    static void OnEnterStatic(IntPtr data, IntPtr obj, IntPtr surface) => FromData(data)?.OnEnter(surface);
    static void OnLeaveStatic(IntPtr data, IntPtr obj, IntPtr surface) => FromData(data)?.OnLeave(surface);
    static unsafe void OnPreeditStatic(IntPtr data, IntPtr obj, byte* text, int begin, int end) => FromData(data)?.OnPreedit(text, begin, end);
    static unsafe void OnCommitStatic(IntPtr data, IntPtr obj, byte* text) => FromData(data)?.OnCommit(text);
    static void OnDeleteStatic(IntPtr data, IntPtr obj, uint before, uint after) => FromData(data)?.OnDelete(before, after);
    static void OnDoneStatic(IntPtr data, IntPtr obj, uint serial) => FromData(data)?.OnDone(serial);

    public void Dispose()
    {
        Disable();
        if (_object != IntPtr.Zero)
        {
            MarshalDestroy(_object, ZWP_TEXT_INPUT_V3_DESTROY);
            _object = IntPtr.Zero;
        }
        if (_listener != null)
        {
            Marshal.FreeHGlobal((IntPtr)_listener);
            _listener = null;
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }
}
