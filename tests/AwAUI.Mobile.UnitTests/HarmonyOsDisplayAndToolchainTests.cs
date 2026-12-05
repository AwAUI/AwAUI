using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsDisplayAndToolchainTests
{
    [Fact]
    public unsafe void DisplaysChanged_c_abi_handles_single_display_dual_display_primary_switch_and_guards()
    {
        delegate* unmanaged[Cdecl]<OhosNativeDisplayInfo*, int, void> fnDisplaysChanged =
            &OhosDisplayExports.DisplaysChanged;

        // Struct size matches C++ OhosNativeDisplayInfo on 64-bit targets (48 bytes)
        Assert.Equal(48, sizeof(OhosNativeDisplayInfo));

        // Guard: no attached platform -> safe no-op
        var probe = new OhosNativeDisplayInfo
        {
            DisplayId = 0,
            IsPrimary = 1,
            PixelWidth = 1080,
            PixelHeight = 2340,
            Density = 3.0,
            RefreshRate = 120.0,
        };
        fnDisplaysChanged(&probe, 1);

        using var platform = new OhosPlatform(initialPixelWidth: 1080, initialPixelHeight: 2340, initialDensity: 3.0);
        var screens = platform.Screens!;
        int changedCount = 0;
        screens.Changed += () => changedCount++;

        OhosNativeHost.Attach(platform);
        try
        {
            // Invalid / null pointer / non-positive count guards do not throw or fire Changed
            fnDisplaysChanged(null, 2);
            fnDisplaysChanged(&probe, 0);
            fnDisplaysChanged(&probe, -3);
            Assert.Equal(0, changedCount);

            // 1) Single display
            var single = new OhosNativeDisplayInfo
            {
                DisplayId = 0,
                IsPrimary = 1,
                PixelWidth = 1260,
                PixelHeight = 2720,
                Density = 3.0,
                RefreshRate = 120.0,
                WorkAreaX = 0f,
                WorkAreaY = 40f,
                WorkAreaWidth = 420f,
                WorkAreaHeight = 840f,
            };
            fnDisplaysChanged(&single, 1);

            Assert.Equal(1, changedCount);
            Assert.Single(screens.All);
            Assert.True(screens.Primary.IsPrimary);
            Assert.Equal("HarmonyOS Display 0", screens.Primary.Name);
            Assert.Equal(3.0, screens.Primary.Scaling);
            Assert.Equal(new Rect(0, 0, 420, 2720f / 3f), screens.Primary.Bounds);
            Assert.Equal(new Rect(0, 40, 420, 840), screens.Primary.WorkingArea);

            // 2) Dual display: laptop built-in + external 4K monitor
            var dual = stackalloc OhosNativeDisplayInfo[2];
            dual[0] = new OhosNativeDisplayInfo
            {
                DisplayId = 0,
                IsPrimary = 1,
                PixelWidth = 2560,
                PixelHeight = 1600,
                Density = 2.0,
                RefreshRate = 120.0,
                WorkAreaX = 0f,
                WorkAreaY = 0f,
                WorkAreaWidth = 1280f,
                WorkAreaHeight = 760f,
            };
            dual[1] = new OhosNativeDisplayInfo
            {
                DisplayId = 1,
                IsPrimary = 0,
                PixelWidth = 3840,
                PixelHeight = 2160,
                Density = 2.0,
                RefreshRate = 60.0,
                WorkAreaX = 1280f,
                WorkAreaY = 0f,
                WorkAreaWidth = 1920f,
                WorkAreaHeight = 1040f,
            };
            fnDisplaysChanged(dual, 2);

            Assert.Equal(2, changedCount);
            Assert.Equal(2, screens.All.Count);
            Assert.Equal("HarmonyOS Display 0", screens.Primary.Name);
            Assert.True(screens.Primary.IsPrimary);
            Assert.Equal(new Rect(0, 0, 1280, 800), screens.Primary.Bounds);
            Assert.Equal(new Rect(0, 0, 1280, 760), screens.Primary.WorkingArea);

            var ext4K = screens.All[1];
            Assert.Equal("HarmonyOS Display 1", ext4K.Name);
            Assert.False(ext4K.IsPrimary);
            Assert.Equal(2.0, ext4K.Scaling);
            Assert.Equal(new Rect(1280, 0, 1920, 1080), ext4K.Bounds);
            Assert.Equal(new Rect(1280, 0, 1920, 1040), ext4K.WorkingArea);
            Assert.Same(screens.Primary, screens.FromPoint(new Point(400, 300)));
            Assert.Same(ext4K, screens.FromPoint(new Point(2200, 500)));

            // 3) Primary switch: external 4K becomes primary
            dual[0].IsPrimary = 0;
            dual[0].WorkAreaX = 1920f;
            dual[0].WorkAreaWidth = 1280f;
            dual[0].WorkAreaHeight = 760f;

            dual[1].IsPrimary = 1;
            dual[1].WorkAreaX = 0f;
            dual[1].WorkAreaWidth = 1920f;
            dual[1].WorkAreaHeight = 1040f;

            fnDisplaysChanged(dual, 2);

            Assert.Equal(3, changedCount);
            Assert.Equal("HarmonyOS Display 1", screens.Primary.Name);
            Assert.True(screens.Primary.IsPrimary);
            Assert.Equal(new Rect(0, 0, 1920, 1080), screens.Primary.Bounds);
            Assert.Equal(new Rect(0, 0, 1920, 1040), screens.Primary.WorkingArea);
            Assert.False(screens.All[0].IsPrimary);
            Assert.Equal(new Rect(1920, 0, 1280, 800), screens.All[0].Bounds);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public void Build_targets_and_linker_script_support_arm64_and_x86_64_zero_friction_linking()
    {
        string root = FindRepoRoot();
        string targetsPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "build", "AwAUI.HarmonyOS.targets");
        string linkerPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "build", "ohos-clang-link.sh");
        string csprojPath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "AwAUI.HarmonyOS.csproj");
        string cmakePath = Path.Combine(root, "src", "Mobile", "AwAUI.HarmonyOS", "HostShell", "cpp", "CMakeLists.txt");

        Assert.True(File.Exists(targetsPath), $"Missing MSBuild targets file: {targetsPath}");
        Assert.True(File.Exists(linkerPath), $"Missing linker wrapper script: {linkerPath}");

        // Validate targets XML and key auto-linking rules
        var targetsDoc = XDocument.Load(targetsPath);
        string targetsText = File.ReadAllText(targetsPath);
        Assert.NotNull(targetsDoc.Root);
        Assert.Contains("PublishAot", targetsText, StringComparison.Ordinal);
        Assert.Contains("AwAUIHarmonyOS", targetsText, StringComparison.Ordinal);
        Assert.Contains("AwAUIHarmonyOSAutoLink", targetsText, StringComparison.Ordinal);
        Assert.Contains("linux-musl-arm64", targetsText, StringComparison.Ordinal);
        Assert.Contains("linux-musl-x64", targetsText, StringComparison.Ordinal);
        Assert.Contains("OHOS_NDK_HOME", targetsText, StringComparison.Ordinal);
        Assert.Contains("DEVECO_SDK_HOME", targetsText, StringComparison.Ordinal);
        Assert.Contains("CppCompilerAndLinker", targetsText, StringComparison.Ordinal);
        Assert.Contains("ohos-clang-link.sh", targetsText, StringComparison.Ordinal);
        Assert.Contains("ObjCopyName", targetsText, StringComparison.Ordinal);
        Assert.Contains("llvm-objcopy", targetsText, StringComparison.Ordinal);
        Assert.Contains("<LinkerFlavor>lld</LinkerFlavor>", targetsText, StringComparison.Ordinal);
        Assert.Contains("NativeLib", targetsText, StringComparison.Ordinal);
        Assert.Contains("UnmanagedEntryPointsAssembly", targetsText, StringComparison.Ordinal);
        Assert.Contains("-Wl,-soname,lib$(AssemblyName).so", targetsText, StringComparison.Ordinal);

        // Validate linker script contents for both arm64 and x86_64
        string linkerText = File.ReadAllText(linkerPath);
        Assert.Contains("aarch64-linux-musl", linkerText, StringComparison.Ordinal);
        Assert.Contains("aarch64-linux-ohos", linkerText, StringComparison.Ordinal);
        Assert.Contains("x86_64-linux-musl", linkerText, StringComparison.Ordinal);
        Assert.Contains("x86_64-linux-ohos", linkerText, StringComparison.Ordinal);
        Assert.Contains("-fuse-ld=bfd", linkerText, StringComparison.Ordinal);
        Assert.Contains("-fuse-ld=lld", linkerText, StringComparison.Ordinal);
        Assert.Contains("--sysroot", linkerText, StringComparison.Ordinal);

        // Validate NuGet packaging entries in AwAUI.HarmonyOS.csproj
        string csprojText = File.ReadAllText(csprojPath);
        Assert.Contains("build\\", csprojText, StringComparison.Ordinal);
        Assert.Contains("buildTransitive\\", csprojText, StringComparison.Ordinal);

        // Validate HostShell CMakeLists.txt links libohinputmethod.so and libnative_display_soloist.so
        string cmakeText = File.ReadAllText(cmakePath);
        Assert.Contains("libohinputmethod.so", cmakeText, StringComparison.Ordinal);
        Assert.Contains("libnative_display_soloist.so", cmakeText, StringComparison.Ordinal);

        // On Unix, execute ohos-clang-link.sh against a stub NDK to verify exact argument rewriting
        if (!OperatingSystem.IsWindows())
        {
            string fakeNdk = Path.Combine(Path.GetTempPath(), "awaui_ohos_ndk_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string llvmBin = Path.Combine(fakeNdk, "llvm", "bin");
                Directory.CreateDirectory(llvmBin);
                Directory.CreateDirectory(Path.Combine(fakeNdk, "sysroot"));

                string fakeClang = Path.Combine(llvmBin, "clang");
                File.WriteAllText(fakeClang, "#!/usr/bin/env bash\nprintf '%s\\n' \"$@\"\n");
                MakeExecutable(fakeClang);

                // arm64-v8a rewrite
                string[] arm64Args = RunLinkerScript(linkerPath, fakeNdk, "--target=aarch64-linux-musl", "-fuse-ld=bfd", "-shared", "app.o");
                Assert.Contains($"--sysroot={Path.Combine(fakeNdk, "sysroot")}", arm64Args);
                Assert.Contains("--target=aarch64-linux-ohos", arm64Args);
                Assert.DoesNotContain("--target=aarch64-linux-musl", arm64Args);
                Assert.Contains("-fuse-ld=lld", arm64Args);
                Assert.DoesNotContain("-fuse-ld=bfd", arm64Args);
                Assert.Contains("app.o", arm64Args);

                // x86_64 simulator rewrite
                string[] x64Args = RunLinkerScript(linkerPath, fakeNdk, "--target=x86_64-linux-musl", "-fuse-ld=bfd", "-shared", "app.o");
                Assert.Contains($"--sysroot={Path.Combine(fakeNdk, "sysroot")}", x64Args);
                Assert.Contains("--target=x86_64-linux-ohos", x64Args);
                Assert.DoesNotContain("--target=x86_64-linux-musl", x64Args);
                Assert.Contains("-fuse-ld=lld", x64Args);
                Assert.DoesNotContain("-fuse-ld=bfd", x64Args);
            }
            finally
            {
                if (Directory.Exists(fakeNdk))
                    Directory.Delete(fakeNdk, recursive: true);
            }
        }
    }

    static void MakeExecutable(string path)
    {
        using var proc = Process.Start(new ProcessStartInfo("chmod", $"+x \"{path}\"")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        })!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
    }

    static string[] RunLinkerScript(string scriptPath, string ndkHome, params string[] args)
    {
        var psi = new ProcessStartInfo(scriptPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["OHOS_NDK_HOME"] = ndkHome;
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"ohos-clang-link.sh failed ({proc.ExitCode}): {stderr}");
        return stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }
}
