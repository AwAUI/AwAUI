using System;
using System.Text;
using AwAUI.UI;

namespace AwAUI.Shadcn;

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
    /// <summary>Registers the bundled CSS. Call before mounting the app to establish its cascade layers early.</summary>
    public static void Register() => TailwindStyles.Register();

    /// <summary>Applies the dark palette to the window, including its portal layers.</summary>
    public static void SetDark(UIRoot root, bool dark)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        root.RootElement.SetAttributeOverride("data-aw-theme", dark ? "dark" : null);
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
    }

    /// <summary>Toggles an explicit reduced-motion override on the window root and its CSS media environment.</summary>
    public static void SetReducedMotion(UIRoot root, bool reducedMotion)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        root.RootElement.SetAttributeOverride("data-aw-reduced-motion", reducedMotion ? "true" : null);
        if (root.Pipeline is RenderPipeline pipeline)
            pipeline.SetPrefersReducedMotion(reducedMotion);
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
        SetDark(root, dark);
        SetBaseColor(root, baseColor);
        SetAccentColor(root, accent);
        SetRadius(root, radius);
        SetReducedMotion(root, reducedMotion);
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

    /// <summary>Generates copy-pasteable shadcn/ui v4 CSS variables for the chosen theme preset.</summary>
    public static string GenerateCss(
        ShadcnBaseColor baseColor = ShadcnBaseColor.Neutral,
        ShadcnAccentColor accent = ShadcnAccentColor.Default,
        ShadcnRadius radius = ShadcnRadius.Default)
    {
        var (lFg, lPri, lPriFg, lSec, lMutFg, lBdr, lRing) = baseColor switch
        {
            ShadcnBaseColor.Zinc => ("oklch(0.141 0.005 285.823)", "oklch(0.21 0.006 285.885)", "oklch(0.985 0 0)", "oklch(0.967 0.001 286.375)", "oklch(0.552 0.016 285.938)", "oklch(0.92 0.004 286.32)", "oklch(0.705 0.015 286.067)"),
            ShadcnBaseColor.Slate => ("oklch(0.129 0.042 264.695)", "oklch(0.208 0.042 265.755)", "oklch(0.984 0.003 247.858)", "oklch(0.968 0.007 247.896)", "oklch(0.554 0.046 257.417)", "oklch(0.929 0.013 255.508)", "oklch(0.704 0.04 256.788)"),
            ShadcnBaseColor.Stone => ("oklch(0.147 0.004 49.25)", "oklch(0.216 0.006 56.043)", "oklch(0.985 0.001 106.423)", "oklch(0.97 0.001 106.424)", "oklch(0.553 0.013 58.071)", "oklch(0.923 0.003 48.717)", "oklch(0.709 0.01 56.259)"),
            ShadcnBaseColor.Gray => ("oklch(0.13 0.028 261.692)", "oklch(0.21 0.034 264.665)", "oklch(0.985 0.002 247.839)", "oklch(0.967 0.003 264.542)", "oklch(0.551 0.027 264.364)", "oklch(0.928 0.006 264.531)", "oklch(0.707 0.022 261.325)"),
            _ => ("oklch(0.145 0 0)", "oklch(0.205 0 0)", "oklch(0.985 0 0)", "oklch(0.97 0 0)", "oklch(0.556 0 0)", "oklch(0.922 0 0)", "oklch(0.708 0 0)"),
        };
        var (dBg, dFg, dCard, dPri, dPriFg, dSec, dMutFg, dRing) = baseColor switch
        {
            ShadcnBaseColor.Zinc => ("oklch(0.141 0.005 285.823)", "oklch(0.985 0 0)", "oklch(0.21 0.006 285.885)", "oklch(0.92 0.004 286.32)", "oklch(0.21 0.006 285.885)", "oklch(0.274 0.006 286.033)", "oklch(0.705 0.015 286.067)", "oklch(0.552 0.016 285.938)"),
            ShadcnBaseColor.Slate => ("oklch(0.129 0.042 264.695)", "oklch(0.984 0.003 247.858)", "oklch(0.208 0.042 265.755)", "oklch(0.929 0.013 255.508)", "oklch(0.208 0.042 265.755)", "oklch(0.279 0.041 260.031)", "oklch(0.704 0.04 256.788)", "oklch(0.551 0.027 264.364)"),
            ShadcnBaseColor.Stone => ("oklch(0.147 0.004 49.25)", "oklch(0.985 0.001 106.423)", "oklch(0.216 0.006 56.043)", "oklch(0.923 0.003 48.717)", "oklch(0.216 0.006 56.043)", "oklch(0.268 0.007 34.298)", "oklch(0.709 0.01 56.259)", "oklch(0.553 0.013 58.071)"),
            ShadcnBaseColor.Gray => ("oklch(0.13 0.028 261.692)", "oklch(0.985 0.002 247.839)", "oklch(0.21 0.034 264.665)", "oklch(0.928 0.006 264.531)", "oklch(0.21 0.034 264.665)", "oklch(0.278 0.033 256.848)", "oklch(0.707 0.022 261.325)", "oklch(0.551 0.027 264.364)"),
            _ => ("oklch(0.145 0 0)", "oklch(0.985 0 0)", "oklch(0.205 0 0)", "oklch(0.922 0 0)", "oklch(0.205 0 0)", "oklch(0.269 0 0)", "oklch(0.708 0 0)", "oklch(0.556 0 0)"),
        };

        if (accent != ShadcnAccentColor.Default)
        {
            (lPri, lPriFg, lRing, dPri, dPriFg, dRing) = accent switch
            {
                ShadcnAccentColor.Red => ("oklch(0.577 0.245 27.325)", "oklch(0.971 0.013 17.38)", "oklch(0.704 0.191 22.216)", "oklch(0.637 0.237 25.331)", "oklch(0.971 0.013 17.38)", "oklch(0.396 0.141 25.723)"),
                ShadcnAccentColor.Rose => ("oklch(0.645 0.246 16.439)", "oklch(0.969 0.015 12.422)", "oklch(0.645 0.246 16.439)", "oklch(0.645 0.246 16.439)", "oklch(0.969 0.015 12.422)", "oklch(0.41 0.159 10.272)"),
                ShadcnAccentColor.Orange => ("oklch(0.705 0.213 47.604)", "oklch(0.98 0.016 73.684)", "oklch(0.705 0.213 47.604)", "oklch(0.646 0.222 41.116)", "oklch(0.98 0.016 73.684)", "oklch(0.408 0.123 38.172)"),
                ShadcnAccentColor.Green => ("oklch(0.723 0.219 149.579)", "oklch(0.982 0.018 155.826)", "oklch(0.723 0.219 149.579)", "oklch(0.696 0.17 162.48)", "oklch(0.393 0.095 152.535)", "oklch(0.527 0.154 150.069)"),
                ShadcnAccentColor.Blue => ("oklch(0.623 0.214 259.815)", "oklch(0.97 0.014 254.604)", "oklch(0.623 0.214 259.815)", "oklch(0.546 0.245 262.881)", "oklch(0.379 0.146 265.522)", "oklch(0.488 0.243 264.376)"),
                ShadcnAccentColor.Yellow => ("oklch(0.795 0.184 86.047)", "oklch(0.421 0.095 57.708)", "oklch(0.795 0.184 86.047)", "oklch(0.795 0.184 86.047)", "oklch(0.421 0.095 57.708)", "oklch(0.554 0.135 66.442)"),
                _ => ("oklch(0.606 0.25 292.717)", "oklch(0.969 0.016 293.756)", "oklch(0.606 0.25 292.717)", "oklch(0.541 0.281 293.009)", "oklch(0.969 0.016 293.756)", "oklch(0.541 0.281 293.009)"),
            };
        }

        var sb = new StringBuilder();
        sb.AppendLine($"/* shadcn/ui v4 theme: {baseColor} / {accent} / radius {RadiusCssValue(radius)} */");
        sb.AppendLine(":root {");
        sb.AppendLine($"  --radius: {RadiusCssValue(radius)};");
        sb.AppendLine("  --background: oklch(1 0 0);");
        sb.AppendLine($"  --foreground: {lFg};");
        sb.AppendLine("  --card: oklch(1 0 0);");
        sb.AppendLine($"  --card-foreground: {lFg};");
        sb.AppendLine("  --popover: oklch(1 0 0);");
        sb.AppendLine($"  --popover-foreground: {lFg};");
        sb.AppendLine($"  --primary: {lPri};");
        sb.AppendLine($"  --primary-foreground: {lPriFg};");
        sb.AppendLine($"  --secondary: {lSec};");
        sb.AppendLine($"  --secondary-foreground: {lFg};");
        sb.AppendLine($"  --muted: {lSec};");
        sb.AppendLine($"  --muted-foreground: {lMutFg};");
        sb.AppendLine($"  --accent: {lSec};");
        sb.AppendLine($"  --accent-foreground: {lFg};");
        sb.AppendLine("  --destructive: oklch(0.577 0.245 27.325);");
        sb.AppendLine($"  --border: {lBdr};");
        sb.AppendLine($"  --input: {lBdr};");
        sb.AppendLine($"  --ring: {lRing};");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine(".dark {");
        sb.AppendLine($"  --background: {dBg};");
        sb.AppendLine($"  --foreground: {dFg};");
        sb.AppendLine($"  --card: {dCard};");
        sb.AppendLine($"  --card-foreground: {dFg};");
        sb.AppendLine($"  --popover: {dCard};");
        sb.AppendLine($"  --popover-foreground: {dFg};");
        sb.AppendLine($"  --primary: {dPri};");
        sb.AppendLine($"  --primary-foreground: {dPriFg};");
        sb.AppendLine($"  --secondary: {dSec};");
        sb.AppendLine($"  --secondary-foreground: {dFg};");
        sb.AppendLine($"  --muted: {dSec};");
        sb.AppendLine($"  --muted-foreground: {dMutFg};");
        sb.AppendLine($"  --accent: {dSec};");
        sb.AppendLine($"  --accent-foreground: {dFg};");
        sb.AppendLine("  --destructive: oklch(0.704 0.191 22.216);");
        sb.AppendLine("  --border: oklch(1 0 0 / 10%);");
        sb.AppendLine("  --input: oklch(1 0 0 / 15%);");
        sb.AppendLine($"  --ring: {dRing};");
        sb.Append("}");
        return sb.ToString();
    }
}
