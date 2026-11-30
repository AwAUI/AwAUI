using System;
using System.IO;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        using var transport = new JsonRpcTransport(stdin, stdout);
        var server = new LanguageServer(transport);
        return await server.RunAsync().ConfigureAwait(false);
    }
}
