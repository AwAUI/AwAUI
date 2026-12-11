using AwAUI.HotReload.Agent;

/// <summary>
/// .NET <c>DOTNET_STARTUP_HOOKS</c> entry point automatically injected by the VS Code / Rider
/// AwAUI extensions on F5 debug launches. Connects back to the IDE's loopback Hot Reload
/// coordinator without requiring any code changes in the user application.
/// </summary>
internal sealed class StartupHook
{
    public static void Initialize()
    {
        HotReloadAgentClient.StartFromEnvironment();
    }
}
