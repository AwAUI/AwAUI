using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.D3D11.Interop;

// Direct3D 11 / DXGI / D3DCompiler 的裸互操作声明。只使用操作系统自带的 d3d11.dll / dxgi.dll / d3dcompiler_47.dll，
// 不引入 NuGet（design/11）。所有结构 blittable，布局按 Windows SDK 头文件（x64 指针宽度）。

internal static class D3D11Constants
{
    public const uint SDKVersion = 7;
    public const uint CreateDeviceBgraSupport = 0x20;
    public const int DriverTypeHardware = 1;
    public const int DriverTypeWarp = 5;
    public const int FeatureLevel11_0 = 0xB000;

    // D3D11_USAGE
    public const uint UsageDefault = 0;
    public const uint UsageDynamic = 2;
    public const uint UsageStaging = 3;

    // D3D11_BIND_FLAG
    public const uint BindVertexBuffer = 0x01;
    public const uint BindIndexBuffer = 0x02;
    public const uint BindConstantBuffer = 0x04;
    public const uint BindShaderResource = 0x08;
    public const uint BindRenderTarget = 0x20;

    // D3D11_CPU_ACCESS_FLAG
    public const uint CpuAccessWrite = 0x10000;
    public const uint CpuAccessRead = 0x20000;

    // D3D11_MAP
    public const int MapWrite = 2;
    public const int MapWriteNoOverwrite = 5;
    public const int MapWriteDiscard = 4;
    public const int MapRead = 1;

    // D3D11_PRIMITIVE_TOPOLOGY
    public const int PrimitiveTopologyTriangleStrip = 5;

    // D3D11_SRV_DIMENSION / D3D11_RTV_DIMENSION
    public const int SrvDimensionBuffer = 1;
    public const int SrvDimensionTexture2D = 4;
    public const int RtvDimensionTexture2D = 4;

    // D3D11_QUERY
    public const int QueryEvent = 0;
    public const int QueryTimestamp = 2;
    public const int QueryTimestampDisjoint = 3;

    // D3D11_ASYNC_GETDATA_FLAG
    public const uint AsyncGetDataDoNotFlush = 1;

    // D3D11_FILTER
    public const int FilterMinMagMipPoint = 0;
    public const int FilterMinMagMipLinear = 0x15;

    // D3D11_TEXTURE_ADDRESS_MODE
    public const int TextureAddressClamp = 3;

    // D3D11_COMPARISON_FUNC
    public const int ComparisonAlways = 8;

    // D3D11_BLEND
    public const int BlendZero = 1;
    public const int BlendOne = 2;
    public const int BlendSrcAlpha = 5;
    public const int BlendInvSrcAlpha = 6;
    public const int BlendInvSrc1Color = 17;
    public const int BlendInvSrc1Alpha = 19;

    // D3D11_BLEND_OP
    public const int BlendOpAdd = 1;
    public const int BlendOpMax = 5;

    // D3D11_COLOR_WRITE_ENABLE_ALL
    public const byte ColorWriteEnableAll = 0x0F;

    // D3D11_FILL_MODE / D3D11_CULL_MODE
    public const int FillSolid = 3;
    public const int CullNone = 1;

    // DXGI
    public const int DxgiFormatR32G32B32A32Float = 2;
    public const int DxgiFormatR16G16B16A16Float = 10;
    public const int DxgiFormatR8G8B8A8Unorm = 28;
    public const int DxgiFormatR8Unorm = 61;
    public const int DxgiFormatB8G8R8A8Unorm = 87;

    public const uint DxgiUsageRenderTargetOutput = 0x20;
    public const int DxgiScalingStretch = 0;
    public const int DxgiScalingNone = 1;
    public const int DxgiSwapEffectDiscard = 0;
    public const int DxgiSwapEffectFlipSequential = 3;
    public const int DxgiSwapEffectFlipDiscard = 4;
    public const int DxgiAlphaModePremultiplied = 1;
    public const int DxgiAlphaModeIgnore = 3;

    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int WaitAbandoned = 0x00000080;
    public const int WaitTimeout = 0x00000102;
    public const int DxgiStatusOccluded = 0x087A0001;
    public const int DxgiErrorInvalidCall = unchecked((int)0x887A0001);
    public const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    public const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    public const int D3D11ErrorWasStillDrawing = unchecked((int)0x887A000A);
    public const int DCompositionErrorWindowAlreadyComposed = unchecked((int)0x88980800);

    // D3DCompile
    public const uint CompileEnableStrictness = 1u << 11;
    public const uint CompileOptimizationLevel3 = 1u << 15;
}

