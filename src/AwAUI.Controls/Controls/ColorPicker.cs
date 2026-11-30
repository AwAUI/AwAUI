using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls;

/// <summary>HSV, RGB, and Hex conversion helpers for <see cref="ColorView"/> and <see cref="ColorPicker"/>.</summary>
public static class ColorMath
{
    /// <summary>Converts an sRGB <see cref="Color"/> to HSVA where Hue is in [0, 360) and S, V, A are in [0, 1].</summary>
    public static (double H, double S, double V, double A) ColorToHsv(Color color)
    {
        double r = Clamp01(color.R);
        double g = Clamp01(color.G);
        double b = Clamp01(color.B);
        double a = Clamp01(color.A);

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0;
        if (delta > 1e-6)
        {
            if (max == r)
                h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g)
                h = 60.0 * (((b - r) / delta) + 2.0);
            else
                h = 60.0 * (((r - g) / delta) + 4.0);

            if (h < 0) h += 360.0;
        }

        double s = max <= 1e-6 ? 0.0 : delta / max;
        double v = max;
        return (h, s, v, a);
    }

    /// <summary>Converts HSVA (H in [0, 360], S, V, A in [0, 1]) to an sRGB <see cref="Color"/>.</summary>
    public static Color HsvToColor(double h, double s, double v, double a = 1.0)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Clamp01(s);
        v = Clamp01(v);
        a = Clamp01(a);

        double c = v * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = v - c;

        double r, g, b;
        if (h < 60.0) { r = c; g = x; b = 0; }
        else if (h < 120.0) { r = x; g = c; b = 0; }
        else if (h < 180.0) { r = 0; g = c; b = x; }
        else if (h < 240.0) { r = 0; g = x; b = c; }
        else if (h < 300.0) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }

        return new Color((float)(r + m), (float)(g + m), (float)(b + m), (float)a);
    }

    /// <summary>Formats a <see cref="Color"/> as uppercase <c>#RRGGBB</c> or <c>#AARRGGBB</c>.</summary>
    public static string FormatHex(Color color, bool includeAlpha = false)
    {
        byte r = ToByte(color.R);
        byte g = ToByte(color.G);
        byte b = ToByte(color.B);
        if (!includeAlpha)
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
        byte a = ToByte(color.A);
        return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", a, r, g, b);
    }

    /// <summary>Parses <c>#RRGGBB</c>, <c>#AARRGGBB</c>, or <c>#RGB</c> (with or without leading <c>#</c>).</summary>
    public static bool TryParseHex(string? text, bool allowAlpha, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text!.Trim();
        if (s[0] == '#') s = s.Substring(1);

        if (s.Length == 3)
        {
            s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
        }

        if (s.Length == 6)
        {
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
                return false;
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }

        if (s.Length == 8 && allowAlpha)
        {
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
                return false;
            color = Color.FromRgba((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));
            return true;
        }

        return false;
    }

    static double Clamp01(double value) => value < 0 ? 0 : value > 1 ? 1 : value;

    static byte ToByte(float value) => (byte)Math.Round(Clamp01(value) * 255.0);
}

/// <summary>An inline HSV color editor with saturation-value spectrum, hue/alpha sliders, hex input, and preset swatches.</summary>
public sealed partial class ColorView : Control
{
    static readonly Color[] DefaultPalette =
    {
        AwAUI.Color.FromRgb(0, 0, 0),
        AwAUI.Color.FromRgb(255, 255, 255),
        AwAUI.Color.FromRgb(239, 68, 68),
        AwAUI.Color.FromRgb(249, 115, 22),
        AwAUI.Color.FromRgb(234, 179, 8),
        AwAUI.Color.FromRgb(34, 197, 94),
        AwAUI.Color.FromRgb(20, 184, 166),
        AwAUI.Color.FromRgb(59, 130, 246),
        AwAUI.Color.FromRgb(99, 102, 241),
        AwAUI.Color.FromRgb(168, 85, 247),
        AwAUI.Color.FromRgb(236, 72, 153),
        AwAUI.Color.FromRgb(100, 116, 139),
    };

