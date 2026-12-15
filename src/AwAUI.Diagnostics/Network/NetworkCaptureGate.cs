using System;
using System.Collections.Generic;
using System.Threading;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Network;

/// <summary>
/// 进程级网络拦截门控：严格保证<b>没有任何活跃的 Network 会话时，拦截完全处于关闭状态</b>。
/// <see cref="DevToolsHttpHandler"/> 在热路径上只做一次 <see cref="Volatile.Read(ref int)"/> 即可直接穿透，
/// 零对象分配、零流缓冲、零性能开销。
/// </summary>
public static class NetworkCaptureGate
{
    static readonly object s_gate = new();
    static NetworkDevToolsDomain[] s_domains = Array.Empty<NetworkDevToolsDomain>();
    static int s_activeCount;

    /// <summary>用于将 <see cref="DevToolsHttpHandler"/> 与底层 <see cref="DotNetNetworkListener"/> 合并为同一条请求的异步上下文。</summary>
    internal static readonly AsyncLocal<string?> CurrentHandlerRequestId = new();

    /// <summary>当前是否至少有一个 DevTools 会话打开了 Network 面板并启用了拦截。</summary>
    public static bool IsActive => Volatile.Read(ref s_activeCount) > 0;

    internal static NetworkDevToolsDomain[] ActiveDomains => Volatile.Read(ref s_domains);

    internal static void Register(NetworkDevToolsDomain domain)
    {
        lock (s_gate)
        {
            foreach (var d in s_domains)
                if (ReferenceEquals(d, domain)) return;
            var next = new NetworkDevToolsDomain[s_domains.Length + 1];
            Array.Copy(s_domains, next, s_domains.Length);
            next[s_domains.Length] = domain;
            Volatile.Write(ref s_domains, next);
            Volatile.Write(ref s_activeCount, next.Length);
        }
    }

    internal static void Unregister(NetworkDevToolsDomain domain)
    {
        lock (s_gate)
        {
            int idx = Array.IndexOf(s_domains, domain);
            if (idx < 0) return;
            if (s_domains.Length == 1)
            {
                Volatile.Write(ref s_domains, Array.Empty<NetworkDevToolsDomain>());
                Volatile.Write(ref s_activeCount, 0);
                return;
            }
            var next = new NetworkDevToolsDomain[s_domains.Length - 1];
            if (idx > 0) Array.Copy(s_domains, 0, next, 0, idx);
            if (idx < s_domains.Length - 1) Array.Copy(s_domains, idx + 1, next, idx, s_domains.Length - idx - 1);
            Volatile.Write(ref s_domains, next);
            Volatile.Write(ref s_activeCount, next.Length);
        }
    }
}