/// <summary>COM 接口 IID。</summary>
internal static class D3D11Iids
{
    public static readonly Guid IdxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IdxgiDevice3 = new Guid("6007896c-3244-4afd-bf18-a6d3beda5023");
    public static readonly Guid IdxgiFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    public static readonly Guid IdxgiKeyedMutex = new Guid("9d8e1289-d7b3-465f-8126-250e349af85d");
    public static readonly Guid Id3D11Device1 = new Guid("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
    public static readonly Guid Id3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid Id3D10Multithread = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    public static readonly Guid IdCompositionDevice = new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
    public static readonly Guid IdCompositionTarget = new Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89");
    public static readonly Guid IdCompositionVisual = new Guid("4d93059d-097b-4651-9a60-f0f25116e2f3");
}

/// <summary>dcomp.dll（DirectComposition，Windows 8+）：承载透明预乘 Alpha 交换链，供 Win11 Mica / Acrylic 与逐像素透明窗口合成。</summary>
internal static class DCompNative
{
    [DllImport("dcomp.dll", ExactSpelling = true)]
    public static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr dcompositionDevice);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DxgiSampleDesc
{
    public uint Count;
    public uint Quality;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11BufferDesc
{
    public uint ByteWidth;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
    public uint StructureByteStride;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Texture2DDesc
{
    public uint Width;
    public uint Height;
    public uint MipLevels;
    public uint ArraySize;
    public int Format;
    public DxgiSampleDesc SampleDesc;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11SubresourceData
{
    public IntPtr Data;
    public uint RowPitch;
    public uint DepthPitch;
}

/// <summary>
/// D3D11_SHADER_RESOURCE_VIEW_DESC。Format + ViewDimension 之后是 16 字节的联合体；
/// 这里用显式布局暴露 Buffer（FirstElement/NumElements）与 Texture2D（MostDetailedMip/MipLevels）成员。
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct D3D11ShaderResourceViewDesc
{
    [FieldOffset(0)] public safe int Format;
    [FieldOffset(4)] public safe int ViewDimension;
    [FieldOffset(8)] public safe uint FirstElement;
    [FieldOffset(12)] public safe uint NumElements;
    [FieldOffset(8)] public safe uint MostDetailedMip;
    [FieldOffset(12)] public safe uint MipLevels;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11RenderTargetBlendDesc
{
    public int BlendEnable;
    public int SrcBlend;
    public int DestBlend;
    public int BlendOp;
    public int SrcBlendAlpha;
    public int DestBlendAlpha;
    public int BlendOpAlpha;
    public byte RenderTargetWriteMask;
    public byte Pad0;
    public byte Pad1;
    public byte Pad2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11BlendDesc
{
    public int AlphaToCoverageEnable;
    public int IndependentBlendEnable;
    public D3D11RenderTargetBlendDesc RenderTarget0;
    public D3D11RenderTargetBlendDesc RenderTarget1;
    public D3D11RenderTargetBlendDesc RenderTarget2;
    public D3D11RenderTargetBlendDesc RenderTarget3;
    public D3D11RenderTargetBlendDesc RenderTarget4;
    public D3D11RenderTargetBlendDesc RenderTarget5;
    public D3D11RenderTargetBlendDesc RenderTarget6;
    public D3D11RenderTargetBlendDesc RenderTarget7;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11RasterizerDesc
{
    public int FillMode;
    public int CullMode;
    public int FrontCounterClockwise;
    public int DepthBias;
    public float DepthBiasClamp;
    public float SlopeScaledDepthBias;
    public int DepthClipEnable;
    public int ScissorEnable;
    public int MultisampleEnable;
    public int AntialiasedLineEnable;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11SamplerDesc
{
    public int Filter;
    public int AddressU;
    public int AddressV;
    public int AddressW;
    public float MipLODBias;
    public uint MaxAnisotropy;
    public int ComparisonFunc;
    public float BorderColor0;
    public float BorderColor1;
    public float BorderColor2;
    public float BorderColor3;
    public float MinLOD;
    public float MaxLOD;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Viewport
{
    public float TopLeftX;
    public float TopLeftY;
    public float Width;
    public float Height;
    public float MinDepth;
    public float MaxDepth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Rect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Box
{
    public uint Left;
    public uint Top;
    public uint Front;
    public uint Right;
    public uint Bottom;
    public uint Back;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11MappedSubresource
{
    public IntPtr Data;
    public uint RowPitch;
    public uint DepthPitch;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11QueryDesc
{
    public int Query;
    public uint MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11QueryTimestampDisjoint
{
    public ulong Frequency;
    public int Disjoint;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DxgiSwapChainDesc1
{
    public uint Width;
    public uint Height;
    public int Format;
    public int Stereo;
    public DxgiSampleDesc SampleDesc;
    public uint BufferUsage;
    public uint BufferCount;
    public int Scaling;
    public int SwapEffect;
    public int AlphaMode;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DxgiAdapterDesc
{
    public unsafe fixed char Description[128];
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public UIntPtr DedicatedVideoMemory;
    public UIntPtr DedicatedSystemMemory;
    public UIntPtr SharedSystemMemory;
    public uint AdapterLuidLow;
    public int AdapterLuidHigh;
}

/// <summary>d3d11.dll / d3dcompiler_47.dll 的入口点（只在 Windows 上可解析）。</summary>
internal static unsafe class D3D11Native
{
    public const string D3D11 = "d3d11.dll";
    public const string D3DCompiler = "d3dcompiler_47.dll";
    public const string Kernel32 = "kernel32.dll";

    [DllImport(Kernel32, ExactSpelling = true)]
    public static extern int CloseHandle(IntPtr handle);

    [DllImport(D3D11, ExactSpelling = true)]
    public static extern int D3D11CreateDevice(
        IntPtr adapter,
        int driverType,
        IntPtr software,
        uint flags,
        int* featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        out IntPtr device,
        out int featureLevel,
        out IntPtr immediateContext);

    [DllImport(D3DCompiler, ExactSpelling = true)]
    public static extern int D3DCompile(
        IntPtr sourceData,
        UIntPtr sourceDataSize,
        IntPtr sourceName,
        IntPtr defines,
        IntPtr include,
        IntPtr entryPoint,
        IntPtr target,
        uint flags1,
        uint flags2,
        out IntPtr code,
        out IntPtr errorMessages);
}
