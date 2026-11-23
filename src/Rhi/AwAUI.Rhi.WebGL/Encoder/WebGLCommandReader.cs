using System;

namespace AwAUI.Rhi.WebGL;

/// <summary>小端序命令缓冲读取器（测试与文档用；解释器在 JS 侧）。</summary>
internal ref struct WebGLCommandReader
{
    readonly ReadOnlySpan<byte> _commands;
    int _position;

    public WebGLCommandReader(ReadOnlySpan<byte> commands)
    {
        _commands = commands;
        _position = 0;
    }

    public bool End => _position >= _commands.Length;

    public byte ReadOpcode() => ReadByte();

    public byte ReadByte()
    {
        if (_position >= _commands.Length) throw new InvalidOperationException("The command buffer ended unexpectedly.");
        return _commands[_position++];
    }

    public int ReadInt32()
    {
        if (_position + 4 > _commands.Length) throw new InvalidOperationException("The command buffer ended unexpectedly.");
        int value = _commands[_position]
                    | (_commands[_position + 1] << 8)
                    | (_commands[_position + 2] << 16)
                    | (_commands[_position + 3] << 24);
        _position += 4;
        return value;
    }

    public unsafe float ReadFloat()
    {
        int value = ReadInt32();
        return *(float*)&value;
    }
}
