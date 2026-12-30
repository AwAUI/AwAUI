using System;
using System.IO;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>
/// A read-only transfer file without a local path. The factory must open a fresh stream for
/// each call, so validation, a preview and a later upload can read the file independently.
/// </summary>
public sealed class VirtualStorageFile : StorageFile
{
    readonly Func<Task<Stream>> _openRead;
    readonly long _size;

    public VirtualStorageFile(string name, Func<Task<Stream>> openRead, long size = -1, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".." || name.IndexOfAny(['/', '\\', '\0']) >= 0)
            throw new ArgumentException("A file name cannot contain a path.", nameof(name));
        if (size < -1) throw new ArgumentOutOfRangeException(nameof(size));
        Name = name;
        ContentType = contentType;
        _openRead = openRead ?? throw new ArgumentNullException(nameof(openRead));
        _size = size;
    }

    public override string Name { get; }
    public override string Path => string.Empty;
    public override string? ContentType { get; }
    public override Task<long> GetSizeAsync() => Task.FromResult(_size);
    public override Task<Stream> OpenReadAsync() => _openRead();
    public override Task<Stream> OpenWriteAsync() =>
        Task.FromException<Stream>(new NotSupportedException("Virtual transfer files are read-only."));
}