    protected override string GlobalStyleSheet => """
        @layer aw-controls-defaults {
          :where(.aw-color-view) {
            display: flex;
            flex-direction: column;
            gap: 8px;
            width: 240px;
          }
          :where(.aw-color-view [part="spectrum"]) {
            position: relative;
            width: 100%;
            height: 150px;
            border-radius: var(--aw-radius, 4px);
            overflow: hidden;
            cursor: crosshair;
          }
          :where(.aw-color-view [part="spectrum-thumb"]) {
            position: absolute;
            width: 12px;
            height: 12px;
            border: 2px solid #ffffff;
            border-radius: 999px;
            transform: translate(-50%, -50%);
            pointer-events: none;
          }
          :where(.aw-color-view [part="controls"]) {
            display: flex;
            align-items: center;
            gap: 8px;
          }
          :where(.aw-color-view [part="preview"]) {
            width: 32px;
            height: 32px;
            flex-shrink: 0;
            border-radius: var(--aw-radius, 4px);
            border: 1px solid var(--aw-border, #c8ced6);
          }
          :where(.aw-color-view [part="sliders"]) {
            display: flex;
            flex-direction: column;
            gap: 6px;
            flex: 1;
            min-width: 0;
          }
          :where(.aw-color-hue-slider),
          :where(.aw-color-alpha-slider) {
            display: flex;
            align-items: center;
            width: 100%;
            height: 20px;
          }
          :where(.aw-color-hue-slider [part="track"]),
          :where(.aw-color-alpha-slider [part="track"]) {
            width: 100%;
            height: 8px;
            border-radius: 999px;
          }
          :where(.aw-color-view [part="swatches"]) {
            display: flex;
            flex-wrap: wrap;
            gap: 4px;
          }
          :where(.aw-color-view [part="swatch"]) {
            width: 20px;
            height: 20px;
            padding: 0;
            border-radius: var(--aw-radius, 4px);
            border: 1px solid var(--aw-border, #c8ced6);
            cursor: pointer;
          }
        }
        """;

    readonly ControllableState<Color> _color = new();
    readonly Ref<Element> _spectrumRef = new();
    double _h;
    double _s;
    double _v = 1.0;
    double _a = 1.0;
    bool _hsvInitialized;
    bool _draggingSpectrum;
    long _spectrumPointerId;
    string? _hexDraft;
    bool _hexInvalid;

    /// <summary>Controlled selected color.</summary>
    public Color? Color { get; set; }

    /// <summary>Initial uncontrolled color.</summary>
    public Color DefaultColor { get; set; } = AwAUI.Color.Black;

    /// <summary>Reports color changes.</summary>
    public Action<Color>? ColorChanged { get; set; }

    /// <summary>Shows or hides the alpha slider and alpha hex digits.</summary>
    public bool IsAlphaEnabled { get; set; } = true;

    /// <summary>Shows or hides the hex color input box.</summary>
    public bool IsHexInputVisible { get; set; } = true;

    /// <summary>Preset swatch colors; defaults to a standard 12-color palette when null.</summary>
    public IReadOnlyList<Color>? PaletteColors { get; set; }

    public bool IsEnabled { get; set; } = true;

