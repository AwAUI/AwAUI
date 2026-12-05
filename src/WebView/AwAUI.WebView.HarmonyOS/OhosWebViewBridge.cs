using System;

namespace AwAUI.WebView.HarmonyOS;

/// <summary>
/// HarmonyOS ArkTS <c>Web</c> 组件壳控制桥（design/31 §4.6，D57）：
/// 只承担 ArkUI 声明式视图树相关的低频控制（创建/销毁 <c>Web({ controller })</c> 节点、导航、缩放与背景色）；
/// 高频的自定义协议拦截、JS 执行与生命周期回调直接走 <see cref="Interop.OhosArkWebApi"/>（<c>libohweb.so</c>）。
/// </summary>
public abstract class OhosWebViewHostBridge
{
    public virtual void CreateWebComponent(string webTag, WebViewCreationOptions options) { }
    public virtual void DestroyWebComponent(string webTag) { }
    public virtual void LoadUrl(string webTag, string url) { }
    public virtual void LoadData(string webTag, string html, string? baseUrl) { }
    public virtual void GoBack(string webTag) { }
    public virtual void GoForward(string webTag) { }
    public virtual void Stop(string webTag) { }
    public virtual void SetZoomFactor(string webTag, double zoom) { }
    public virtual void SetBackgroundColor(string webTag, uint argb) { }
    public virtual void AddDocumentStartScript(string webTag, string script) { }
    public virtual void ClearBrowsingData(string webTag, WebViewBrowsingDataKinds kinds) { }
}

/// <summary>默认空实现宿主桥（便于无 ArkTS 环境或单元测试派生）。</summary>
public sealed class DefaultOhosWebViewHostBridge : OhosWebViewHostBridge
{
}
