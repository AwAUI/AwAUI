namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 命令缓冲的操作码。数值是 C# 编码器与 <c>wwwroot/awaui-webgl.js</c> 解释器之间的契约，改动必须同步两处
/// （tests/AwAUI.Browser.Tests/WebGLEncoderTests 固定了这些数值，node/webgl-smoke.mjs 解释同一套操作）。
/// <para>命令缓冲与数据块都是小端序；整数为 int32，浮点为 IEEE 754 binary32。</para>
/// </summary>
internal static class WebGLOpcode
{
    /// <summary>id:int, width:int, height:int, format:u8, usage:u8, hasFramebuffer:u8。</summary>
    public const byte CreateTexture = 1;

    /// <summary>id:int。</summary>
    public const byte DestroyTexture = 2;

    /// <summary>id:int, x:int, y:int, width:int, height:int, dataOffset:int, dataLength:int（紧密行距）。</summary>
    public const byte UploadTexture = 3;

    /// <summary>srcId:int, srcX:int, srcY:int, width:int, height:int, dstId:int, dstX:int, dstY:int。</summary>
    public const byte CopyTexture = 4;

    /// <summary>targetId:int（0 = 交换链的默认帧缓冲）, width:int, height:int, load:u8, r:f32, g:f32, b:f32, a:f32（预乘）。</summary>
    public const byte BeginPass = 5;

    public const byte EndPass = 6;

    /// <summary>kind:u8, blend:u8。</summary>
    public const byte SetPipeline = 7;

    /// <summary>x:int, y:int, width:int, height:int（附件像素坐标，左上原点）。</summary>
    public const byte SetScissor = 8;

    /// <summary>slot:u8, textureId:int, filter:u8。</summary>
    public const byte SetTexture = 9;

    /// <summary>slot:u8, bufferId:int, rangeOffset:int, rangeLength:int, dataOffset:int, dataLength:int。</summary>
    public const byte SetBuffer = 10;

    /// <summary>slot:u8, dataOffset:int, dataLength:int。</summary>
    public const byte SetUniforms = 11;

    /// <summary>vertexCount:int, instanceCount:int, firstInstance:int。</summary>
    public const byte Draw = 12;

    /// <summary>textureId:int, x:int, y:int, width:int, height:int, destinationAddress:int（WASM 线性内存）。</summary>
    public const byte ReadPixels = 13;

    public const byte Present = 14;

    /// <summary>id:int, sourceCanvasHandle:int, width:int, height:int, format:u8, flipY:u8, premultiplyAlpha:u8。</summary>
    public const byte ImportExternalTexture = 15;
}
