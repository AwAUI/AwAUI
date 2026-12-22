using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace AwAUI.AgentDebug;

// Shared source: the CLI must not load the UI framework to inspect a session.
// DevTools: loopback WebSocket endpoint of the full DevTools protocol (JSON-RPC 2.0). The path carries a per-window
// secret, and the marker directory is private to the user, so only this user's tools can find it.
internal sealed record AgentWindow(string Id, string Run, int Pid, string Project, string? DevTools = null)
{
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwAUI", "debug-v1");
    internal string Marker => Path.Combine(DirectoryPath, Id + ".json");
    internal string Pipe => "awaui-" + Id;
    internal static string LogPath(string run) => Path.Combine(DirectoryPath, run + ".log");
}

internal sealed record AgentRequest(string Command, string? Target = null, int Since = -1, bool Screenshot = false,
    string? Label = null, long BaselineId = 0, long CurrentId = 0, int DeltaY = 0, string? Text = null,
    float? X = null, float? Y = null, string? Key = null, int Width = 0, int Height = 0, double Scale = 0,
    string? Theme = null, int Frames = 0, float ScreenshotScale = 0);

internal sealed record AgentNode(string Ref, string? Parent, string? Tag, string? Id, string? Classes,
    string? Text, string? Component, string? Source, float? Width, float? Height, int Depth,
    float? X = null, float? Y = null);

internal sealed record AgentA11yNode(string Ref, string Id, string Role, string? Name, string? Description,
    string? States, float X, float Y, float Width, float Height, int Depth);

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
    public List<AgentA11yNode>? A11yNodes { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
    public double? Scale { get; set; }
    public string? Theme { get; set; }
    public byte[]? Png { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentWindow))]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentReply))]
internal partial class AgentJson : JsonSerializerContext { }
