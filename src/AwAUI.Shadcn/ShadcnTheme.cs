using System;
using System.Runtime.CompilerServices;
using System.Text;
using AwAUI.UI;
using StreamMark.AwAUI.Themes;

namespace AwAUI.Shadcn;

/// <summary>Snapshot of the active shadcn/ui theme settings applied to a <see cref="UIRoot"/>.</summary>
public readonly record struct ShadcnThemeState(
    bool IsDark = false,
    ShadcnBaseColor BaseColor = ShadcnBaseColor.Neutral,
    ShadcnAccentColor AccentColor = ShadcnAccentColor.Default,
    ShadcnRadius Radius = ShadcnRadius.Default,
    bool ReducedMotion = false)
{
    public static ShadcnThemeState Default => default;
}

/// <summary>Official shadcn/ui v4 neutral/tinted base color palettes.</summary>
public enum ShadcnBaseColor
{
    Neutral,
    Zinc,
    Slate,
    Stone,
    Gray,
}

/// <summary>Official shadcn/ui v4 primary accent themes.</summary>
public enum ShadcnAccentColor
{
    Default,
    Red,
    Rose,
    Orange,
    Green,
    Blue,
    Yellow,
    Violet,
}

/// <summary>Official shadcn/ui border-radius presets.</summary>
public enum ShadcnRadius
{
    None,
    Sm,
    Md,
    Default,
    Lg,
    Xl,
}

/// <summary>The bundled shadcn/ui v4 New York theme with base palettes, accent colors, and radius presets.</summary>
public static class ShadcnTheme
{
    static readonly ConditionalWeakTable<UIRoot, State<ShadcnThemeState>> s_rootStates = new();
    static int s_ambientResolverRegistered;

    /// <summary>The <see cref="AppTheme"/> name that shadcn/ui declares when it is registered.</summary>
    public const string ThemeName = "shadcn";

    /// <summary>
    /// Registers the bundled CSS. Call before mounting the app to establish its cascade layers early.
    /// It also declares shadcn/ui as the app theme, so the desktop builder does not add the default Fluent theme.
    /// </summary>
    public static void Register()
    {
        TailwindStyles.Register();
        AppTheme.Use(ThemeName);
        RegisterAmbientMarkdownThemeResolver();
    }

    static void RegisterAmbientMarkdownThemeResolver()
    {
        if (System.Threading.Interlocked.Exchange(ref s_ambientResolverRegistered, 1) != 0)
            return;
        var previous = StreamMarkThemeScope.AmbientThemeResolver;
        StreamMarkThemeScope.AmbientThemeResolver = (root, fontSize, leading, blockSpacing, sans, mono) =>
        {
            if (string.Equals(AppTheme.Current, ThemeName, StringComparison.Ordinal))
                return ShadcnMarkdownTheme.FromRoot(root, fontSize, leading, blockSpacing, sans, mono);
            return previous?.Invoke(root, fontSize, leading, blockSpacing, sans, mono);
        };
    }

    /// <summary>
    /// Reads the active <see cref="ShadcnThemeState"/> for <paramref name="root"/> and subscribes the calling
    /// component's <c>Build()</c> pass to subsequent <see cref="ShadcnTheme"/> mutations on that root.
    /// </summary>
    public static ShadcnThemeState GetState(UIRoot? root)
    {
        if (root is null) return ShadcnThemeState.Default;
        var state = s_rootStates.GetValue(root, static _ => new State<ShadcnThemeState>(ShadcnThemeState.Default));
        return state.Value;
    }

    /// <summary>Reads the active <see cref="ShadcnThemeState"/> for <paramref name="root"/> without creating a reactive subscription.</summary>
    public static ShadcnThemeState PeekState(UIRoot? root) =>
        root is not null && s_rootStates.TryGetValue(root, out var state) ? state.Peek() : ShadcnThemeState.Default;

    static void UpdateState(UIRoot root, Func<ShadcnThemeState, ShadcnThemeState> updater)
    {
        var state = s_rootStates.GetValue(root, static _ => new State<ShadcnThemeState>(ShadcnThemeState.Default));
        var current = state.Peek();
        var next = updater(current);
        if (next != current) state.Value = next;
    }

