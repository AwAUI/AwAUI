using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>
/// XDND（version 5）用到的原子。<see cref="X11XdndAtoms.Create"/> 在平台线程上填入真实值；
/// 单元测试可以只设置用到的那几个。纯数据，不依赖 Xlib。
/// </summary>
internal sealed class XdndAtoms
{
    public ulong Selection { get; set; }
    public ulong Aware { get; set; }
    public ulong TypeList { get; set; }
    public ulong ActionList { get; set; }
    public ulong Enter { get; set; }
    public ulong Position { get; set; }
    public ulong Leave { get; set; }
    public ulong Drop { get; set; }
    public ulong Status { get; set; }
    public ulong Finished { get; set; }
    public ulong ActionCopy { get; set; }
    public ulong ActionMove { get; set; }
    public ulong ActionLink { get; set; }
    public ulong ActionAsk { get; set; }
    public ulong UriList { get; set; }
    public ulong Utf8String { get; set; }
    public ulong TextPlain { get; set; }
    public ulong TextPlainUtf8 { get; set; }
    public ulong Text { get; set; }
    public ulong String { get; set; }
    public ulong Html { get; set; }
    public ulong Incr { get; set; }

    /// <summary>目标接收转换结果所用的属性名（仅本进程使用）。</summary>
    public ulong Property { get; set; }
}

/// <summary>拖放负载的种类，决定如何解码选中的数据。</summary>
internal enum XdndPayloadKind
{
    None,
    FileList,
    Html,
    Text,
}

/// <summary>
/// XDND 线格式的纯逻辑（design/04「拖放」）：Enter / Position / Status / Finished 的字段解码、
/// action 原子与 <see cref="DragDropEffects"/> 的映射、类型列表到负载种类的选择。
/// 不依赖 Xlib，便于在任意系统上单元测试。
/// </summary>
internal static class XdndProtocol
{
    /// <summary>我们声明的 XDND 版本。</summary>
    public const int Version = 5;

    /// <summary>XdndEnter 内联类型数量上限。</summary>
    public const int MaxInlineTypes = 3;

    /// <summary>XdndActionAsk：让目标决定具体动作。</summary>
    public const DragDropEffects AskEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;

    /// <summary>
    /// 解码 XdndEnter 的 <c>data.l[1]</c>（高 24 位版本、低字节 bit 0 表示源支持 XdndTypeList）
    /// 与内联类型 <c>l[2..4]</c>（零表示空缺）。
    /// </summary>
    public static void ParseEnter(long l1, long l2, long l3, long l4, out int version, out bool supportsTypeList,
        out ulong[] inlineTypes)
    {
        version = (int)((l1 >> 24) & 0xFF);
        supportsTypeList = (l1 & 1) != 0;
        var types = new List<ulong>(MaxInlineTypes);
        if (l2 != 0) types.Add((ulong)l2);
        if (l3 != 0) types.Add((ulong)l3);
        if (l4 != 0) types.Add((ulong)l4);
        inlineTypes = types.ToArray();
    }

    /// <summary>XdndPosition 的根窗口坐标：高 16 位 x、低 16 位 y（按有符号 16 位解释，屏幕可以在原点左侧 / 上方）。</summary>
    public static void DecodePosition(long encoded, out int x, out int y)
    {
        x = (short)((encoded >> 16) & 0xFFFF);
        y = (short)(encoded & 0xFFFF);
    }

    /// <summary>把根窗口坐标编码为 XdndPosition 的 <c>data.l[2]</c>。</summary>
    public static long EncodePosition(int x, int y) =>
        ((long)(x & 0xFFFF) << 16) | (long)(y & 0xFFFF);

    /// <summary>action 原子 → 效果。<c>XdndActionAsk</c> 表示由目标选择；未知原子为 None。</summary>
    public static DragDropEffects ToEffect(ulong action, XdndAtoms atoms)
    {
        if (action == 0) return DragDropEffects.None;
        if (action == atoms.ActionCopy) return DragDropEffects.Copy;
        if (action == atoms.ActionMove) return DragDropEffects.Move;
        if (action == atoms.ActionLink) return DragDropEffects.Link;
        if (action == atoms.ActionAsk) return AskEffects;
        return DragDropEffects.None;
    }

    /// <summary>效果 → action 原子。组合效果按 Copy、Move、Link 的顺序取第一个（状态消息只能带一个动作）。</summary>
    public static ulong ToAction(DragDropEffects effect, XdndAtoms atoms)
    {
        if ((effect & DragDropEffects.Copy) != 0) return atoms.ActionCopy;
        if ((effect & DragDropEffects.Move) != 0) return atoms.ActionMove;
        if ((effect & DragDropEffects.Link) != 0) return atoms.ActionLink;
        return 0;
    }

    /// <summary>
    /// 按当前修饰键解析拖动源在 <c>XdndPosition</c> 中请求的动作：
    /// Ctrl+Shift / Alt 请求 Link，Ctrl 请求 Copy，Shift 请求 Move（仅在 <paramref name="allowedEffects"/> 允许时生效）；
    /// 否则退回默认动作 <see cref="ToAction"/>。
    /// </summary>
    public static ulong ResolveRequestedAction(DragDropEffects allowedEffects, KeyModifiers modifiers, XdndAtoms atoms)
    {
        if (allowedEffects == DragDropEffects.None) return 0;
        bool ctrl = (modifiers & KeyModifiers.Control) != 0;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        if (((ctrl && shift) || alt) && (allowedEffects & DragDropEffects.Link) != 0 && atoms.ActionLink != 0)
            return atoms.ActionLink;
        if (ctrl && (allowedEffects & DragDropEffects.Copy) != 0 && atoms.ActionCopy != 0)
            return atoms.ActionCopy;
        if (shift && (allowedEffects & DragDropEffects.Move) != 0 && atoms.ActionMove != 0)
            return atoms.ActionMove;
        return ToAction(allowedEffects, atoms);
    }