    protected override Node Build()
    {
        var current = _color.Sync(Color.HasValue, Color.GetValueOrDefault(), DefaultColor, ColorChanged);
        SyncHsvFromColor(current);

        string pureHueHex = ColorMath.FormatHex(ColorMath.HsvToColor(_h, 1.0, 1.0), includeAlpha: false);
        string currentHex = ColorMath.FormatHex(current, includeAlpha: IsAlphaEnabled);
        string currentRgba = string.Format(
            CultureInfo.InvariantCulture,
            "rgba({0}, {1}, {2}, {3:0.###})",
            (int)Math.Round(current.R * 255f),
            (int)Math.Round(current.G * 255f),
            (int)Math.Round(current.B * 255f),
            IsAlphaEnabled ? current.A : 1f);
        string opaqueHex = ColorMath.FormatHex(current, includeAlpha: false);

        var spectrumThumb = new Div
        {
            Style = string.Format(
                CultureInfo.InvariantCulture,
                "left: {0:0.##}%; top: {1:0.##}%; background-color: {2};",
                _s * 100.0,
                (1.0 - _v) * 100.0,
                opaqueHex),
        };
        spectrumThumb.Attributes["part"] = "spectrum-thumb";

        var whiteOverlay = new Div
        {
            Style = "position: absolute; inset: 0; background: linear-gradient(to right, #ffffff, rgba(255,255,255,0)); pointer-events: none;",
        };
        var blackOverlay = new Div
        {
            Style = "position: absolute; inset: 0; background: linear-gradient(to bottom, rgba(0,0,0,0), #000000); pointer-events: none;",
        };

        var spectrum = new Div
        {
            Ref = _spectrumRef,
            Role = Role.Group,
            TabIndex = IsEnabled ? 0 : -1,
            AriaLabel = "Color spectrum",
            Style = "background-color: " + pureHueHex + ";",
            Children = [whiteOverlay, blackOverlay, spectrumThumb],
            OnPointerDown = OnSpectrumPointerDown,
            OnPointerMove = OnSpectrumPointerMove,
            OnPointerUp = OnSpectrumPointerUp,
            OnPointerCancel = OnSpectrumPointerCancel,
            OnKeyDown = OnSpectrumKeyDown,
        };
        spectrum.Attributes["part"] = "spectrum";
        spectrum.Attributes["aria-disabled"] = IsEnabled ? null : "true";

        var preview = new Div
        {
            Style = "background-color: " + currentRgba + ";",
            AriaLabel = "Selected color " + currentHex,
        };
        preview.Attributes["part"] = "preview";

        var hueSlider = new Slider
        {
            Class = "aw-color-hue-slider",
            AriaLabel = "Hue",
            Minimum = 0,
            Maximum = 360,
            SmallChange = 1,
            Value = Math.Round(_h),
            IsEnabled = IsEnabled,
            Attributes = new AttributeDictionary { ["part"] = "hue-slider" },
            ValueChanged = h =>
            {
                _h = h >= 360 ? 359.999 : Math.Max(0, h);
                CommitHsv();
            },
        };

        var sliders = new Div { Children = [hueSlider] };
        sliders.Attributes["part"] = "sliders";

        if (IsAlphaEnabled)
        {
            var alphaSlider = new Slider
            {
                Class = "aw-color-alpha-slider",
                AriaLabel = "Alpha",
                Minimum = 0,
                Maximum = 100,
                SmallChange = 1,
                Value = Math.Round(_a * 100.0),
                IsEnabled = IsEnabled,
                Style = "--aw-color-opaque: " + opaqueHex + ";",
                Attributes = new AttributeDictionary { ["part"] = "alpha-slider" },
                ValueChanged = pct =>
                {
                    _a = Math.Max(0, Math.Min(100, pct)) / 100.0;
                    CommitHsv();
                },
            };
            sliders.Children.Add(alphaSlider);
        }

        var controls = new Div { Children = [preview, sliders] };
        controls.Attributes["part"] = "controls";

        var root = Apply(new Div { Role = Role.Group, Children = [spectrum, controls] }, "aw-color-view");
        root.AriaLabel = AriaLabel ?? "Color picker";
        root.Attributes["aria-disabled"] = IsEnabled ? null : "true";

        if (IsHexInputVisible)
        {
            var hexInput = new TextBox
            {
                Class = "aw-color-hex-input",
                AriaLabel = "Hex color",
                Text = _hexDraft ?? currentHex,
                IsInvalid = _hexInvalid,
                IsEnabled = IsEnabled,
                Watermark = IsAlphaEnabled ? "#AARRGGBB" : "#RRGGBB",
                Attributes = new AttributeDictionary { ["part"] = "hex-input" },
                TextChanged = text =>
                {
                    _hexDraft = text;
                    if (ColorMath.TryParseHex(text, IsAlphaEnabled, out var parsed))
                    {
                        _hexInvalid = false;
                        SetFromExternalColor(parsed);
                    }
                    else
                    {
                        _hexInvalid = true;
                        Invalidate();
                    }
                },
            };
            var hexRow = new Div { Children = [hexInput] };
            hexRow.Attributes["part"] = "hex-row";
            root.Children.Add(hexRow);
        }

        var palette = PaletteColors ?? DefaultPalette;
        if (palette.Count > 0)
        {
            var swatches = new Div();
            swatches.Attributes["part"] = "swatches";
            foreach (var swatch in palette)
            {
                string swatchHex = ColorMath.FormatHex(swatch, includeAlpha: false);
                bool selected = ColorsClose(swatch, current, checkAlpha: false);
                var btn = new UIButton
                {
                    Class = "aw-color-swatch",
                    Disabled = !IsEnabled,
                    AriaLabel = swatchHex,
                    Style = "background-color: " + swatchHex + ";",
                    OnClick = _ =>
                    {
                        if (!IsEnabled) return;
                        var next = IsAlphaEnabled ? swatch.WithAlpha((float)_a) : swatch.WithAlpha(1f);
                        SetFromExternalColor(next);
                    },
                };
                btn.Attributes["part"] = "swatch";
                btn.Attributes["data-color"] = swatchHex;
                btn.Attributes["data-selected"] = selected ? "true" : null;
                swatches.Children.Add(btn);
            }
            root.Children.Add(swatches);
        }

        return root;
    }

