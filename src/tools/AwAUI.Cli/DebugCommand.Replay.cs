using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;

namespace AwAUI.Cli;

internal static partial class DebugCommand
{
    internal sealed record Step(string Op, string? Target = null, int DeltaY = 0, string? Text = null,
        string? Expect = null, int Ms = 0, string? Key = null);
    internal sealed record Budget(double? P95Ms = null, double? MaxMs = null, int? DroppedFrames = null,
        int MinFrames = 1, double TolerancePercent = 10);
    internal sealed record Plan(Step[] Steps, Budget? Budget = null);

    static readonly JsonSerializerOptions ReplayJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static Plan ReadPlan(string json)
    {
        Plan? plan;
        try { plan = JsonSerializer.Deserialize<Plan>(json, ReplayJson); }
        catch (JsonException ex) { throw new ArgumentException("Invalid replay JSON: " + ex.Message); }
        if (plan?.Steps is not { Length: > 0 and <= 100 }) throw new ArgumentException("Provide 1..100 replay steps.");
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var step = plan.Steps[i];
            if (step is null || step.Op is not ("click" or "hover" or "scroll" or "type" or "key" or "wait" or "pause") ||
                (step.Op == "pause" ? step.Target != null || step.Ms is < 1 or > 5000
                    : step.Op == "key" ? (step.Target is { Length: > 512 } || step.Ms != 0)
                    : string.IsNullOrWhiteSpace(step.Target) || step.Target.Length > 512 || step.Ms != 0) ||
                (step.Op == "type" ? step.Text is not { Length: > 0 and <= 512 } : step.Text != null) ||
                (step.Op == "key" ? string.IsNullOrWhiteSpace(step.Key) || step.Key.Length > 64 : step.Key != null) ||
                (step.Op == "scroll" ? step.DeltaY is 0 or < -4000 or > 4000 : step.DeltaY != 0) ||
                (step.Expect != null && (step.Op != "wait" || step.Expect.IndexOf('=') < 1)))
                throw new ArgumentException($"Invalid replay step {i + 1}.");
        }
        if (!plan.Steps.Any(s => s.Op is "click" or "hover" or "scroll" or "type" or "key"))
            throw new ArgumentException("Replay needs at least one input action.");
        if (plan.Budget is { } b && (b.MinFrames is < 1 or > 2048 || b.DroppedFrames < 0 ||
            b.P95Ms is < 0 or > 120000 || b.MaxMs is < 0 or > 120000 || b.TolerancePercent is < 0 or > 1000))
            throw new ArgumentException("Invalid replay budget.");
        return plan;
    }

    static async Task<string> ReadSmallFile(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 256 * 1024) throw new ArgumentException("Replay file exceeds 256 KiB.");
        return await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
    }

    internal static List<string> EvaluateBudget(Budget b, int count, bool truncated, double p95, double max, int dropped, double? reference)
    {
        var failed = new List<string>();
        if (count < b.MinFrames) failed.Add($"Only {count} frames; need {b.MinFrames}.");
        if (truncated) failed.Add("Trace truncated; shorten the scenario.");
        if (b.P95Ms is { } limit && p95 > limit) failed.Add($"P95 {p95:0.###} ms exceeds {limit} ms.");
        if (b.MaxMs is { } peak && max > peak) failed.Add($"Peak {max:0.###} ms exceeds {peak} ms.");
        if (b.DroppedFrames is { } allowed && dropped > allowed) failed.Add($"Dropped {dropped} frames; allowed {allowed}.");
        if (reference is { } basis && p95 > basis * (1 + b.TolerancePercent / 100))
            failed.Add($"P95 {p95:0.###} ms exceeds baseline {basis:0.###} ms + {b.TolerancePercent}%.");
        return failed;
    }

    static async Task ReplayAsync(AgentWindow window, string path, string? comparison, TextWriter output, bool json, CancellationToken token)
    {
        var plan = ReadPlan(await ReadSmallFile(path, token).ConfigureAwait(false));
        var budget = plan.Budget ?? new Budget();
        string scenario = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan.Steps, ReplayJson)));
        double? reference = null;
        if (comparison != null)
        {
            using var previous = JsonDocument.Parse(await ReadSmallFile(comparison, token).ConfigureAwait(false));
            var root = previous.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("scenario", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() != scenario ||
                !result.TryGetProperty("passed", out var passed) || passed.ValueKind != JsonValueKind.True ||
                !result.TryGetProperty("p95Ms", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !double.IsFinite(number) || number < 0)
                throw new DebugFailure("invalid_baseline", "Use a passing replay report for these exact steps.");
            reference = number;
        }

        async Task<AgentReply> Send(AgentRequest request, CancellationToken ct)
        {
            var reply = await QueryAsync(window, request, ct).ConfigureAwait(false);
            if (reply.Error != null) throw new DebugFailure(reply.ErrorCode ?? "action_failed", reply.Error);
            return reply;
        }

        var status = await Send(new("status"), token).ConfigureAwait(false);
        if (status.InputEnabled != true) throw new DebugFailure("input_disabled", "Use dev --agent --allow-input on a test project.");
        if ((await Send(new("trace.start"), token).ConfigureAwait(false)).Capture is null)
            throw new DebugFailure("unsupported_capture", "Trace start unavailable.");
        int index = 0;
        AgentReply stopped;
        try
        {
            for (; index < plan.Steps.Length; index++)
            {
                var step = plan.Steps[index];
                if (step.Op == "pause") { await Task.Delay(step.Ms, token).ConfigureAwait(false); continue; }
                if (step.Op == "wait")
                {
                    while (true)
                    {
                        var query = await QueryAsync(window, new("inspect", step.Target), token).ConfigureAwait(false);
                        if (query.Error == null && !query.Pending && query.Nodes is { Count: 1 })
                        {
                            if (step.Expect == null) break;
                            try { CheckExpectation(query, step.Expect); break; }
                            catch (InvalidOperationException) { /* A later frame can still satisfy this check. */ }
                        }
                        await Task.Delay(40, token).ConfigureAwait(false);
                    }
                }
                else
                {
                    var response = await Send(new(step.Op, step.Target, DeltaY: step.DeltaY, Text: step.Text, Key: step.Key), token).ConfigureAwait(false);
                    if (!response.ActionApplied) throw new DebugFailure("action_failed", "Input was not dispatched.");
                    // Wait for an actual host tick, not a hot reload revision or an arbitrary delay.
                    while (true)
                    {
                        var next = await Send(new("status"), token).ConfigureAwait(false);
                        if (next.Revision != status.Revision) throw new DebugFailure("replay_interrupted", "Hot reload occurred during replay.");
                        if (next.HostFrame > response.HostFrame) break;
                        await Task.Delay(10, token).ConfigureAwait(false);
                    }
                }
            }
            var last = await Send(new("status"), token).ConfigureAwait(false);
            if (last.Revision != status.Revision || last.Pending) throw new DebugFailure("replay_interrupted", "App changed during replay.");
        }
        catch (Exception ex) when (ex is DebugFailure or OperationCanceledException or TimeoutException)
        {
            string code = ex is DebugFailure failure ? failure.Code : "step_timeout";
            int step = Math.Min(index + 1, plan.Steps.Length);
            throw new DebugFailure(code, $"Replay step {step} ({plan.Steps[step - 1].Op}): {ex.Message}") { Evidence = new { step, scenario } };
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(5000);
            stopped = await Send(new("trace.stop"), cleanup.Token).ConfigureAwait(false);
        }
        if (stopped.Capture is not { } trace) throw new DebugFailure("unsupported_capture", "Trace unavailable.");
        int count = trace.GetProperty("frameCount").GetInt32();
        var summary = trace.GetProperty("summary");
        double p95Ms = summary.GetProperty("p95FrameMs").GetDouble();
        double maxMs = summary.GetProperty("maxFrameMs").GetDouble();
        int droppedFrames = summary.GetProperty("droppedFrames").GetInt32();
        bool truncated = trace.GetProperty("truncated").GetBoolean();
        var violations = EvaluateBudget(budget, count, truncated, p95Ms, maxMs, droppedFrames, reference);
        var report = new { scenario, session = window.Id, steps = index, frames = count, truncated, p95Ms, maxMs, droppedFrames,
            baselineP95Ms = reference, passed = violations.Count == 0, violations };
        if (violations.Count > 0)
            throw new DebugFailure(truncated || count < budget.MinFrames ? "insufficient_samples" : "performance_regression", string.Join(" ", violations)) { Evidence = report };
        output.WriteLine(json ? JsonSerializer.Serialize(new { session = window.Id, operation = "replay", result = report })
            : $"PASS: {index} steps, {count} frames, P95 {p95Ms:0.###} ms, peak {maxMs:0.###} ms, dropped {droppedFrames}.");
    }
}
