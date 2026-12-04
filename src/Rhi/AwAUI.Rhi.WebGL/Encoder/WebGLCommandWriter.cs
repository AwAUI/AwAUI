using System;

namespace AwAUI.Rhi.WebGL;

/// <summary>可增长的小端序字节写入器（命令缓冲与数据块共用）。</summary>
internal sealed class WebGLCommandWriter
{
    byte[] _buffer;
    int _length;

    public WebGLCommandWriter(int capacity = 256) => _buffer = new byte[Math.Max(16, capacity)];

    /// <summary>底层数组（调用方只用前 <see cref="Length"/> 字节）。</summary>
    public byte[] Buffer => _buffer;

    public int Length => _length;

    public ReadOnlySpan<byte> Span => new(_buffer, 0, _length);

    public void Clear() => _length = 0;

    void Ensure(int extra)
    {
        int needed = _length + extra;
        if (needed <= _buffer.Length) return;
        int capacity = _buffer.Length;
        while (capacity < needed) capacity = capacity > int.MaxValue / 2 ? needed : capacity * 2;
        Array.Resize(ref _buffer, capacity);
    }

    public void WriteByte(byte value)
    {
        Ensure(1);
        _buffer[_length++] = value;
    }

    public void WriteInt32(int value)
    {
        Ensure(4);
        _buffer[_length++] = (byte)value;
        _buffer[_length++] = (byte)(value >> 8);
        _buffer[_length++] = (byte)(value >> 16);
        _buffer[_length++] = (byte)(value >> 24);
    }

    public void WriteFloat(float value) => WriteInt32(BitConverter.SingleToInt32Bits(value));

    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        Ensure(data.Length);
        data.CopyTo(new Span<byte>(_buffer, _length, data.Length));
        _length += data.Length;
    }

    /// <summary>用 0 填充到 <paramref name="alignment"/> 的下一个倍数，返回填充后的位置。</summary>
    public int Align(int alignment)
    {
        if (alignment <= 1) return _length;
        int remainder = _length % alignment;
        if (remainder == 0) return _length;
        int pad = alignment - remainder;
        Ensure(pad);
        for (int i = 0; i < pad; i++) _buffer[_length++] = 0;
        return _length;
    }

    /// <summary>对齐到 <paramref name="alignment"/> 后追加，返回数据在缓冲中的偏移。</summary>
    public int Append(ReadOnlySpan<byte> data, int alignment)
    {
        int offset = Align(alignment);
        WriteBytes(data);
        return offset;
    }
}
