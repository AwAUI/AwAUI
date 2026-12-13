using System;
using System.IO;
using AwAUI.AgentDebug;

namespace AwAUI.Cli;

// Only opt-in watch sessions record console output, outside the watched project.
internal sealed class AgentLog : IDisposable
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    readonly StreamWriter _writer;

    public AgentLog()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(AgentWindow.DirectoryPath);
        else Directory.CreateDirectory(AgentWindow.DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _writer = new StreamWriter(new FileStream(AgentWindow.LogPath(Id), FileMode.CreateNew, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
    }

    public void Append(string line)
    {
        try
        {
            if (_writer.BaseStream.Position > 1024 * 1024)
            {
                _writer.BaseStream.SetLength(0);
                _writer.BaseStream.Position = 0;
            }
            _writer.WriteLine(line);
        }
        catch (IOException) { } // A full log volume must not take down dotnet watch.
    }

    public void Dispose()
    {
        _writer.Dispose();
        try { File.Delete(AgentWindow.LogPath(Id)); }
        catch (IOException) { }
    }
}
