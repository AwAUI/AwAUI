using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer;

/// <summary>
/// Standard LSP stdio <c>Content-Length</c> framed UTF-8 JSON-RPC 2.0 transport.
/// Operates on arbitrary <see cref="Stream"/> instances for testability and AOT compatibility.
/// </summary>
public sealed class JsonRpcTransport : IDisposable
{
    readonly Stream _input;
    readonly Stream _output;
    readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonRpcTransport(Stream input, Stream output)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <summary>
    /// Reads the next JSON-RPC message framed with <c>Content-Length</c> headers.
    /// Returns <c>null</c> cleanly on EOF.
    /// </summary>
    public async Task<JsonDocument?> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        int contentLength = -1;

        while (true)
        {
            string? line = await ReadHeaderLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (line.Length == 0)
            {
                break;
            }

            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                string headerName = line.Substring(0, colon).Trim();
                if (string.Equals(headerName, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    string valueText = line.Substring(colon + 1).Trim();
                    if (int.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
                    {
                        contentLength = parsed;
                    }
                }
            }
        }

        if (contentLength < 0)
        {
            throw new InvalidDataException("Missing or invalid Content-Length header.");
        }

        byte[] payload = ArrayPool<byte>.Shared.Rent(contentLength);
        try
        {
            int offset = 0;
            while (offset < contentLength)
            {
                int read = await _input.ReadAsync(payload.AsMemory(offset, contentLength - offset), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }
                offset += read;
            }

            return JsonDocument.Parse(payload.AsMemory(0, contentLength));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <summary>
    /// Writes a JSON-RPC payload using <see cref="Utf8JsonWriter"/> with <c>Content-Length</c> framing.
    /// </summary>
    public async Task WriteMessageAsync(Action<Utf8JsonWriter> writePayload, CancellationToken cancellationToken = default)
    {
        if (writePayload is null) throw new ArgumentNullException(nameof(writePayload));

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writePayload(writer);
            writer.Flush();
        }

        ReadOnlyMemory<byte> body = buffer.WrittenMemory;
        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    async Task<string?> ReadHeaderLineAsync(CancellationToken cancellationToken)
    {
        var bytes = new MemoryStream(64);
        var single = new byte[1];
        bool anyRead = false;

        while (true)
        {
            int read = await _input.ReadAsync(single.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (!anyRead) return null;
                break;
            }

            anyRead = true;
            byte b = single[0];
            if (b == (byte)'\n')
            {
                break;
            }
            if (b != (byte)'\r')
            {
                bytes.WriteByte(b);
            }
        }

        return Encoding.ASCII.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
    }

    public void Dispose()
    {
        _writeLock.Dispose();
    }
}
