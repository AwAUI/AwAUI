using System;
using AwAUI.Desktop;
using WorkspaceApp;

bool dark = Array.IndexOf(args, "--dark") >= 0;
bool nativeChrome = Array.IndexOf(args, "--native-chrome") >= 0;
string? page = Option("--page");

return AwAppBuilder.Create().UseDevToolsPanel().RunApplication(new WorkspaceApplication(page, dark, customChrome: !nativeChrome), args);

string? Option(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