    void SyncHsvFromColor(Color current)
    {
        if (!_hsvInitialized)
        {
            (_h, _s, _v, _a) = ColorMath.ColorToHsv(current);
            _hsvInitialized = true;
            return;
        }

        var fromHsv = ColorMath.HsvToColor(_h, _s, _v, IsAlphaEnabled ? _a : 1.0);
        if (!ColorsClose(fromHsv, current, IsAlphaEnabled))
        {
            var (h, s, v, a) = ColorMath.ColorToHsv(current);
            if (s > 1e-4 && v > 1e-4) _h = h;
            _s = s;
            _v = v;
            _a = IsAlphaEnabled ? a : 1.0;
        }
    }

    void SetFromExternalColor(Color next)
    {
        var (h, s, v, a) = ColorMath.ColorToHsv(next);
        if (s > 1e-4 && v > 1e-4) _h = h;
        _s = s;
        _v = v;
        _a = IsAlphaEnabled ? a : 1.0;
        _hsvInitialized = true;
        _color.Set(IsAlphaEnabled ? next : next.WithAlpha(1f));
    }

    void CommitHsv()
    {
        _hexDraft = null;
        _hexInvalid = false;
        _hsvInitialized = true;
        var next = ColorMath.HsvToColor(_h, _s, _v, IsAlphaEnabled ? _a : 1.0);
        _color.Set(next);
    }

    void OnSpectrumPointerDown(PointerEvent e)
    {
        if (!IsEnabled) return;
        if (e.Button != PointerButtons.Left && (e.PointerType == PointerType.Mouse || e.Button != PointerButtons.None)) return;
        if (e.CurrentTarget is not { } host) return;
        _draggingSpectrum = true;
        _spectrumPointerId = e.PointerId;
        host.SetPointerCapture(e.PointerId);
        UpdateSpectrumFromPointer(e);
    }

    void OnSpectrumPointerMove(PointerEvent e)
    {
        if (!IsEnabled || !_draggingSpectrum || e.PointerId != _spectrumPointerId) return;
        UpdateSpectrumFromPointer(e);
    }

    void OnSpectrumPointerUp(PointerEvent e)
    {
        if (!_draggingSpectrum || e.PointerId != _spectrumPointerId) return;
        if (IsEnabled) UpdateSpectrumFromPointer(e);
        EndSpectrumDrag(e.CurrentTarget);
    }

    void OnSpectrumPointerCancel(PointerEvent e)
    {
        if (!_draggingSpectrum || e.PointerId != _spectrumPointerId) return;
        EndSpectrumDrag(e.CurrentTarget);
    }

    void EndSpectrumDrag(Element? host)
    {
        if (_draggingSpectrum)
        {
            host?.ReleasePointerCapture(_spectrumPointerId);
            _draggingSpectrum = false;
        }
    }

    void UpdateSpectrumFromPointer(PointerEvent e)
    {
        var el = _spectrumRef.Current ?? e.CurrentTarget;
        if (el is null) return;
        var rect = el.BoundingRect;
        if (!rect.IsFinite || rect.Width <= 0 || rect.Height <= 0) return;
        var position = e.Position;
        if (el.Root?.Pipeline is RenderPipeline pipeline && !pipeline.TryMapToElement(el, position, out position)) return;

        double s = ((double)position.X - rect.Left) / rect.Width;
        double v = 1.0 - (((double)position.Y - rect.Top) / rect.Height);
        _s = Math.Max(0.0, Math.Min(1.0, s));
        _v = Math.Max(0.0, Math.Min(1.0, v));
        CommitHsv();
    }

    void OnSpectrumKeyDown(KeyEvent e)
    {
        if (!IsEnabled) return;
        double step = (e.Modifiers & KeyModifiers.Shift) != 0 ? 0.1 : 0.02;
        bool handled = true;
        switch (e.Key)
        {
            case "ArrowLeft": _s = Math.Max(0, _s - step); break;
            case "ArrowRight": _s = Math.Min(1, _s + step); break;
            case "ArrowDown": _v = Math.Max(0, _v - step); break;
            case "ArrowUp": _v = Math.Min(1, _v + step); break;
            default: handled = false; break;
        }
        if (!handled) return;
        e.PreventDefault();
        CommitHsv();
    }

    static bool ColorsClose(Color a, Color b, bool checkAlpha)
    {
        const float eps = 0.005f;
        return Math.Abs(a.R - b.R) < eps
            && Math.Abs(a.G - b.G) < eps
            && Math.Abs(a.B - b.B) < eps
            && (!checkAlpha || Math.Abs(a.A - b.A) < eps);
    }
}

