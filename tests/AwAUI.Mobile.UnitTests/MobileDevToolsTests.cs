using System.Net;
using System.Net.Sockets;
using AwAUI.DevTools;
using AwAUI.Diagnostics.Transport;
using AwAUI.HarmonyOS;
using AwAUI.UI;

namespace AwAUI.Mobile.UnitTests;

/// <summary>
/// 移动端的 DevTools：设备上的内嵌停靠面板（<c>UseDevToolsPanel()</c>）与远程检查（<c>UseRemoteDevTools()</c>，
/// 设备回环地址上的 WebSocket + 端口转发）。用可在任意开发机上运行的鸿蒙构建器走真实的挂载路径。
/// </summary>
[Collection(nameof(OhosAppBuilderCollection))]
public unsafe class MobileDevToolsTests
{
    static UIHost CurrentHost() => ((SingleViewApplicationLifetime)Application.Current!.Lifetime!).Host!;

    [Fact]
    public void Panel_docks_inside_the_phone_view_with_a_touch_launcher()
    {
        try
        {
            // 1080×2340 @3x = 360×780 逻辑像素的竖屏手机
            int result = OhosAppBuilder.Create().UseSoftwareRenderer().UseDevToolsPanel().Init<ProbeRoot>(1080, 2340, 3.0, (delegate* unmanaged[Cdecl]<void>)null);
            Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());

            var host = CurrentHost();
            var dock = Assert.IsType<DevToolsDockHost>(host.Root.RootNode);
            Assert.IsType<ProbeRoot>(dock.Content);
            Assert.False(dock.IsOpen);
            // 面板关闭时只有浮动开关按钮（触屏尺寸），它不属于应用的元素树
            var launcher = Descendants(host.Root.RootElement).Single(e => e.Id == "dt-launcher");
            Assert.True(launcher.HasClass("dt-launcher-touch"));
            Assert.NotNull(launcher.GetAttribute(UIDevTools.InternalAttributeName));

            dock.Open();
            Assert.True(dock.IsOpen);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public async Task Remote_devtools_listen_on_device_loopback_and_accept_a_desktop_panel_client()
    {
        try
        {
            int result = OhosAppBuilder.Create().UseSoftwareRenderer().UseRemoteDevTools(port: 0).Init<ProbeRoot>(800, 600, 2.0, (delegate* unmanaged[Cdecl]<void>)null);
            Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());

            var devTools = CurrentHost().DevTools;
            Assert.NotNull(devTools);
            var endpoint = devTools!.WebSocketEndpoint;
            Assert.NotNull(endpoint);
            // 只绑定回环地址：端口转发（adb / hdc / iproxy）把电脑上的端口接到这里
            Assert.True(IPAddress.IsLoopback(IPAddress.Parse(endpoint!.Host)), endpoint.ToString());
            Assert.Equal("/devtools", endpoint.AbsolutePath);

            // 电脑端面板（RemoteDevToolsSession）使用的同一个传输：WebSocket 握手被 Agent 接受
            using var transport = await WebSocketClientTransport.ConnectAsync(endpoint).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(transport.IsConnected);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public void Busy_port_disables_remote_inspection_without_failing_the_app()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            int result = OhosAppBuilder.Create().UseSoftwareRenderer().UseRemoteDevTools(port).Init<ProbeRoot>(800, 600, 2.0, (delegate* unmanaged[Cdecl]<void>)null);

            Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());
            var devTools = CurrentHost().DevTools;
            Assert.NotNull(devTools);
            Assert.Null(devTools!.WebSocketEndpoint);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
            blocker.Stop();
        }
    }

    [Fact]
    public void Remote_and_in_app_panel_share_one_agent()
    {
        try
        {
            int result = OhosAppBuilder.Create().UseSoftwareRenderer()
                .UseRemoteDevTools(port: 0)
                .UseDevToolsPanel()
                .Init<ProbeRoot>(1080, 2340, 3.0, (delegate* unmanaged[Cdecl]<void>)null);
            Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());

            var host = CurrentHost();
            Assert.IsType<DevToolsDockHost>(host.Root.RootNode);
            Assert.NotNull(host.DevTools!.WebSocketEndpoint);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public void Remote_devtools_listener_stops_when_the_surface_is_recreated()
    {
        try
        {
            Assert.Equal(0, OhosAppBuilder.Create().UseSoftwareRenderer().UseRemoteDevTools(port: 0).Init<ProbeRoot>(800, 600, 2.0, (delegate* unmanaged[Cdecl]<void>)null));
            int port = CurrentHost().DevTools!.WebSocketEndpoint!.Port;

            // 宿主重建 Surface 时再次初始化：上一次的监听先释放，同一个固定端口可以重新绑定
            Assert.Equal(0, OhosAppBuilder.Create().UseSoftwareRenderer().UseRemoteDevTools(port).Init<ProbeRoot>(800, 600, 2.0, (delegate* unmanaged[Cdecl]<void>)null));
            Assert.Equal(port, CurrentHost().DevTools!.WebSocketEndpoint?.Port);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public void Forwarding_commands_and_endpoint_match_the_platform_tools()
    {
        Assert.Equal(9230, OhosAppBuilder.DefaultRemoteDevToolsPort);
        Assert.Equal("adb forward tcp:9230 tcp:9230", RemoteDevToolsForwarding.Adb(9230));
        Assert.Equal("hdc fport tcp:9230 tcp:9230", RemoteDevToolsForwarding.Hdc(9230));
        Assert.Equal("iproxy 9230 9230", RemoteDevToolsForwarding.IProxy(9230));
        Assert.Equal(new Uri("ws://127.0.0.1:9230/devtools"), RemoteDevToolsForwarding.Endpoint(9230));
        Assert.Throws<ArgumentOutOfRangeException>(() => RemoteDevToolsForwarding.Adb(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RemoteDevToolsForwarding.Hdc(70000));
        Assert.Throws<ArgumentOutOfRangeException>(() => OhosAppBuilder.Create().UseRemoteDevTools(-1));
    }

    static IEnumerable<Element> Descendants(Element root)
    {
        yield return root;
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
            foreach (var e in Descendants(child)) yield return e;
    }

    sealed class ProbeRoot : Component
    {
        protected override Node Build() => new Div { Style = "width:100%;height:100%;" };
    }
}
