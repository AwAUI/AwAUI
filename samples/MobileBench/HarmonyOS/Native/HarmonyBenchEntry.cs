using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Text;

namespace AwAUI.Samples.MobileBench.HarmonyOS;

public static unsafe class HarmonyBenchEntry
{
    static OhosPlatform? s_platform;
    static MobileBenchRunner? s_runner;
    static string? s_outputDir;

    [DllImport("libhilog_ndk.z.so", EntryPoint = "OH_LOG_Print", CallingConvention = CallingConvention.Cdecl)]
    static extern int HiLogPrint(int type, int level, uint domain, byte* tag, byte* fmt, byte* arg);

    static void LogInfo(string message)
    {
        try
        {
            byte[] tag = Encoding.UTF8.GetBytes("AwAUIBench\0");
            byte[] fmt = Encoding.UTF8.GetBytes("%{public}s\0");
            byte[] msg = Encoding.UTF8.GetBytes((message ?? string.Empty) + "\0");
            fixed (byte* pTag = tag)
            fixed (byte* pFmt = fmt)
            fixed (byte* pMsg = msg)
            {
                HiLogPrint(0, 4, 0xD00A001, pTag, pFmt, pMsg);
            }
        }
        catch
        {
        }

        if (!string.IsNullOrEmpty(s_outputDir))
        {
            try
            {
                File.AppendAllText(Path.Combine(s_outputDir!, "bench.log"), message + "\n");
            }
            catch
            {
            }
        }
    }

    sealed class NativeCallbackHostBridge : OhosHostBridge
    {
        readonly delegate* unmanaged[Cdecl]<void> _wakeup;

        public NativeCallbackHostBridge(delegate* unmanaged[Cdecl]<void> wakeup)
        {
            _wakeup = wakeup;
        }

        public override void RequestWakeup()
        {
            if (_wakeup != null) _wakeup();
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int AppInit(
        int width,
        int height,
        double density,
        int backendMode,
        IntPtr outputDirUtf8,
        int outputDirLen,
        delegate* unmanaged[Cdecl]<void> wakeupCallback)
    {
        try
        {
            if (outputDirUtf8 != IntPtr.Zero && outputDirLen > 0)
                s_outputDir = Marshal.PtrToStringUTF8(outputDirUtf8, outputDirLen);

            if (s_runner is not null)
            {
                s_runner.Dispose();
                s_runner = null;
            }
            if (s_platform is not null)
            {
                OhosNativeHost.Detach(s_platform);
                s_platform.Dispose();
                s_platform = null;
            }

            string requested = backendMode == 1 ? "software" : "gpu";
            RenderBackend backend = backendMode == 1
                ? new SoftwareRenderBackend()
                : GlesRenderer.Create(preferGpu: true);

            var hostBridge = wakeupCallback != null
                ? (OhosHostBridge)new NativeCallbackHostBridge(wakeupCallback)
                : new DefaultOhosHostBridge();
            var platform = new OhosPlatform(hostBridge, width, height, density);
            OhosNativeHost.Attach(platform);
            s_platform = platform;

            var runner = new MobileBenchRunner(
                platform,
                backend,
                SystemFonts.Default,
                platformLabel: "HarmonyOS-7.0-Emulator",
                requestedBackend: requested,
                log: LogInfo,
                onCompleteJson: json =>
                {
                    LogInfo("[AWAUI_MOBILE_BENCH] COMPLETE_JSON " + json);
                    if (!string.IsNullOrEmpty(s_outputDir))
                    {
                        try
                        {
                            File.WriteAllText(Path.Combine(s_outputDir!, $"bench-{requested}.json"), json);
                        }
                        catch (Exception ex)
                        {
                            LogInfo("[AWAUI_MOBILE_BENCH] WRITE_JSON_ERR " + ex.Message);
                        }
                    }
                });

            runner.Start();
            s_runner = runner;
            return 0;
        }
        catch (Exception ex)
        {
            LogInfo("[AWAUI_MOBILE_BENCH] INIT_ERROR " + ex);
            return -1;
        }
    }
}
