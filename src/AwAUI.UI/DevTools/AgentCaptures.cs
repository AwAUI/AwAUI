using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using JsonObject = AwAUI.Diagnostics.Json.JsonObject;
using JsonValue = AwAUI.Diagnostics.Json.JsonValue;

namespace AwAUI.UI;

/// <summary>One reader per window. Only a running trace keeps a diagnostic subscription alive.</summary>
internal sealed class AgentCaptures(UIDevTools tools) : IDisposable
{
    // ListenAsync serializes requests. Expiry races only with the atomic handoff at stop.
    Connection? _recording;

    sealed class Connection : IDisposable
    {
        readonly DevToolsAgent _agent;
        readonly DevToolsSession _session;
        readonly DevToolsTransport _agentSide;
        public readonly DevToolsClient Client;
        public Timer? Expiry;

        public Connection(UIDevTools tools)
        {
            var (server, client) = InProcTransport.CreatePair();
            _agentSide = server;
            _agent = tools.Agent;
            _session = tools.Connect(server);
            Client = new DevToolsClient(client);
        }

        public async Task OpenAsync(string domain, string target, CancellationToken token)
        {
            var ready = new TaskCompletionSource<DevToolsResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            Client.Hello("awaui debug", null, r => ready.TrySetResult(r));
            var hello = await ready.Task.WaitAsync(token).ConfigureAwait(false);
            if (hello.IsError) throw hello.ToException();
            await Client.CallAsync(domain + ".enable", null, target).WaitAsync(token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            Expiry?.Dispose();
            Client.Dispose();
            Client.Transport.Dispose();
            _agent.Detach(_session);
            _agentSide.Dispose();
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _recording, null)?.Dispose();

    public async Task<AgentReply> QueryAsync(AgentRequest request, CancellationToken token)
    {
        Connection? connection = null;
        try
        {
            string target = tools.Target.Id;
            if (request.Command == "trace.stop")
            {
                connection = Interlocked.Exchange(ref _recording, null);
                if (connection is null) return new() { ErrorCode = "trace_inactive", Error = "No active CLI trace. Start a new recording." };
            }
            else
            {
                if (request.Command == "trace.start" && _recording != null)
                    return new() { ErrorCode = "trace_busy", Error = "A CLI trace is already running in this window." };
                connection = new Connection(tools);
                string domain = request.Command.StartsWith("trace.", StringComparison.Ordinal) ? "Perf" : "Resources";
                await connection.OpenAsync(domain, target, token).ConfigureAwait(false);
            }

            // Never forward a caller-supplied method or parameters to the full inspector.
            (string method, JsonObject? args) = request.Command switch
            {
                "trace.start" => ("Perf.startRecording", null),
                "trace.stop" => ("Perf.stopRecording", new JsonObject { ["inlineFrames"] = true }),
                "trace.show" => ("Perf.getRecording", null),
                "memory.take" when request.Label is not { Length: > 80 } => ("Resources.takeMemorySnapshot",
                    request.Label is null ? null : new JsonObject { ["label"] = request.Label }),
                "memory.list" => ("Resources.listMemorySnapshots", null),
                "memory.diff" when request.BaselineId != request.CurrentId => ("Resources.diffMemorySnapshots",
                    new JsonObject { ["baselineId"] = request.BaselineId, ["currentId"] = request.CurrentId }),
                _ => throw new ArgumentException("Invalid diagnostic request."),
            };
            JsonValue value = await connection.Client.CallAsync(method, args, target).WaitAsync(token).ConfigureAwait(false);
            if (request.Command == "trace.start")
            {
                var owner = connection;
                _recording = owner;
                owner.Expiry = new Timer(_ =>
                {
                    if (Interlocked.CompareExchange(ref _recording, null, owner) == owner) owner.Dispose();
                }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                connection = null;
                value = new JsonObject { ["recording"] = true, ["expiresInSeconds"] = 120 };
            }
            using var document = JsonDocument.Parse(value.ToUtf8Bytes());
            return new AgentReply { Capture = document.RootElement.Clone() };
        }
        catch (Exception ex) when (ex is DevToolsProtocolException or ArgumentException or InvalidOperationException)
        {
            string code = request.Command switch
            {
                "trace.start" when ex.Message.Contains("owns this recording", StringComparison.Ordinal) => "trace_busy",
                "trace.show" => "trace_unavailable",
                "memory.diff" => "snapshot_unavailable",
                _ => "capture_failed",
            };
            return new AgentReply { Error = ex.Message, ErrorCode = code };
        }
        finally { connection?.Dispose(); }
    }
}
