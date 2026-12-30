using System;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;
using Microsoft.Win32.SafeHandles;

namespace AwAUI.iOS;

// NSItemProvider unlinks its temporary file when the completion handler returns.
// Open it in that handler. POSIX keeps the contents alive through the last reader,
// without copying a potentially large attachment to managed memory or another path.
internal static class IosDropFile
{
    internal static VirtualStorageFile Capture(string path, string? suggestedName, string? extension, string? mime)
    {
        string name = Path.GetFileName(suggestedName?.Replace('\\', '/')) ?? "";
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = Path.GetFileName(path);
        if (!Path.HasExtension(name) && !string.IsNullOrEmpty(extension)) name += "." + extension;
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            var length = RandomAccess.GetLength(handle);
            return new VirtualStorageFile(name,
                () => Task.FromResult<Stream>(new Reader(handle, length)), length, mime);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // Each reader has its own offset. The file factory and every open reader keep
    // the SafeFileHandle alive independently until all references are released.
    sealed class Reader(SafeFileHandle handle, long length) : Stream
    {
        SafeFileHandle? _file = handle;
        long _offset;
        public override bool CanRead => _file is not null;
        public override bool CanSeek => _file is not null;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => _offset;
            set
            {
                ObjectDisposedException.ThrowIf(_file is null, this);
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _offset = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_file is null, this);
            int read = RandomAccess.Read(_file, buffer, _offset);
            _offset += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(Position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        protected override void Dispose(bool disposing) { _file = null; base.Dispose(disposing); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
