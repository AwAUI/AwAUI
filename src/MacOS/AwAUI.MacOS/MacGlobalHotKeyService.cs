using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 全局快捷键服务（Carbon <c>RegisterEventHotKey</c>，design/59，D95）。
/// 纯 C 函数指针 + <c>[UnmanagedCallersOnly]</c>，NativeAOT 安全。
/// </summary>
internal sealed unsafe class MacGlobalHotKeyService : GlobalHotKeyService
{
    const uint KEventClassKeyboard = 0x6B657962; // 'keyb'
    const uint KEventHotKeyPressed = 5;
    const uint KEventParamDirectObject = 0x2D2D2D2D; // '----'
    const uint TypeEventHotKeyId = 0x686B6964; // 'hkid'
    const uint SignatureAwAui = 0x4157414B; // 'AWAK'

    static readonly object Gate = new();
    static readonly Dictionary<uint, Action> Callbacks = new();
    static IntPtr s_handlerRef;
    static uint s_nextId = 1;

    readonly MacPlatform _platform;
    readonly List<Registration> _registrations = new();
    bool _disposed;

    internal MacGlobalHotKeyService(MacPlatform platform) => _platform = platform;

    public override bool IsSupported => OperatingSystem.IsMacOS() && !_disposed;

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (_disposed || !OperatingSystem.IsMacOS()) return null;
        if (!MacHotKeyLogic.TryMapKeyCode(gesture.Key, out uint keyCode)) return null;

        EnsureHandlerInstalled();
        uint modifiers = MacHotKeyLogic.MapModifiers(gesture.Modifiers);
        uint id;
        lock (Gate) id = s_nextId++;

        var hotKeyId = new EventHotKeyID { Signature = SignatureAwAui, Id = id };
        int status = Carbon.RegisterEventHotKey(keyCode, modifiers, hotKeyId, Carbon.GetApplicationEventTarget(), 0, out IntPtr hotKeyRef);
        if (status != 0 || hotKeyRef == IntPtr.Zero) return null;

        lock (Gate) Callbacks[id] = () => _platform.Dispatcher.Post(callback);
        var reg = new Registration(this, id, hotKeyRef, gesture);
        _registrations.Add(reg);
        return reg;
    }

    static void EnsureHandlerInstalled()
    {
        lock (Gate)
        {
            if (s_handlerRef != IntPtr.Zero) return;
            var spec = new EventTypeSpec { EventClass = KEventClassKeyboard, EventKind = KEventHotKeyPressed };
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int> fn = &OnHotKeyEvent;
            _ = Carbon.InstallEventHandler(Carbon.GetApplicationEventTarget(), (IntPtr)fn, (nuint)1, &spec, IntPtr.Zero, out s_handlerRef);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static int OnHotKeyEvent(IntPtr nextHandler, IntPtr theEvent, IntPtr userData)
    {
        EventHotKeyID hotKeyId = default;
        uint actualType = 0;
        nuint actualSize = 0;
        int status = Carbon.GetEventParameter(
            theEvent, KEventParamDirectObject, TypeEventHotKeyId,
            &actualType, (nuint)sizeof(EventHotKeyID), &actualSize, &hotKeyId);
        if (status == 0 && hotKeyId.Signature == SignatureAwAui)
        {
            Action? cb;
            lock (Gate) Callbacks.TryGetValue(hotKeyId.Id, out cb);
            cb?.Invoke();
        }
        return 0;
    }

    void Unregister(uint id, IntPtr hotKeyRef)
    {
        lock (Gate) Callbacks.Remove(id);
        if (hotKeyRef != IntPtr.Zero) _ = Carbon.UnregisterEventHotKey(hotKeyRef);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var reg in _registrations.ToArray()) reg.Dispose();
        _registrations.Clear();
    }

    sealed class Registration : GlobalHotKeyRegistration
    {
        readonly MacGlobalHotKeyService _owner;
        readonly uint _id;
        IntPtr _hotKeyRef;
        bool _disposed;

        public Registration(MacGlobalHotKeyService owner, uint id, IntPtr hotKeyRef, GlobalHotKeyGesture gesture) : base(gesture)
        {
            _owner = owner;
            _id = id;
            _hotKeyRef = hotKeyRef;
        }

        public override bool IsDisposed => _disposed;

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var r = _hotKeyRef;
            _hotKeyRef = IntPtr.Zero;
            _owner.Unregister(_id, r);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventHotKeyID { public uint Signature; public uint Id; }

    [StructLayout(LayoutKind.Sequential)]
    struct EventTypeSpec { public uint EventClass; public uint EventKind; }

    static class Carbon
    {
        const string Lib = "/System/Library/Frameworks/Carbon.framework/Carbon";

        [DllImport(Lib, ExactSpelling = true)]
        public static extern IntPtr GetApplicationEventTarget();

        [DllImport(Lib, ExactSpelling = true)]
        public static extern int InstallEventHandler(IntPtr target, IntPtr handler, nuint numTypes, EventTypeSpec* list, IntPtr userData, out IntPtr outRef);

        [DllImport(Lib, ExactSpelling = true)]
        public static extern int RegisterEventHotKey(uint inHotKeyCode, uint inHotKeyModifiers, EventHotKeyID inHotKeyID, IntPtr inTarget, uint inOptions, out IntPtr outRef);

        [DllImport(Lib, ExactSpelling = true)]
        public static extern int UnregisterEventHotKey(IntPtr inHotKey);

        [DllImport(Lib, ExactSpelling = true)]
        // ByteCount / ItemCount 为 unsigned long：64 位上必须按指针宽度传递
        public static extern int GetEventParameter(IntPtr inEvent, uint inName, uint inDesiredType, uint* outActualType, nuint inBufferSize, nuint* outActualSize, void* outData);
    }
}
