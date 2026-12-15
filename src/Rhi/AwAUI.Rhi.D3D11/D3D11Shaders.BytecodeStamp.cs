namespace AwAUI.Rhi.D3D11;

internal static partial class D3D11Shaders
{
    // FNV-1a of the base HLSL used to generate D3D11Shaders.Bytecode.g.cs (fxc /Ges /O3).
    // The independently compiled glass entry point is not part of this source.
    internal const uint BytecodeSourceHash = 0x01F3C984u;

    internal static uint SourceHash(string source)
    {
        uint h = 2166136261u;
        foreach (char c in source)
        {
            if (c == '\r') continue; // Windows checkouts may use CRLF.
            h ^= c;
            h *= 16777619u;
        }
        return h;
    }
}
