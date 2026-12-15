using AwAUI.Svg;

namespace AwAUI.DevTools;

/// <summary>DevTools 面板内联 SVG 图标集（支持浅色与深色两套配色，不依赖外部图标字体）。</summary>
internal static class DevToolsIcons
{
    public static readonly SvgDocument PickLight = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="14" height="14" fill="none"><path d="M2.5 5.2V3.5C2.5 2.95 2.95 2.5 3.5 2.5H12.5C13.05 2.5 13.5 2.95 13.5 3.5V7.2M2.5 8.2V12.5C2.5 13.05 2.95 13.5 3.5 13.5H7.2" stroke="#475569" stroke-width="1.4" stroke-linecap="round"/><path d="M8.5 8.5L14 10.6L11.7 11.7L10.6 14L8.5 8.5Z" fill="#475569" stroke="#475569" stroke-width="0.9" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument PickDark = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="14" height="14" fill="none"><path d="M2.5 5.2V3.5C2.5 2.95 2.95 2.5 3.5 2.5H12.5C13.05 2.5 13.5 2.95 13.5 3.5V7.2M2.5 8.2V12.5C2.5 13.05 2.95 13.5 3.5 13.5H7.2" stroke="#cbd5e1" stroke-width="1.4" stroke-linecap="round"/><path d="M8.5 8.5L14 10.6L11.7 11.7L10.6 14L8.5 8.5Z" fill="#cbd5e1" stroke="#cbd5e1" stroke-width="0.9" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument PickActiveLight = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="14" height="14" fill="none"><path d="M2.5 5.2V3.5C2.5 2.95 2.95 2.5 3.5 2.5H12.5C13.05 2.5 13.5 2.95 13.5 3.5V7.2M2.5 8.2V12.5C2.5 13.05 2.95 13.5 3.5 13.5H7.2" stroke="#2563eb" stroke-width="1.5" stroke-linecap="round"/><path d="M8.5 8.5L14 10.6L11.7 11.7L10.6 14L8.5 8.5Z" fill="#2563eb" stroke="#2563eb" stroke-width="0.9" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument PickActiveDark = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="14" height="14" fill="none"><path d="M2.5 5.2V3.5C2.5 2.95 2.95 2.5 3.5 2.5H12.5C13.05 2.5 13.5 2.95 13.5 3.5V7.2M2.5 8.2V12.5C2.5 13.05 2.95 13.5 3.5 13.5H7.2" stroke="#60a5fa" stroke-width="1.5" stroke-linecap="round"/><path d="M8.5 8.5L14 10.6L11.7 11.7L10.6 14L8.5 8.5Z" fill="#60a5fa" stroke="#60a5fa" stroke-width="0.9" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument CheckWhite = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 12 12" width="10" height="10" fill="none"><path d="M2.4 6.2L4.9 8.7L9.6 3.5" stroke="#ffffff" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument Moon = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="13" height="13" fill="none"><path d="M13.2 9.9A5.4 5.4 0 0 1 6.1 2.8A5.6 5.6 0 1 0 13.2 9.9Z" stroke="#475569" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round"/></svg>""");

    public static readonly SvgDocument Sun = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="13" height="13" fill="none"><circle cx="8" cy="8" r="3" stroke="#fbbf24" stroke-width="1.4"/><path d="M8 1.8V3.2M8 12.8V14.2M1.8 8H3.2M12.8 8H14.2M3.6 3.6L4.6 4.6M11.4 11.4L12.4 12.4M12.4 3.6L11.4 4.6M4.6 11.4L3.6 12.4" stroke="#fbbf24" stroke-width="1.3" stroke-linecap="round"/></svg>""");

    public static readonly SvgDocument ClearLight = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="13" height="13" fill="none"><circle cx="8" cy="8" r="5.5" stroke="#64748b" stroke-width="1.35"/><path d="M4.2 11.8L11.8 4.2" stroke="#64748b" stroke-width="1.35" stroke-linecap="round"/></svg>""");

    public static readonly SvgDocument ClearDark = Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="13" height="13" fill="none"><circle cx="8" cy="8" r="5.5" stroke="#94a3b8" stroke-width="1.35"/><path d="M4.2 11.8L11.8 4.2" stroke="#94a3b8" stroke-width="1.35" stroke-linecap="round"/></svg>""");

    public static SvgDocument Pick(bool active, bool dark) =>
        active ? (dark ? PickActiveDark : PickActiveLight) : (dark ? PickDark : PickLight);

    public static SvgDocument Clear(bool dark) => dark ? ClearDark : ClearLight;

    static SvgDocument Parse(string svg) => SvgDocument.Parse(svg);
}
