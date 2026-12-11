using System;
using System.IO;
using System.Threading.Tasks;
using AwAUI.LanguageServer.HotReload;
using AwAUI.LanguageServer.Preview;

namespace AwAUI.LanguageServer;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        using var transport = new JsonRpcTransport(stdin, stdout);
        var service = new AwAuiLanguageService();
        using var hotReload = new HotReloadCoordinator(service);
        using var preview = new PreviewOrchestrator(service);

        var server = new LanguageServer(transport, service);
        server.RegisterHandler(hotReload);
        server.RegisterHandler(preview);
        return await server.RunAsync().ConfigureAwait(false);
    }
}
