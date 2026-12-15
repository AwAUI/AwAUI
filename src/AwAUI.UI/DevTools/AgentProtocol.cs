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

internal sealed record AgentRequest(string Command, string? Target = null, int Since = -1, bool Screenshot = false,
    string? Label = null, long BaselineId = 0, long CurrentId = 0, int DeltaY = 0, string? Text = null);

internal sealed record AgentNode(string Ref, string? Parent, string? Tag, string? Id, string? Classes,
    string? Text, string? Component, string? Source, float? Width, float? Height, int Depth);

// The latest host tick can differ from the most recently presented frame (AgentReply.Frame).
internal sealed record AgentFrame(long FrameId, bool Rendered, double TotalMs, double BuildMs,
    double StyleMs, double LayoutMs, double PaintMs, double RasterMs);

internal sealed record AgentMemory(long ManagedBytes, long? WorkingSetBytes, long? AllocatedBytes,
    int? ElementCount, int? ComponentCount, long DisplayListBytes, long? TextureBytes);

internal sealed record AgentMetrics(AgentFrame LastFrame, long DroppedFrames, AgentMemory? Memory);

internal sealed class AgentReply
{
    public string? Error { get; set; }
    public int Revision { get; set; }
    public long Frame { get; set; }
    public bool Pending { get; set; }
    public List<AgentNode>? Nodes { get; set; }
    public bool Truncated { get; set; }
    public Dictionary<string, string>? Styles { get; set; }
    public System.Text.Json.JsonElement? Capture { get; set; }
    public string? ErrorCode { get; set; }
    public bool? InputEnabled { get; set; }
    public long HostFrame { get; set; }
    public bool ActionApplied { get; set; }
    public AgentMetrics? Metrics { get; set; }
    public byte[]? Png { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentWindow))]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentReply))]
internal partial class AgentJson : JsonSerializerContext { }
