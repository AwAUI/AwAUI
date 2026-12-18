using System;
using Android.OS;
using AwAUI.UI;

namespace AwAUI.Android;

/// <summary>
/// AwAUI 应用的 Activity 基类：在 <see cref="AwAUIAndroidActivity"/> 的生命周期、安全区、返回键与配置变更处理之上，
/// 用 <see cref="AndroidAppBuilder"/> 挂载应用。最简写法只需提供主视图：
/// <code>
/// [Activity(Label = "MyApp", MainLauncher = true, Exported = true, ConfigurationChanges = ...)]
/// public sealed class MainActivity : AwAUIActivity
/// {
///     protected override Node CreateMainView(AppHostContext context) => new MainPage();
/// }
/// </code>
/// 已有跨端 <see cref="Application"/> 时改为重写 <see cref="CreateApplication"/>；需要样式表、主题或宿主配置时重写
/// <see cref="Configure"/>。
/// </summary>
public abstract class AwAUIActivity : AwAUIAndroidActivity
{
    /// <summary>
    /// 创建主视图（平台、渲染后端与文本引擎已就绪，可经 <paramref name="context"/> 取平台服务）。
    /// 只在没有重写 <see cref="CreateApplication"/> 时调用。
    /// </summary>
    protected virtual Node CreateMainView(AppHostContext context) =>
        throw new InvalidOperationException(GetType().Name + " must override CreateMainView or CreateApplication.");

    /// <summary>创建应用。默认把 <see cref="CreateMainView"/> 的结果作为整个屏幕的主视图。</summary>
    protected virtual Application CreateApplication(AppHostContext context) =>
        AndroidAppBuilder.ForView(() => CreateMainView(context));

    /// <summary>调整构建器：样式表、字体、渲染器、<c>ConfigureHost</c> 等。默认不做任何修改。</summary>
    protected virtual void Configure(AndroidAppBuilder builder)
    {
    }

    /// <inheritdoc />
    protected sealed override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        var builder = AndroidAppBuilder.Create();
        try
        {
            Configure(builder);
            IDisposable session = builder.Attach(platform, CreateApplication);
            return new Session(session, builder);
        }
        catch
        {
            builder.Dispose();
            throw;
        }
    }

    sealed class Session(IDisposable session, AndroidAppBuilder builder) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                session.Dispose();
            }
            finally
            {
                builder.Dispose();
            }
        }
    }
}
