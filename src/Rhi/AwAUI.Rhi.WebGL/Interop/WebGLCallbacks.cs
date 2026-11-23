using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;

namespace AwAUI.Rhi.WebGL.Interop;

/// <summary>
/// JS → C#：canvas 的 <c>webglcontextlost</c> / <c>webglcontextrestored</c> 事件。
/// awaui-webgl.js 在创建上下文时登记监听，并（尽力）取得本表的 [JSExport] 入口；取不到时设备只是不会收到通知。
/// </summary>
internal static partial class WebGLCallbacks{
    // canvas 句柄 → 设备。设备创建时登记，释放时移除。
    static readonly object s_gate = new();
    static readonly Dictionary<int, WebGLDevice> s_devices = new();

    internal static void Register(int canvasHandle, WebGLDevice device)
    {
        lock (s_gate) s_devices[canvasHandle] = device;
    }

    internal static void Unregister(int canvasHandle, WebGLDevice device)
    {
        lock (s_gate)
        {
            if (s_devices.TryGetValue(canvasHandle, out var current) && ReferenceEquals(current, device))
                s_devices.Remove(canvasHandle);
        }
    }

    [JSExport]
    internal static void OnContextLost(int canvasHandle)
    {
        WebGLDevice? device;
        lock (s_gate) s_devices.TryGetValue(canvasHandle, out device);
        device?.HandleContextLost();
    }

    [JSExport]
    internal static void OnContextRestored(int canvasHandle)
    {
        WebGLDevice? device;
        lock (s_gate) s_devices.TryGetValue(canvasHandle, out device);
        device?.HandleContextRestored();
    }
}
