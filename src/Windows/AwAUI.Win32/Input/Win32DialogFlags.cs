using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>MessageBoxW 标志与返回值映射（纯逻辑）。</summary>
internal static class Win32DialogFlags
{
    const uint MB_OK = 0x0, MB_OKCANCEL = 0x1, MB_YESNOCANCEL = 0x3, MB_YESNO = 0x4;
    const uint MB_ICONERROR = 0x10, MB_ICONQUESTION = 0x20, MB_ICONWARNING = 0x30, MB_ICONINFORMATION = 0x40;
    const uint MB_DEFBUTTON2 = 0x100, MB_TASKMODAL = 0x2000, MB_SETFOREGROUND = 0x10000;
    const int IDOK = 1, IDCANCEL = 2, IDYES = 6, IDNO = 7;

    public static uint Compute(MessageBoxOptions options, bool hasOwner)
    {
        uint flags = options.Buttons switch
        {
            MessageBoxButtons.OkCancel => MB_OKCANCEL,
            MessageBoxButtons.YesNo => MB_YESNO,
            MessageBoxButtons.YesNoCancel => MB_YESNOCANCEL,
            _ => MB_OK,
        };
        flags |= options.Kind switch
        {
            MessageBoxKind.Error => MB_ICONERROR,
            MessageBoxKind.Warning => MB_ICONWARNING,
            MessageBoxKind.Question => MB_ICONQUESTION,
            _ => MB_ICONINFORMATION,
        };
        if (options.IsDestructive && options.Buttons != MessageBoxButtons.Ok) flags |= MB_DEFBUTTON2;
        flags |= hasOwner ? MB_SETFOREGROUND : MB_TASKMODAL | MB_SETFOREGROUND;
        return flags;
    }

    public static MessageBoxResult MapResult(int result, MessageBoxButtons buttons) => result switch
    {
        IDOK => MessageBoxResult.Ok,
        IDYES => MessageBoxResult.Yes,
        IDNO => MessageBoxResult.No,
        IDCANCEL => buttons == MessageBoxButtons.Ok ? MessageBoxResult.None : MessageBoxResult.Cancel,
        _ => MessageBoxResult.None,
    };
}
