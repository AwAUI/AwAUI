using System;
using System.IO;
using AwAUI.MacOS.Interop;

namespace AwAUI.Platform.UnitTests;

/// <summary>macOS 后端内部错误的输出：默认跟随 <see cref="Console.Error"/>，体积预设下直接写文件描述符。</summary>
public class MacStandardErrorTests
{
    [Fact]
    public void Errors_follow_Console_SetError_by_default()
    {
        var original = Console.Error;
        var redirected = new StringWriter();
        Console.SetError(redirected);
        try { StandardError.WriteLine("mac-standard-error-probe"); }
        finally { Console.SetError(original); }

        Assert.Contains("mac-standard-error-probe", redirected.ToString());
    }

    [Fact]
    public void Descriptor_writes_append_instead_of_overwriting()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string path = Path.GetTempFileName();
        try
        {
            using (var file = File.OpenHandle(path, FileMode.Create, FileAccess.Write))
            {
                int descriptor = (int)file.DangerousGetHandle();
                StandardError.Write(descriptor, "第一条\n");
                StandardError.Write(descriptor, "second\n");
            }
            Assert.Equal("第一条\nsecond\n", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