    /// <summary>把源的 XdndActionList 合并为允许的效果集合；包含 Ask 时表示三种皆可。</summary>
    public static DragDropEffects AllowedEffects(IReadOnlyList<ulong>? actionList, XdndAtoms atoms)
    {
        if (actionList is null || actionList.Count == 0) return DragDropEffects.None;
        var result = DragDropEffects.None;
        for (int i = 0; i < actionList.Count; i++)
            result |= ToEffect(actionList[i], atoms);
        return result;
    }

    /// <summary>解析 XdndStatus：接受标志在 <c>l[1]</c> bit 0，接受的动作在 <c>l[4]</c>（版本 5）。</summary>
    public static bool TryParseStatus(long flags, long action, out bool accepted, out ulong acceptedAction)
    {
        accepted = (flags & 1) != 0;
        acceptedAction = action != 0 ? (ulong)action : 0;
        return true;
    }

    /// <summary>解析 XdndFinished：成功标志在 <c>l[1]</c> bit 0，执行的动作在 <c>l[2]</c>（版本 5）。</summary>
    public static bool TryParseFinished(long flags, long action, out bool success, out ulong performedAction)
    {
        success = (flags & 1) != 0;
        performedAction = action != 0 ? (ulong)action : 0;
        return true;
    }

    /// <summary>
    /// 从源声明的类型列表中选择要转换的负载。优先文件列表，其次 HTML，最后纯文本
    /// （文本再按 UTF8_STRING、text/plain;charset=utf-8、text/plain、TEXT、STRING 的顺序）。
    /// </summary>
    public static XdndPayloadKind ChoosePayload(IReadOnlyList<ulong>? types, XdndAtoms atoms, out ulong targetAtom)
    {
        targetAtom = 0;
        if (types is null || types.Count == 0) return XdndPayloadKind.None;

        if (atoms.UriList != 0 && Contains(types, atoms.UriList))
        {
            targetAtom = atoms.UriList;
            return XdndPayloadKind.FileList;
        }
        if (atoms.Html != 0 && Contains(types, atoms.Html))
        {
            targetAtom = atoms.Html;
            return XdndPayloadKind.Html;
        }
        if (atoms.Utf8String != 0 && Contains(types, atoms.Utf8String))
        {
            targetAtom = atoms.Utf8String;
            return XdndPayloadKind.Text;
        }
        if (atoms.TextPlainUtf8 != 0 && Contains(types, atoms.TextPlainUtf8))
        {
            targetAtom = atoms.TextPlainUtf8;
            return XdndPayloadKind.Text;
        }
        if (atoms.TextPlain != 0 && Contains(types, atoms.TextPlain))
        {
            targetAtom = atoms.TextPlain;
            return XdndPayloadKind.Text;
        }
        if (atoms.Text != 0 && Contains(types, atoms.Text))
        {
            targetAtom = atoms.Text;
            return XdndPayloadKind.Text;
        }
        if (atoms.String != 0 && Contains(types, atoms.String))
        {
            targetAtom = atoms.String;
            return XdndPayloadKind.Text;
        }
        return XdndPayloadKind.None;
    }

    /// <summary><c>text/plain</c>：X11 的 STRING / TEXT / text/plain 目标都按纯文本登记。</summary>
    public const string TextFormat = "text/plain";

    /// <summary><c>text/plain;charset=utf-8</c>：UTF8_STRING 与 text/plain;charset=utf-8。</summary>
    public const string Utf8TextFormat = "text/plain;charset=utf-8";

    public const string HtmlFormat = "text/html";
    public const string UriListFormat = "text/uri-list";

    /// <summary>协议原子对应的 MIME 格式名；未知原子（以及没有对应原子的可选目标）返回 null。</summary>
    public static string? FormatName(ulong atom, XdndAtoms atoms)
    {
        if (atom == 0) return null;
        if (atom == atoms.UriList) return UriListFormat;
        if (atom == atoms.Html) return HtmlFormat;
        if (atom == atoms.Utf8String || atom == atoms.TextPlainUtf8) return Utf8TextFormat;
        if (atom == atoms.TextPlain || atom == atoms.Text || atom == atoms.String) return TextFormat;
        return null;
    }

    /// <summary>
    /// 进入 / 悬停阶段的数据：只按 <c>XdndTypeList</c> 登记格式，每个格式对应空字节，
    /// 与 <c>BrowserDragCodec.DecodeFormatOnly</c> 的约定一致。因此 <see cref="DataTransfer.IsEmpty"/> 为 false，
    /// 但 Text / Html / Uris / Files 仍为空；内容只在放下时转换。
    /// </summary>
    public static DataTransfer CreateFormatOnlyTransfer(IReadOnlyList<ulong>? types, XdndAtoms atoms)
    {
        var data = new DataTransfer();
        if (types is null) return data;
        for (int i = 0; i < types.Count; i++)
        {
            string? format = FormatName(types[i], atoms);
            if (format is not null) data.Custom[format] = Array.Empty<byte>();
        }
        return data;
    }

    static bool Contains(IReadOnlyList<ulong> types, ulong atom)
    {
        for (int i = 0; i < types.Count; i++)
            if (types[i] == atom) return true;
        return false;
    }
}