    /// <summary>Applies the dark palette to the window, including its portal layers.</summary>
    public static void SetDark(UIRoot root, bool dark)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        root.RootElement.SetAttributeOverride("data-aw-theme", dark ? "dark" : null);
        UpdateState(root, s => s with { IsDark = dark });
    }

    /// <summary>Applies one of the five official shadcn/ui base color palettes.</summary>
    public static void SetBaseColor(UIRoot root, ShadcnBaseColor baseColor)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        string? value = baseColor switch
        {
            ShadcnBaseColor.Zinc => "zinc",
            ShadcnBaseColor.Slate => "slate",
            ShadcnBaseColor.Stone => "stone",
            ShadcnBaseColor.Gray => "gray",
            _ => null,
        };
        root.RootElement.SetAttributeOverride("data-aw-base", value);
        UpdateState(root, s => s with { BaseColor = baseColor });
    }

    /// <summary>Applies one of the official shadcn/ui primary accent themes.</summary>
    public static void SetAccentColor(UIRoot root, ShadcnAccentColor accent)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        string? value = accent switch
        {
            ShadcnAccentColor.Red => "red",
            ShadcnAccentColor.Rose => "rose",
            ShadcnAccentColor.Orange => "orange",
            ShadcnAccentColor.Green => "green",
            ShadcnAccentColor.Blue => "blue",
            ShadcnAccentColor.Yellow => "yellow",
            ShadcnAccentColor.Violet => "violet",
            _ => null,
        };
        root.RootElement.SetAttributeOverride("data-aw-accent", value);
        UpdateState(root, s => s with { AccentColor = accent });
    }

    /// <summary>Applies an official shadcn/ui radius preset.</summary>
    public static void SetRadius(UIRoot root, ShadcnRadius radius)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        string? value = radius switch
        {
            ShadcnRadius.None => "none",
            ShadcnRadius.Sm => "sm",
            ShadcnRadius.Md => "md",
            ShadcnRadius.Lg => "lg",
            ShadcnRadius.Xl => "xl",
            _ => null,
        };
        root.RootElement.SetAttributeOverride("data-aw-radius", value);
        UpdateState(root, s => s with { Radius = radius });
    }

    /// <summary>Toggles an explicit reduced-motion override on the window root and its CSS media environment.</summary>
    public static void SetReducedMotion(UIRoot root, bool reducedMotion)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        root.RootElement.SetAttributeOverride("data-aw-reduced-motion", reducedMotion ? "true" : null);
        if (root.Pipeline is RenderPipeline pipeline)
            pipeline.SetPrefersReducedMotion(reducedMotion);
        UpdateState(root, s => s with { ReducedMotion = reducedMotion });
    }

    /// <summary>Applies dark mode, base palette, accent theme, radius, and reduced motion together.</summary>
    public static void Apply(
        UIRoot root,
        bool dark = false,
        ShadcnBaseColor baseColor = ShadcnBaseColor.Neutral,
        ShadcnAccentColor accent = ShadcnAccentColor.Default,
        ShadcnRadius radius = ShadcnRadius.Default,
        bool reducedMotion = false)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        root.RootElement.SetAttributeOverride("data-aw-theme", dark ? "dark" : null);
        root.RootElement.SetAttributeOverride("data-aw-base", baseColor switch
        {
            ShadcnBaseColor.Zinc => "zinc",
            ShadcnBaseColor.Slate => "slate",
            ShadcnBaseColor.Stone => "stone",
            ShadcnBaseColor.Gray => "gray",
            _ => null,
        });
        root.RootElement.SetAttributeOverride("data-aw-accent", accent switch
        {
            ShadcnAccentColor.Red => "red",
            ShadcnAccentColor.Rose => "rose",
            ShadcnAccentColor.Orange => "orange",
            ShadcnAccentColor.Green => "green",
            ShadcnAccentColor.Blue => "blue",
            ShadcnAccentColor.Yellow => "yellow",
            ShadcnAccentColor.Violet => "violet",
            _ => null,
        });
        root.RootElement.SetAttributeOverride("data-aw-radius", radius switch
        {
            ShadcnRadius.None => "none",
            ShadcnRadius.Sm => "sm",
            ShadcnRadius.Md => "md",
            ShadcnRadius.Lg => "lg",
            ShadcnRadius.Xl => "xl",
            _ => null,
        });
        root.RootElement.SetAttributeOverride("data-aw-reduced-motion", reducedMotion ? "true" : null);
        if (root.Pipeline is RenderPipeline pipeline)
            pipeline.SetPrefersReducedMotion(reducedMotion);
        var next = new ShadcnThemeState(dark, baseColor, accent, radius, reducedMotion);
        UpdateState(root, _ => next);
    }

    /// <summary>Returns the CSS rem value for a <see cref="ShadcnRadius"/> preset.</summary>
    public static string RadiusCssValue(ShadcnRadius radius) => radius switch
    {
        ShadcnRadius.None => "0rem",
        ShadcnRadius.Sm => "0.3rem",
        ShadcnRadius.Md => "0.5rem",
        ShadcnRadius.Lg => "0.75rem",
        ShadcnRadius.Xl => "1rem",
        _ => "0.625rem",
    };

    // Accent overlays from the shadcn/ui v4 registry (baseColorsOKLCH). Keys match AccentKeys, light then dark.
    static readonly string[] AccentKeys =
    [
        "primary", "primary-foreground", "ring", "chart-1", "chart-2", "chart-3", "chart-4", "chart-5",
        "sidebar-primary", "sidebar-primary-foreground", "sidebar-ring",
    ];

    static readonly System.Collections.Generic.Dictionary<ShadcnAccentColor, (string[] Light, string[] Dark)> AccentTokens = new()
    {
        [ShadcnAccentColor.Red] = (new[] { "oklch(0.577 0.245 27.325)", "oklch(0.971 0.013 17.38)", "oklch(0.704 0.191 22.216)", "oklch(0.808 0.114 19.571)", "oklch(0.637 0.237 25.331)", "oklch(0.577 0.245 27.325)", "oklch(0.505 0.213 27.518)", "oklch(0.444 0.177 26.899)", "oklch(0.577 0.245 27.325)", "oklch(0.971 0.013 17.38)", "oklch(0.704 0.191 22.216)" },
            new[] { "oklch(0.637 0.237 25.331)", "oklch(0.971 0.013 17.38)", "oklch(0.396 0.141 25.723)", "oklch(0.808 0.114 19.571)", "oklch(0.637 0.237 25.331)", "oklch(0.577 0.245 27.325)", "oklch(0.505 0.213 27.518)", "oklch(0.444 0.177 26.899)", "oklch(0.637 0.237 25.331)", "oklch(0.971 0.013 17.38)", "oklch(0.396 0.141 25.723)" }),
        [ShadcnAccentColor.Rose] = (new[] { "oklch(0.586 0.253 17.585)", "oklch(0.969 0.015 12.422)", "oklch(0.712 0.194 13.428)", "oklch(0.81 0.117 11.638)", "oklch(0.645 0.246 16.439)", "oklch(0.586 0.253 17.585)", "oklch(0.514 0.222 16.935)", "oklch(0.455 0.188 13.697)", "oklch(0.586 0.253 17.585)", "oklch(0.969 0.015 12.422)", "oklch(0.712 0.194 13.428)" },
            new[] { "oklch(0.645 0.246 16.439)", "oklch(0.969 0.015 12.422)", "oklch(0.41 0.159 10.272)", "oklch(0.81 0.117 11.638)", "oklch(0.645 0.246 16.439)", "oklch(0.586 0.253 17.585)", "oklch(0.514 0.222 16.935)", "oklch(0.455 0.188 13.697)", "oklch(0.645 0.246 16.439)", "oklch(0.969 0.015 12.422)", "oklch(0.41 0.159 10.272)" }),
        [ShadcnAccentColor.Orange] = (new[] { "oklch(0.646 0.222 41.116)", "oklch(0.98 0.016 73.684)", "oklch(0.75 0.183 55.934)", "oklch(0.837 0.128 66.29)", "oklch(0.705 0.213 47.604)", "oklch(0.646 0.222 41.116)", "oklch(0.553 0.195 38.402)", "oklch(0.47 0.157 37.304)", "oklch(0.646 0.222 41.116)", "oklch(0.98 0.016 73.684)", "oklch(0.75 0.183 55.934)" },
            new[] { "oklch(0.705 0.213 47.604)", "oklch(0.98 0.016 73.684)", "oklch(0.408 0.123 38.172)", "oklch(0.837 0.128 66.29)", "oklch(0.705 0.213 47.604)", "oklch(0.646 0.222 41.116)", "oklch(0.553 0.195 38.402)", "oklch(0.47 0.157 37.304)", "oklch(0.705 0.213 47.604)", "oklch(0.98 0.016 73.684)", "oklch(0.408 0.123 38.172)" }),
        [ShadcnAccentColor.Green] = (new[] { "oklch(0.648 0.2 131.684)", "oklch(0.986 0.031 120.757)", "oklch(0.841 0.238 128.85)", "oklch(0.871 0.15 154.449)", "oklch(0.723 0.219 149.579)", "oklch(0.627 0.194 149.214)", "oklch(0.527 0.154 150.069)", "oklch(0.448 0.119 151.328)", "oklch(0.648 0.2 131.684)", "oklch(0.986 0.031 120.757)", "oklch(0.841 0.238 128.85)" },
            new[] { "oklch(0.648 0.2 131.684)", "oklch(0.986 0.031 120.757)", "oklch(0.405 0.101 131.063)", "oklch(0.871 0.15 154.449)", "oklch(0.723 0.219 149.579)", "oklch(0.627 0.194 149.214)", "oklch(0.527 0.154 150.069)", "oklch(0.448 0.119 151.328)", "oklch(0.768 0.233 130.85)", "oklch(0.986 0.031 120.757)", "oklch(0.405 0.101 131.063)" }),
        [ShadcnAccentColor.Blue] = (new[] { "oklch(0.488 0.243 264.376)", "oklch(0.97 0.014 254.604)", "oklch(0.708 0 0)", "oklch(0.809 0.105 251.813)", "oklch(0.623 0.214 259.815)", "oklch(0.546 0.245 262.881)", "oklch(0.488 0.243 264.376)", "oklch(0.424 0.199 265.638)", "oklch(0.546 0.245 262.881)", "oklch(0.97 0.014 254.604)", "oklch(0.708 0 0)" },
            new[] { "oklch(0.488 0.243 264.376)", "oklch(0.97 0.014 254.604)", "oklch(0.556 0 0)", "oklch(0.809 0.105 251.813)", "oklch(0.623 0.214 259.815)", "oklch(0.546 0.245 262.881)", "oklch(0.488 0.243 264.376)", "oklch(0.424 0.199 265.638)", "oklch(0.623 0.214 259.815)", "oklch(0.97 0.014 254.604)", "oklch(0.439 0 0)" }),
        [ShadcnAccentColor.Yellow] = (new[] { "oklch(0.852 0.199 91.936)", "oklch(0.421 0.095 57.708)", "oklch(0.852 0.199 91.936)", "oklch(0.905 0.182 98.111)", "oklch(0.795 0.184 86.047)", "oklch(0.681 0.162 75.834)", "oklch(0.554 0.135 66.442)", "oklch(0.476 0.114 61.907)", "oklch(0.681 0.162 75.834)", "oklch(0.987 0.026 102.212)", "oklch(0.852 0.199 91.936)" },
            new[] { "oklch(0.795 0.184 86.047)", "oklch(0.421 0.095 57.708)", "oklch(0.421 0.095 57.708)", "oklch(0.905 0.182 98.111)", "oklch(0.795 0.184 86.047)", "oklch(0.681 0.162 75.834)", "oklch(0.554 0.135 66.442)", "oklch(0.476 0.114 61.907)", "oklch(0.795 0.184 86.047)", "oklch(0.987 0.026 102.212)", "oklch(0.421 0.095 57.708)" }),
        [ShadcnAccentColor.Violet] = (new[] { "oklch(0.541 0.281 293.009)", "oklch(0.969 0.016 293.756)", "oklch(0.702 0.183 293.541)", "oklch(0.811 0.111 293.571)", "oklch(0.606 0.25 292.717)", "oklch(0.541 0.281 293.009)", "oklch(0.491 0.27 292.581)", "oklch(0.432 0.232 292.759)", "oklch(0.541 0.281 293.009)", "oklch(0.969 0.016 293.756)", "oklch(0.702 0.183 293.541)" },
            new[] { "oklch(0.606 0.25 292.717)", "oklch(0.969 0.016 293.756)", "oklch(0.38 0.189 293.745)", "oklch(0.811 0.111 293.571)", "oklch(0.606 0.25 292.717)", "oklch(0.541 0.281 293.009)", "oklch(0.491 0.27 292.581)", "oklch(0.432 0.232 292.759)", "oklch(0.606 0.25 292.717)", "oklch(0.969 0.016 293.756)", "oklch(0.38 0.189 293.745)" }),
    };

    /// <summary>Generates copy-pasteable shadcn/ui v4 CSS variables for the chosen theme preset.</summary>
    public static string GenerateCss(
        ShadcnBaseColor baseColor = ShadcnBaseColor.Neutral,
        ShadcnAccentColor accent = ShadcnAccentColor.Default,
        ShadcnRadius radius = ShadcnRadius.Default)
    {
        var (lFg, lPri, lPriFg, lSec, lMutFg, lBdr, lRing, lSidebar) = baseColor switch
        {
            ShadcnBaseColor.Zinc => ("oklch(0.141 0.005 285.823)", "oklch(0.21 0.006 285.885)", "oklch(0.985 0 0)", "oklch(0.967 0.001 286.375)", "oklch(0.552 0.016 285.938)", "oklch(0.92 0.004 286.32)", "oklch(0.705 0.015 286.067)", "oklch(0.985 0 0)"),
            ShadcnBaseColor.Slate => ("oklch(0.129 0.042 264.695)", "oklch(0.208 0.042 265.755)", "oklch(0.984 0.003 247.858)", "oklch(0.968 0.007 247.896)", "oklch(0.554 0.046 257.417)", "oklch(0.929 0.013 255.508)", "oklch(0.704 0.04 256.788)", "oklch(0.984 0.003 247.858)"),
            ShadcnBaseColor.Stone => ("oklch(0.147 0.004 49.25)", "oklch(0.216 0.006 56.043)", "oklch(0.985 0.001 106.423)", "oklch(0.97 0.001 106.424)", "oklch(0.553 0.013 58.071)", "oklch(0.923 0.003 48.717)", "oklch(0.709 0.01 56.259)", "oklch(0.985 0.001 106.423)"),
            ShadcnBaseColor.Gray => ("oklch(0.13 0.028 261.692)", "oklch(0.21 0.034 264.665)", "oklch(0.985 0.002 247.839)", "oklch(0.967 0.003 264.542)", "oklch(0.551 0.027 264.364)", "oklch(0.928 0.006 264.531)", "oklch(0.707 0.022 261.325)", "oklch(0.985 0.002 247.839)"),
            _ => ("oklch(0.145 0 0)", "oklch(0.205 0 0)", "oklch(0.985 0 0)", "oklch(0.97 0 0)", "oklch(0.556 0 0)", "oklch(0.922 0 0)", "oklch(0.708 0 0)", "oklch(0.985 0 0)"),
        };
        var (dBg, dFg, dCard, dPri, dPriFg, dSec, dMutFg, dRing) = baseColor switch
        {
            ShadcnBaseColor.Zinc => ("oklch(0.141 0.005 285.823)", "oklch(0.985 0 0)", "oklch(0.21 0.006 285.885)", "oklch(0.92 0.004 286.32)", "oklch(0.21 0.006 285.885)", "oklch(0.274 0.006 286.033)", "oklch(0.705 0.015 286.067)", "oklch(0.552 0.016 285.938)"),
            ShadcnBaseColor.Slate => ("oklch(0.129 0.042 264.695)", "oklch(0.984 0.003 247.858)", "oklch(0.208 0.042 265.755)", "oklch(0.929 0.013 255.508)", "oklch(0.208 0.042 265.755)", "oklch(0.279 0.041 260.031)", "oklch(0.704 0.04 256.788)", "oklch(0.551 0.027 264.364)"),
            ShadcnBaseColor.Stone => ("oklch(0.147 0.004 49.25)", "oklch(0.985 0.001 106.423)", "oklch(0.216 0.006 56.043)", "oklch(0.923 0.003 48.717)", "oklch(0.216 0.006 56.043)", "oklch(0.268 0.007 34.298)", "oklch(0.709 0.01 56.259)", "oklch(0.553 0.013 58.071)"),
            ShadcnBaseColor.Gray => ("oklch(0.13 0.028 261.692)", "oklch(0.985 0.002 247.839)", "oklch(0.21 0.034 264.665)", "oklch(0.928 0.006 264.531)", "oklch(0.21 0.034 264.665)", "oklch(0.278 0.033 256.848)", "oklch(0.707 0.022 261.325)", "oklch(0.551 0.027 264.364)"),
            _ => ("oklch(0.145 0 0)", "oklch(0.985 0 0)", "oklch(0.205 0 0)", "oklch(0.922 0 0)", "oklch(0.205 0 0)", "oklch(0.269 0 0)", "oklch(0.708 0 0)", "oklch(0.556 0 0)"),
        };

        // Base tokens first; the accent theme then overrides primary, ring, charts and the sidebar primary/ring.
        var light = new System.Collections.Generic.List<(string Key, string Value)>
        {
            ("radius", RadiusCssValue(radius)),
            ("background", "oklch(1 0 0)"), ("foreground", lFg),
            ("card", "oklch(1 0 0)"), ("card-foreground", lFg),
            ("popover", "oklch(1 0 0)"), ("popover-foreground", lFg),
            ("primary", lPri), ("primary-foreground", lPriFg),
            ("secondary", lSec), ("secondary-foreground", lPri),
            ("muted", lSec), ("muted-foreground", lMutFg),
            ("accent", lSec), ("accent-foreground", lPri),
            ("destructive", "oklch(0.577 0.245 27.325)"), ("destructive-foreground", "oklch(0.985 0 0)"),
            ("border", lBdr), ("input", lBdr), ("ring", lRing),
            ("chart-1", "oklch(0.646 0.222 41.116)"), ("chart-2", "oklch(0.6 0.118 184.704)"),
            ("chart-3", "oklch(0.398 0.07 227.392)"), ("chart-4", "oklch(0.828 0.189 84.429)"),
            ("chart-5", "oklch(0.769 0.188 70.08)"),
            ("sidebar", lSidebar), ("sidebar-foreground", lFg),
            ("sidebar-primary", lPri), ("sidebar-primary-foreground", lPriFg),
            ("sidebar-accent", lSec), ("sidebar-accent-foreground", lPri),
            ("sidebar-border", lBdr), ("sidebar-ring", lRing),
        };
        var dark = new System.Collections.Generic.List<(string Key, string Value)>
        {
            ("background", dBg), ("foreground", dFg),
            ("card", dCard), ("card-foreground", dFg),
            ("popover", dCard), ("popover-foreground", dFg),
            ("primary", dPri), ("primary-foreground", dPriFg),
            ("secondary", dSec), ("secondary-foreground", dFg),
            ("muted", dSec), ("muted-foreground", dMutFg),
            ("accent", dSec), ("accent-foreground", dFg),
            ("destructive", "oklch(0.704 0.191 22.216)"), ("destructive-foreground", "oklch(0.985 0 0)"),
            ("border", "oklch(1 0 0 / 10%)"), ("input", "oklch(1 0 0 / 15%)"), ("ring", dRing),
            ("chart-1", "oklch(0.488 0.243 264.376)"), ("chart-2", "oklch(0.696 0.17 162.48)"),
            ("chart-3", "oklch(0.769 0.188 70.08)"), ("chart-4", "oklch(0.627 0.265 303.9)"),
            ("chart-5", "oklch(0.645 0.246 16.439)"),
            ("sidebar", dCard), ("sidebar-foreground", dFg),
            ("sidebar-primary", "oklch(0.488 0.243 264.376)"), ("sidebar-primary-foreground", dFg),
            ("sidebar-accent", dSec), ("sidebar-accent-foreground", dFg),
            ("sidebar-border", "oklch(1 0 0 / 10%)"), ("sidebar-ring", dRing),
        };

        if (AccentTokens.TryGetValue(accent, out var overlay))
        {
            ApplyOverlay(light, overlay.Light);
            ApplyOverlay(dark, overlay.Dark);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"/* shadcn/ui v4 theme: {baseColor} / {accent} / radius {RadiusCssValue(radius)} */");
        AppendBlock(sb, ":root", light);
        sb.AppendLine();
        AppendBlock(sb, ".dark", dark);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>Returns the effective CSS custom property values for one theme preset and mode (without the leading <c>--</c>).</summary>
    public static System.Collections.Generic.IReadOnlyDictionary<string, string> GetTokens(
        ShadcnBaseColor baseColor = ShadcnBaseColor.Neutral,
        ShadcnAccentColor accent = ShadcnAccentColor.Default,
        bool dark = false)
    {
        var result = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        string css = GenerateCss(baseColor, accent);
        int start = css.IndexOf(dark ? ".dark {" : ":root {", StringComparison.Ordinal);
        int end = css.IndexOf('}', start);
        foreach (var raw in css.Substring(start, end - start).Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("--", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            result[line.Substring(2, colon - 2)] = line.Substring(colon + 1).Trim().TrimEnd(';');
        }
        return result;
    }

    static void ApplyOverlay(System.Collections.Generic.List<(string Key, string Value)> tokens, string[] values)
    {
        for (int k = 0; k < AccentKeys.Length; k++)
        {
            int index = tokens.FindIndex(t => t.Key == AccentKeys[k]);
            tokens[index] = (AccentKeys[k], values[k]);
        }
    }

    static void AppendBlock(StringBuilder sb, string selector, System.Collections.Generic.List<(string Key, string Value)> tokens)
    {
        sb.AppendLine(selector + " {");
        foreach (var (key, value) in tokens)
            sb.AppendLine($"  --{key}: {value};");
        sb.AppendLine("}");
    }
}