/// <summary>A color picker button that opens a <see cref="ColorView"/> inside an anchored popup.</summary>
public sealed partial class ColorPicker : Control
{
    protected override string GlobalStyleSheet => """
        @layer aw-controls-defaults {
          :where(.aw-color-picker) { display: inline-block; }
          :where(.aw-color-picker-trigger) {
            display: inline-flex;
            align-items: center;
            gap: 8px;
          }
          :where(.aw-color-picker-trigger [part="swatch"]) {
            width: 16px;
            height: 16px;
            border-radius: 3px;
            border: 1px solid var(--aw-border, #c8ced6);
            flex-shrink: 0;
          }
          :where(.aw-color-picker-trigger [part="indicator"]) {
            width: 8px;
            height: 5px;
            background-color: currentColor;
            clip-path: polygon(0 0, 50% 70%, 100% 0, 100% 30%, 50% 100%, 0 30%);
          }
          :where(.aw-color-picker-content) {
            padding: var(--aw-content-padding, 12px);
            border: 1px solid var(--aw-border, #c8ced6);
            border-radius: var(--aw-radius, 6px);
            background-color: var(--aw-surface, #ffffff);
            color: var(--aw-text, #1f2328);
          }
        }
        """;

    readonly ControllableState<Color> _color = new();

    /// <summary>Controlled selected color.</summary>
    public Color? Color { get; set; }

    /// <summary>Initial uncontrolled color.</summary>
    public Color DefaultColor { get; set; } = AwAUI.Color.Black;

    /// <summary>Reports color changes.</summary>
    public Action<Color>? ColorChanged { get; set; }

    /// <summary>Shows or hides the alpha slider and alpha hex digits.</summary>
    public bool IsAlphaEnabled { get; set; } = true;

    /// <summary>Shows or hides the hex color input box.</summary>
    public bool IsHexInputVisible { get; set; } = true;

    /// <summary>Preset swatch colors passed to the inner <see cref="ColorView"/>.</summary>
    public IReadOnlyList<Color>? PaletteColors { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>Controlled popup open state.</summary>
    public bool? IsOpen { get; set; }

    /// <summary>Initial uncontrolled popup open state.</summary>
    public bool DefaultIsOpen { get; set; }

    /// <summary>Reports popup open state changes.</summary>
    public Action<bool>? IsOpenChanged { get; set; }

    public Placement Placement { get; set; } = Placement.BottomStart;
    public float SideOffset { get; set; } = 4;

    protected override Node Build()
    {
        var current = _color.Sync(Color.HasValue, Color.GetValueOrDefault(), DefaultColor, ColorChanged);
        string hex = ColorMath.FormatHex(current, includeAlpha: IsAlphaEnabled && current.A < 1f);
        string rgba = string.Format(
            CultureInfo.InvariantCulture,
            "rgba({0}, {1}, {2}, {3:0.###})",
            (int)Math.Round(current.R * 255f),
            (int)Math.Round(current.G * 255f),
            (int)Math.Round(current.B * 255f),
            IsAlphaEnabled ? current.A : 1f);

        var swatch = new Div { Style = "background-color: " + rgba + ";" };
        swatch.Attributes["part"] = "swatch";
        swatch.Attributes["aria-hidden"] = "true";

        var label = new UIText(hex);
        label.Attributes["part"] = "label";

        var indicator = new Div();
        indicator.Attributes["part"] = "indicator";
        indicator.Attributes["aria-hidden"] = "true";

        var triggerAttrs = DisclosureParts.TriggerAttributes(AriaLabel ?? ("Color " + hex), IsEnabled);
        triggerAttrs["part"] = "trigger";

        var trigger = new Popover.Trigger
        {
            Class = "aw-button aw-color-picker-trigger",
            Attributes = triggerAttrs,
            Children = [swatch, label, indicator],
        };

        var colorView = new ColorView
        {
            Color = current,
            IsAlphaEnabled = IsAlphaEnabled,
            IsHexInputVisible = IsHexInputVisible,
            PaletteColors = PaletteColors,
            IsEnabled = IsEnabled,
            ColorChanged = next => _color.Set(next),
        };

        var panel = new Popover.Content
        {
            Class = "aw-color-picker-content",
            Attributes = new AttributeDictionary
            {
                ["part"] = "content",
                ["aria-label"] = "Color picker",
            },
            Side = Placement.Side,
            Align = Placement.Align,
            SideOffset = SideOffset,
            CollisionPadding = 8,
            Children = [colorView],
        };

        return Apply(new Div
        {
            Children =
            [
                new Popover.Root
                {
                    Open = IsOpen,
                    DefaultOpen = DefaultIsOpen,
                    OnOpenChange = IsOpenChanged,
                    Children = [trigger, new Popover.Portal { Children = [panel] }],
                }
            ],
        }, "aw-color-picker");
    }
}
