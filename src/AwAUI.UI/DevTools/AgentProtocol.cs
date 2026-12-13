using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace AwAUI.AgentDebug;

// Shared source: the CLI must not load the UI framework to inspect a session.
internal sealed record AgentWindow(string Id, string Run, int Pid, string Project)
{
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwAUI", "debug-v1");
    internal string Marker => Path.Combine(DirectoryPath, Id + ".json");
    internal string Pipe => "awaui-" + Id;
    internal static string LogPath(string run) => Path.Combine(DirectoryPath, run + ".log");
}

internal sealed record AgentRequest(string Command, string? Target = null, int Since = -1, bool Screenshot = false);

internal sealed record AgentNode(string Ref, string? Parent, string? Tag, string? Id, string? Classes,
    string? Text, string? Component, string? Source, float? Width, float? Height, int Depth);

internal sealed class AgentReply
{
    public string? Error { get; set; }
    public int Revision { get; set; }
    public long Frame { get; set; }
    public bool Pending { get; set; }
    public List<AgentNode>? Nodes { get; set; }
    public bool Truncated { get; set; }
    public Dictionary<string, string>? Styles { get; set; }
    public byte[]? Png { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentWindow))]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentReply))]
internal partial class AgentJson : JsonSerializerContext { }
