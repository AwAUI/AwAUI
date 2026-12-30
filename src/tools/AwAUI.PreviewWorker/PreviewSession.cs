using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.HotReload.Agent;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using AwAUI.UI.HotReload;

namespace AwAUI.PreviewWorker;

/// <summary>Discovered preview variant metadata returned to the IDE.</summary>
public sealed record PreviewVariantDescriptor(
    string Id,
    string Name,
    int Width,
    int Height,
    double Scale,
    bool Dark,
    bool HighContrast,
    bool ReducedMotion);

/// <summary>Editable prop metadata discovered on the previewed component.</summary>
public sealed record PreviewPropDescriptor(
    string Name,
    string TypeName,
    string? CurrentValue);

/// <summary>Rendered frame output (PNG bytes + metadata + damage rect + cursor).</summary>
public sealed record PreviewFrameOutput(
    int Width,
    int Height,
    double Scale,
    byte[] PngBytes,
    string Cursor,
    long FrameMs,
    int? DamageX,
    int? DamageY,
    int? DamageW,
    int? DamageH,
    string? Error = null);

/// <summary>Hit-test inspection payload for click-to-source and WPF-style box-model adorners.</summary>
public sealed record PreviewInspectResult(
    bool Found,
    string? Tag,
    string? Classes,
    string? ComponentName,
    string? SourcePath,
    double X,
    double Y,
    double Width,
    double Height,
    string? Display,
    string? Background,
    string? Id = null,
    double MarginTop = 0,
    double MarginRight = 0,
    double MarginBottom = 0,
    double MarginLeft = 0,
    double PaddingTop = 0,
    double PaddingRight = 0,
    double PaddingBottom = 0,
    double PaddingLeft = 0,
    string? TextPreview = null,
    int TagOccurrenceIndex = -1);

/// <summary>Hierarchical visual tree node exported to IDE Document Outline panels (e.g. Visual Studio Ctrl+Alt+T).</summary>
public sealed record PreviewVisualNode(
    string Tag,
    string? Id,
    string Classes,
    string? ComponentName,
    string? SourcePath,
    double X,
    double Y,
    double Width,
    double Height,
    IReadOnlyList<PreviewVisualNode> Children);

/// <summary>
/// Headless, interactive AwAUI Live Preview runtime host (Phase 3).
/// Runs on a single UI thread using <see cref="HeadlessPlatform"/> + <see cref="SoftwareRenderBackend"/>
/// (pure C# SIMD, zero GPU/native dependencies), loads user project assemblies into a collectible
/// <see cref="AssemblyLoadContext"/> (shadow-loaded from memory so zero file locks occur), and supports:
/// <list type="bullet">
/// <item>Multi-variant <see cref="AwAuiPreviewAttribute"/> discovery,</item>
/// <item>Live pointer/wheel/keyboard/text interaction + cursor sync,</item>
/// <item>Theme/DPR/HighContrast/ReducedMotion/FontScale/RTL environment toggles,</item>
/// <item>Click-to-source element hit-testing via <see cref="ComponentSourceAttribute"/>,</item>
/// <item>Live property overrides,</item>
/// <item>Sub-10ms Style Patches and ~50ms Hot-Swap Patch Assemblies preserving state!</item>
/// </list>
/// </summary>
public sealed class PreviewSession : IDisposable
{
    readonly HeadlessPlatform _platform;
    readonly HeadlessWindow _window;
    readonly SoftwareRenderBackend _renderer;
    readonly TextEngine _textEngine;
    readonly UIHost _host;
    readonly ManualUIClock _clock = new();
    readonly Stopwatch _wallClock = Stopwatch.StartNew();
    long _lastInputWallMs;

    CollectibleUserAssemblyContext? _userAlc;
    Assembly? _userAssembly;
    string? _loadedAssemblyPath;
    long _loadedAssemblyTicks;
    long _loadedAssemblyLength;
    Type? _componentType;
    Component? _mountedComponent;
    string? _activeVariantId;
    string? _lastUnhandledError;
    bool _animationsPaused;

    readonly FontCollection? _fontCollection;

    public PreviewSession(int width = 640, int height = 420, double scale = 1.0, bool useTestTextEngine = false)
    {
        AppContext.SetSwitch(HotReloadFeature.SwitchName, true);
        AppContext.SetSwitch(DesignMode.SwitchName, true);

        _platform = new HeadlessPlatform();
        _window = (HeadlessWindow)_platform.CreateWindow(new WindowOptions
        {
            Size = new Size(Math.Max(64, width), Math.Max(64, height)),
            Title = "AwAUI Live Preview",
        });
        if (Math.Abs(scale - 1.0) > 0.001)
            _window.Resize(new Size(Math.Max(64, width), Math.Max(64, height)), Math.Clamp(scale, 0.5, 4.0));

        _renderer = new SoftwareRenderBackend();
        _textEngine = CreateTextEngine(useTestTextEngine, out _fontCollection);
        _host = new UIHost(_window, _renderer, _textEngine, _platform.Dispatcher, _platform.GetService<PlatformSettings>()) { PlatformBackend = _platform };
        _host.Root.Clock = _clock;
        _host.ClearColor = new Color(1f, 1f, 1f, 1f);
        _host.Root.UnhandledError += e => _lastUnhandledError = e.Exception.Message;
        _host.UseFluentTheme();
        _window.Show();
    }

    public UIHost Host => _host;
    public HeadlessWindow Window => _window;
    public HeadlessPlatform Platform => _platform;
    public bool IsMounted => _mountedComponent is not null || _componentType is not null;

    /// <summary>Loads (or reloads) a user project assembly into a fresh collectible ALC from memory.</summary>
    public IReadOnlyList<PreviewVariantDescriptor> LoadAssemblyAndMount(
        string assemblyPath,
        string componentTypeName,
        string? variantId = null,
        IReadOnlyList<string>? referencePaths = null)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            throw new FileNotFoundException("Target assembly not found. Build the project once to enable live preview.", assemblyPath);

        string fullPath = Path.GetFullPath(assemblyPath);
        var fi = new FileInfo(fullPath);
        long ticks = fi.LastWriteTimeUtc.Ticks;
        long length = fi.Length;
        bool needsReload = _userAssembly is null
            || !string.Equals(_loadedAssemblyPath, fullPath, StringComparison.OrdinalIgnoreCase)
            || _loadedAssemblyTicks != ticks
            || _loadedAssemblyLength != length;
        if (needsReload)
        {
            var newAlc = new CollectibleUserAssemblyContext(fullPath, referencePaths);
            Assembly newAssembly;
            Type? newComponentType;
            try
            {
                byte[] dllBytes = File.ReadAllBytes(fullPath);
                string pdbPath = Path.ChangeExtension(fullPath, ".pdb");
                byte[]? pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

                using var dllMs = new MemoryStream(dllBytes, writable: false);
                using var pdbMs = pdbBytes is not null ? new MemoryStream(pdbBytes, writable: false) : null;
                newAssembly = pdbMs is not null
                    ? newAlc.LoadFromStream(dllMs, pdbMs)
                    : newAlc.LoadFromStream(dllMs);

                newComponentType = newAssembly.GetType(componentTypeName, throwOnError: false)
                    ?? SafeGetTypes(newAssembly).FirstOrDefault(t =>
                        string.Equals(t.Name, componentTypeName, StringComparison.Ordinal)
                        && IsPreviewableType(t));

                if (newComponentType is null)
                    throw new InvalidOperationException($"Component type '{componentTypeName}' was not found in '{Path.GetFileName(fullPath)}'.");
            }
            catch
            {
                try { newAlc.Unload(); } catch { }
                throw;
            }

            UnloadUserAssembly();
            _userAlc = newAlc;
            _userAssembly = newAssembly;
            _loadedAssemblyPath = fullPath;
            _loadedAssemblyTicks = ticks;
            _loadedAssemblyLength = length;

            // Register any bundled Fonts/ next to the user project output so custom fonts render faithfully!
            RegisterFontsFromDirectory(Path.Combine(Path.GetDirectoryName(fullPath) ?? string.Empty, "Fonts"));

            // Auto-initialize project theme / global styles (e.g. ShadcnTheme.Register(), Application.Initialize())
            InitializeUserAssemblyThemes(_userAssembly, _userAlc);
            _componentType = newComponentType;
        }
        else
        {
            _componentType = _userAssembly!.GetType(componentTypeName, throwOnError: false)
                ?? SafeGetTypes(_userAssembly).FirstOrDefault(t =>
                    string.Equals(t.Name, componentTypeName, StringComparison.Ordinal)
                    && IsPreviewableType(t));

            if (_componentType is null)
                throw new InvalidOperationException($"Component type '{componentTypeName}' was not found in '{Path.GetFileName(fullPath)}'.");
        }

        return MountComponentType(_componentType, variantId);
    }

    /// <summary>
    /// Loads a standalone in-memory compiled component assembly (used for unbuilt single-file `.awaui`
    /// preview or WPF-style "Disable project code" safe mode) into a fresh collectible ALC.
    /// </summary>
    public IReadOnlyList<PreviewVariantDescriptor> LoadStandaloneBytesAndMount(
        byte[] dllBytes,
        byte[]? pdbBytes,
        string componentTypeName,
        string? variantId = null,
        string? probeDirectory = null,
        IReadOnlyList<string>? referencePaths = null)
    {
        if (dllBytes is null || dllBytes.Length == 0)
            throw new ArgumentException("Standalone assembly bytes must not be empty.", nameof(dllBytes));

        string anchorPath = !string.IsNullOrWhiteSpace(probeDirectory)
            ? Path.Combine(probeDirectory!, "standalone.dll")
            : Path.Combine(AppContext.BaseDirectory, "standalone.dll");
        var newAlc = new CollectibleUserAssemblyContext(anchorPath, referencePaths);
        Assembly newAssembly;
        Type? newComponentType;
        try
        {
            using var dllMs = new MemoryStream(dllBytes, writable: false);
            using var pdbMs = pdbBytes is { Length: > 0 } ? new MemoryStream(pdbBytes, writable: false) : null;
            newAssembly = pdbMs is not null
                ? newAlc.LoadFromStream(dllMs, pdbMs)
                : newAlc.LoadFromStream(dllMs);

            newComponentType = newAssembly.GetType(componentTypeName, throwOnError: false)
                ?? SafeGetTypes(newAssembly).FirstOrDefault(HasPreviewAttributeOnTypeOrMethod)
                ?? SafeGetTypes(newAssembly).FirstOrDefault(t =>
                    typeof(Component).IsAssignableFrom(t) && !t.IsAbstract);

            if (newComponentType is null)
                throw new InvalidOperationException($"Standalone component type '{componentTypeName}' not found.");
        }
        catch
        {
            try { newAlc.Unload(); } catch { }
            throw;
        }

        UnloadUserAssembly();
        _userAlc = newAlc;
        _userAssembly = newAssembly;
        _loadedAssemblyPath = null;

        if (!string.IsNullOrWhiteSpace(probeDirectory))
        {
            RegisterFontsFromDirectory(Path.Combine(probeDirectory!, "Fonts"));
        }

        // Auto-initialize theme/global styles referenced by the standalone assembly (e.g. AwAUI.Shadcn)
        InitializeUserAssemblyThemes(_userAssembly, _userAlc);

        _componentType = newComponentType;
        return MountComponentType(_componentType, variantId);
    }

    static bool IsPreviewableType(Type t) =>
        (typeof(Component).IsAssignableFrom(t) && !t.IsAbstract) || HasPreviewAttributeOnTypeOrMethod(t);

    static bool HasPreviewAttributeOnTypeOrMethod(Type t)
    {
        try
        {
            if (t.GetCustomAttributes<AwAuiPreviewAttribute>(inherit: false).Any())
                return true;

            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (m.GetParameters().Length == 0
                    && typeof(Node).IsAssignableFrom(m.ReturnType)
                    && m.GetCustomAttributes<AwAuiPreviewAttribute>(inherit: false).Any())
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    /// <summary>Mounts an already-loaded <see cref="Component"/> type directly (also great for in-process tests).</summary>
    public IReadOnlyList<PreviewVariantDescriptor> MountComponentType(Type componentType, string? variantId = null)
    {
        _componentType = componentType ?? throw new ArgumentNullException(nameof(componentType));
        _lastUnhandledError = null;

        List<(PreviewVariantDescriptor Desc, MethodInfo? Factory)> variants = DiscoverVariants(componentType);
        var chosen = !string.IsNullOrEmpty(variantId)
            ? variants.FirstOrDefault(v => string.Equals(v.Desc.Id, variantId, StringComparison.Ordinal))
            : variants.FirstOrDefault();

        if (chosen.Desc is null)
            chosen = variants[0];

        _activeVariantId = chosen.Desc.Id;
        ApplyEnvironment(chosen.Desc.Width, chosen.Desc.Height, chosen.Desc.Scale, chosen.Desc.Dark, chosen.Desc.HighContrast, chosen.Desc.ReducedMotion, null, null);

        Node rootNode;
        if (chosen.Factory is not null)
        {
            object? produced = chosen.Factory.Invoke(null, null);
            rootNode = produced as Node ?? new Div();
            _mountedComponent = rootNode as Component;
        }
        else
        {
            object? instance = Activator.CreateInstance(componentType);
            _mountedComponent = instance as Component;
            rootNode = (Node?)_mountedComponent ?? new Div();
        }

        // Optional [assembly: AwAuiPreviewHost(typeof(MyPreviewHost))] wrapper for project themes / mock DI
        Node wrappedNode = ApplyAssemblyPreviewHost(componentType.Assembly, rootNode);

        _host.Mount(new ErrorBoundary
        {
            Fallback = ex =>
            {
                _lastUnhandledError = ex.Message;
                return new Div
                {
                    Style = "padding: 16px; background: #fee2e2; color: #991b1b; border-radius: 8px;",
                    Children = new NodeList { new global::AwAUI.UI.Text { Content = $"Preview Error: {ex.Message}" } },
                };
            },
            Children = new NodeList { wrappedNode },
        });

        _platform.RunFrame();
        return variants.Select(v => v.Desc).ToList();
    }

    public IReadOnlyList<PreviewPropDescriptor> GetProps()
    {
        if (_mountedComponent is null) return Array.Empty<PreviewPropDescriptor>();
        var list = new List<PreviewPropDescriptor>();
        Type t = _mountedComponent.GetType();
        foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
            if (p.DeclaringType == typeof(Node) || p.DeclaringType == typeof(Component)) continue;
            if (p.PropertyType == typeof(string) || p.PropertyType == typeof(bool)
                || p.PropertyType == typeof(int) || p.PropertyType == typeof(double)
                || p.PropertyType.IsEnum)
            {
                object? val = null;
                try { val = p.GetValue(_mountedComponent); } catch { }
                list.Add(new PreviewPropDescriptor(p.Name, p.PropertyType.Name, val?.ToString()));
            }
        }
        return list;
    }

    public PreviewFrameOutput SetProp(string name, string? rawValue)
    {
        if (_mountedComponent is not null)
        {
            PropertyInfo? prop = _mountedComponent.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop is not null && prop.CanWrite)
            {
                object? converted = ConvertPropValue(prop.PropertyType, rawValue);
                prop.SetValue(_mountedComponent, converted);
                HotReloadManager.NotifyMetadataUpdated(new[] { _mountedComponent.GetType() });
            }
        }
        return RenderFrame();
    }

    public PreviewFrameOutput ApplyEnvironment(
        int? width,
        int? height,
        double? scale,
        bool? dark,
        bool? highContrast,
        bool? reducedMotion,
        double? fontScale,
        bool? rtl)
    {
        if (width is int w && height is int h)
        {
            double s = scale ?? _window.RenderScale;
            _window.Resize(new Size(Math.Clamp(w, 64, 3840), Math.Clamp(h, 64, 2160)), Math.Clamp(s, 0.5, 4.0));
        }
        else if (scale is double sc)
        {
            _window.Resize(_window.ClientSize, Math.Clamp(sc, 0.5, 4.0));
        }

        if (dark is bool isDark)
        {
            _platform.AppearancePreference.PrefersDark = isDark;
            FluentTheme.SetVariant(_host.Root, isDark ? FluentThemeVariant.Dark : FluentThemeVariant.Light);
            _host.Root.RootElement.SetAttributeOverride("data-aw-theme", isDark ? "dark" : null);
            _host.ClearColor = isDark ? new Color(0.09f, 0.09f, 0.11f, 1f) : new Color(1f, 1f, 1f, 1f);
        }

        if (highContrast is bool hc)
            _platform.HeadlessSettings.SetHighContrast(hc);

        if (reducedMotion is bool rm)
            _platform.ReducedMotionPreference.PrefersReducedMotion = rm;

        if (fontScale is double fs)
            _host.SetRootFontScale(Math.Clamp(fs, 0.5, 3.0));

        if (rtl is bool isRtl)
            _host.Root.RootElement.SetAttributeOverride("dir", isRtl ? "rtl" : "ltr");

        return RenderFrame();
    }

    public PreviewFrameOutput StepAnimation(double deltaMs)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(Math.Max(0, deltaMs)));
        return RenderFrame();
    }

    public void SetAnimationsPaused(bool paused) => _animationsPaused = paused;

    void AdvanceClockForInput()
    {
        if (_animationsPaused) return;
        long nowMs = _wallClock.ElapsedMilliseconds;
        long delta = Math.Clamp(nowMs - _lastInputWallMs, 1, 5000);
        _lastInputWallMs = nowMs;
        _clock.Advance(TimeSpan.FromMilliseconds(delta));
    }

    static KeyModifiers BuildModifiers(bool shift, bool ctrl, bool alt, bool meta)
    {
        KeyModifiers mods = KeyModifiers.None;
        if (shift) mods |= KeyModifiers.Shift;
        if (ctrl) mods |= KeyModifiers.Control;
        if (alt) mods |= KeyModifiers.Alt;
        if (meta) mods |= KeyModifiers.Meta;
        return mods;
    }

    public PreviewFrameOutput HandlePointer(
        string kind, double x, double y, int button, int buttons,
        bool shift = false, bool ctrl = false, bool alt = false, bool meta = false)
    {
        AdvanceClockForInput();
        var pt = new Point((float)x, (float)y);
        RawPointerEventType type = kind switch
        {
            "down" => RawPointerEventType.Down,
            "up" => RawPointerEventType.Up,
            "leave" => RawPointerEventType.Leave,
            "enter" => RawPointerEventType.Enter,
            _ => RawPointerEventType.Move,
        };
        PointerButtons changed = button switch
        {
            0 => PointerButtons.Left,
            1 => PointerButtons.Middle,
            2 => PointerButtons.Right,
            _ => PointerButtons.None,
        };
        PointerButtons pressed = (PointerButtons)buttons;
        KeyModifiers mods = BuildModifiers(shift, ctrl, alt, meta);
        _window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1, pt, changed, pressed, mods, _clock.Now));
        return RenderFrame();
    }

    public PreviewFrameOutput HandleWheel(
        double x, double y, double deltaY, double deltaX,
        bool shift = false, bool ctrl = false, bool alt = false, bool meta = false)
    {
        AdvanceClockForInput();
        KeyModifiers mods = BuildModifiers(shift, ctrl, alt, meta);
        _window.WheelNotches(new Point((float)x, (float)y), (float)(deltaY / 120.0), (float)(deltaX / 120.0), mods);
        return RenderFrame();
    }

    public PreviewFrameOutput HandleTextInput(string text)
    {
        AdvanceClockForInput();
        if (!string.IsNullOrEmpty(text))
            _window.TypeText(text);
        return RenderFrame();
    }

    public PreviewFrameOutput HandleKey(string kind, string keyName, bool shift, bool ctrl, bool alt, bool meta)
    {
        AdvanceClockForInput();
        KeyModifiers mods = BuildModifiers(shift, ctrl, alt, meta);

        PhysicalKey pk = MapPhysicalKey(keyName);
        if (pk != PhysicalKey.Unknown)
        {
            var evtType = kind == "up" ? RawKeyEventType.Up : RawKeyEventType.Down;
            _window.SendKey(new RawKeyEvent(evtType, pk, mods, isRepeat: false, nativeCode: 0, timestamp: _clock.Now, logicalKey: keyName));
        }
        return RenderFrame();
    }

    public PreviewInspectResult InspectAt(double x, double y)
    {
        Element? hit = _host.Pipeline.HitTest(new Point((float)x, (float)y), ignorePointerEvents: true);
        if (hit is null)
            return new PreviewInspectResult(false, null, null, null, null, 0, 0, 0, 0, null, null);

        return BuildInspectResult(hit);
    }

    /// <summary>Code-to-Design bidirectional sync: locates the rendered element matching a tag/id/class from editor caret.</summary>
    public PreviewInspectResult HighlightElement(string? tag, string? id, string? className, int occurrenceIndex = 0)
    {
        Element? root = _host.Root.RootElement;
        if (root is null)
            return new PreviewInspectResult(false, null, null, null, null, 0, 0, 0, 0, null, null);

        if (!string.IsNullOrEmpty(id))
        {
            Element? byId = FindElement(root, e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (byId is not null) return BuildInspectResult(byId);
        }

        var matches = new List<Element>();
        CollectElements(root, e =>
        {
            if (e.Owner is ErrorBoundary) return false;
            bool tagOk = string.IsNullOrEmpty(tag)
                || string.Equals(e.Tag, tag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.Owner?.GetType().Name, tag, StringComparison.OrdinalIgnoreCase);
            if (!tagOk) return false;
            if (!string.IsNullOrEmpty(className))
            {
                string firstClass = className!.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                if (!string.IsNullOrEmpty(firstClass) && !e.Classes.Contains(firstClass))
                    return false;
            }
            Rect r = e.GetBoundingClientRect();
            return r.Width > 0 || r.Height > 0;
        }, matches);

        if (matches.Count == 0 && !string.IsNullOrEmpty(tag))
        {
            CollectElements(root, e =>
                string.Equals(e.Tag, tag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.Owner?.GetType().Name, tag, StringComparison.OrdinalIgnoreCase), matches);
        }

        if (matches.Count == 0)
            return new PreviewInspectResult(false, null, null, null, null, 0, 0, 0, 0, null, null);

        int idx = Math.Clamp(occurrenceIndex, 0, matches.Count - 1);
        return BuildInspectResult(matches[idx]);
    }

    /// <summary>Builds a visual element tree snapshot for IDE Document Outline panels (e.g. VS Ctrl+Alt+T).</summary>
    public PreviewVisualNode? GetVisualTree(int maxDepth = 16)
    {
        Element? root = _host.Root.RootElement;
        return root is null ? null : BuildVisualNode(root, 0, maxDepth);
    }

    static PreviewVisualNode BuildVisualNode(Element el, int depth, int maxDepth)
    {
        Rect rect = el.GetBoundingClientRect();
        Component? owner = el.Owner;
        var children = new List<PreviewVisualNode>();
        if (depth < maxDepth)
        {
            foreach (Element child in el.Children)
            {
                if (child is TextNodeElement tne && string.IsNullOrWhiteSpace(tne.Text)) continue;
                children.Add(BuildVisualNode(child, depth + 1, maxDepth));
            }
        }
        return new PreviewVisualNode(
            Tag: el.Tag,
            Id: el.Id,
            Classes: el.Classes.Count > 0 ? string.Join(" ", el.Classes) : string.Empty,
            ComponentName: owner?.GetType().Name,
            SourcePath: owner?.GetType().GetCustomAttribute<ComponentSourceAttribute>()?.Path,
            X: rect.X,
            Y: rect.Y,
            Width: rect.Width,
            Height: rect.Height,
            Children: children);
    }

    PreviewInspectResult BuildInspectResult(Element hit)
    {
        Rect rect = hit.GetBoundingClientRect();
        Component? owner = hit.Owner;
        string? compName = owner?.GetType().Name;
        string? srcPath = owner?.GetType().GetCustomAttribute<ComponentSourceAttribute>()?.Path;
        int tagOccurrenceIndex = ComputeOwnerTagOccurrenceIndex(_host.Root.RootElement, hit, owner);
        string classes = hit.Classes.Count > 0 ? string.Join(" ", hit.Classes) : string.Empty;
        var cs = hit.ComputedStyle;
        float basis = rect.Width > 0 ? rect.Width : 0f;
        double mTop = cs is not null && cs.MarginTop.IsLengthPercentage ? cs.MarginTop.Value.Resolve(basis) : 0;
        double mRight = cs is not null && cs.MarginRight.IsLengthPercentage ? cs.MarginRight.Value.Resolve(basis) : 0;
        double mBottom = cs is not null && cs.MarginBottom.IsLengthPercentage ? cs.MarginBottom.Value.Resolve(basis) : 0;
        double mLeft = cs is not null && cs.MarginLeft.IsLengthPercentage ? cs.MarginLeft.Value.Resolve(basis) : 0;
        double pTop = cs is not null ? cs.PaddingTop.Resolve(basis) : 0;
        double pRight = cs is not null ? cs.PaddingRight.Resolve(basis) : 0;
        double pBottom = cs is not null ? cs.PaddingBottom.Resolve(basis) : 0;
        double pLeft = cs is not null ? cs.PaddingLeft.Resolve(basis) : 0;
        string? textPreview = hit switch
        {
            TextElement te => te.Content,
            TextNodeElement tne => tne.Text,
            _ => null,
        };
        if (textPreview is { Length: > 60 }) textPreview = textPreview.Substring(0, 60) + "…";

        return new PreviewInspectResult(
            Found: true,
            Tag: hit.Tag,
            Classes: classes,
            ComponentName: compName,
            SourcePath: srcPath,
            X: rect.X,
            Y: rect.Y,
            Width: rect.Width,
            Height: rect.Height,
            Display: cs?.Display.ToString(),
            Background: cs?.BackgroundColor.ToString(),
            Id: hit.Id,
            MarginTop: mTop,
            MarginRight: mRight,
            MarginBottom: mBottom,
            MarginLeft: mLeft,
            PaddingTop: pTop,
            PaddingRight: pRight,
            PaddingBottom: pBottom,
            PaddingLeft: pLeft,
            TextPreview: textPreview,
            TagOccurrenceIndex: tagOccurrenceIndex);
    }

    static int ComputeOwnerTagOccurrenceIndex(Element? root, Element target, Component? owner)
    {
        if (root is null || owner is null || string.IsNullOrEmpty(target.Tag))
            return -1;
        int count = 0;
        bool found = false;
        void Walk(Element current)
        {
            if (found) return;
            if (ReferenceEquals(current, target))
            {
                found = true;
                return;
            }
            if (ReferenceEquals(current.Owner, owner)
                && string.Equals(current.Tag, target.Tag, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
            foreach (Element child in current.Children)
            {
                Walk(child);
                if (found) return;
            }
        }
        Walk(root);
        return found ? count : -1;
    }

    Node ApplyAssemblyPreviewHost(Assembly asm, Node rootNode)
    {
        try
        {
            AwAuiPreviewHostAttribute? attr = asm.GetCustomAttribute<AwAuiPreviewHostAttribute>();
            if (attr is not null && typeof(PreviewHost).IsAssignableFrom(attr.HostType))
            {
                if (Activator.CreateInstance(attr.HostType) is PreviewHost host)
                {
                    host.ConfigureRoot(_host.Root);
                    return host.Wrap(rootNode) ?? rootNode;
                }
            }
        }
        catch (Exception ex)
        {
            _lastUnhandledError = $"PreviewHost error: {ex.Message}";
        }
        return rootNode;
    }

    static Element? FindElement(Element root, Func<Element, bool> predicate)
    {
        if (predicate(root)) return root;
        foreach (Element c in root.Children)
        {
            Element? found = FindElement(c, predicate);
            if (found is not null) return found;
        }
        return null;
    }

    static void CollectElements(Element root, Func<Element, bool> predicate, List<Element> results)
    {
        if (predicate(root)) results.Add(root);
        foreach (Element c in root.Children) CollectElements(c, predicate, results);
    }

    public PreviewFrameOutput ApplyStylePatch(string key, string css, bool isAppSheet = false, string? componentTypeName = null, bool isGlobal = false)
    {
        HotReloadAgentClient.ApplyStylePatch(key, css, isAppSheet, componentTypeName, isGlobal);
        return RenderFrame();
    }

    public PreviewFrameOutput ApplyComponentPatch(
        string targetTypeName,
        string patchId,
        byte[] dllBytes,
        byte[]? pdbBytes,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles)
    {
        Type? resolvedInUserAlc = _userAssembly?.GetType(targetTypeName, throwOnError: false);
        if (resolvedInUserAlc is null && _componentType is not null
            && string.Equals(_componentType.FullName, targetTypeName, StringComparison.Ordinal))
        {
            resolvedInUserAlc = _componentType;
        }

        PatchApplyResult res = HotReloadAgentClient.ApplyComponentPatch(
            targetTypeName, patchId, dllBytes, pdbBytes, scopedCss, globalCss, overrideStyles,
            explicitTargetType: resolvedInUserAlc);
        _lastUnhandledError = null;
        PreviewFrameOutput frame = RenderFrame();
        return res.Ok ? frame : frame with { Error = res.Error };
    }

    public PreviewFrameOutput RenderFrame()
    {
        var sw = Stopwatch.StartNew();
        _platform.RunFrame();
        Bitmap? fb = _window.Framebuffer;
        byte[] png = fb is not null ? PngCodec.Encode(fb) : Array.Empty<byte>();
        PixelRect? dmg = _host.LastDamage;
        string cursor = MapCursorCss(_window.Cursor);

        string? err = _lastUnhandledError;
        _lastUnhandledError = null;
        return new PreviewFrameOutput(
            Width: fb?.Width ?? (int)_window.ClientSize.Width,
            Height: fb?.Height ?? (int)_window.ClientSize.Height,
            Scale: _window.RenderScale,
            PngBytes: png,
            Cursor: cursor,
            FrameMs: sw.ElapsedMilliseconds,
            DamageX: dmg?.X,
            DamageY: dmg?.Y,
            DamageW: dmg?.Width,
            DamageH: dmg?.Height,
            Error: err);
    }

    static List<(PreviewVariantDescriptor Desc, MethodInfo? Factory)> DiscoverVariants(Type componentType)
    {
        var list = new List<(PreviewVariantDescriptor, MethodInfo?)>();

        // 1. Static [AwAuiPreview] factory methods on the component class
        foreach (MethodInfo m in componentType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
        {
            if (m.GetParameters().Length != 0 || !typeof(Node).IsAssignableFrom(m.ReturnType)) continue;
            foreach (AwAuiPreviewAttribute attr in m.GetCustomAttributes<AwAuiPreviewAttribute>())
            {
                string name = string.IsNullOrWhiteSpace(attr.Name) ? m.Name : attr.Name!;
                string id = $"method:{m.Name}:{list.Count}";
                list.Add((new PreviewVariantDescriptor(id, name, attr.Width, attr.Height, attr.Scale, attr.Dark, attr.HighContrast, attr.ReducedMotion), m));
            }
        }

        // 2. Class-level [AwAuiPreview] attributes
        foreach (AwAuiPreviewAttribute attr in componentType.GetCustomAttributes<AwAuiPreviewAttribute>())
        {
            string name = string.IsNullOrWhiteSpace(attr.Name) ? componentType.Name : attr.Name!;
            string id = $"class:{list.Count}";
            list.Add((new PreviewVariantDescriptor(id, name, attr.Width, attr.Height, attr.Scale, attr.Dark, attr.HighContrast, attr.ReducedMotion), null));
        }

        // 3. Default zero-config variant
        if (list.Count == 0)
        {
            list.Add((new PreviewVariantDescriptor("default", componentType.Name, 640, 420, 1.0, false, false, false), null));
        }

        return list;
    }

    static TextEngine CreateTextEngine(bool useTestEngine, out FontCollection? fontCollection)
    {
        fontCollection = null;
        if (useTestEngine) return new TestTextEngine();
        try
        {
            var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
            fontCollection = fonts;
            RegisterFontsInCollection(fonts, Path.Combine(AppContext.BaseDirectory, "Fonts"));
            return new DefaultTextEngine(fonts);
        }
        catch
        {
            return new TestTextEngine();
        }
    }

    void RegisterFontsFromDirectory(string dir)
    {
        if (_fontCollection is not null)
            RegisterFontsInCollection(_fontCollection, dir);
    }

    static void RegisterFontsInCollection(FontCollection fonts, string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        foreach (string fontFile in Directory.EnumerateFiles(dir, "*.ttf", SearchOption.AllDirectories))
        {
            try { fonts.RegisterFile(fontFile); } catch { }
        }
        foreach (string fontFile in Directory.EnumerateFiles(dir, "*.otf", SearchOption.AllDirectories))
        {
            try { fonts.RegisterFile(fontFile); } catch { }
        }
    }

    static object? ConvertPropValue(Type targetType, string? raw)
    {
        Type? nullableUnderlying = Nullable.GetUnderlyingType(targetType);
        if (nullableUnderlying is not null)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            targetType = nullableUnderlying;
        }
        if (targetType == typeof(string)) return raw ?? string.Empty;
        if (targetType == typeof(bool)) return bool.TryParse(raw, out bool b) && b;
        if (targetType == typeof(int)) return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : 0;
        if (targetType == typeof(long)) return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l) ? l : 0L;
        if (targetType == typeof(float)) return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f;
        if (targetType == typeof(double)) return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0;
        if (targetType == typeof(decimal)) return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal dec) ? dec : 0m;
        if (targetType.IsEnum && !string.IsNullOrEmpty(raw))
        {
            try { return Enum.Parse(targetType, raw, ignoreCase: true); } catch { }
        }
        return null;
    }

    static string MapCursorCss(CursorShape shape) => shape switch
    {
        CursorShape.Hand => "pointer",
        CursorShape.IBeam => "text",
        CursorShape.Crosshair => "crosshair",
        CursorShape.ResizeVertical => "ns-resize",
        CursorShape.ResizeNwse => "nwse-resize",
        CursorShape.ResizeNesw => "nesw-resize",
        CursorShape.ResizeHorizontal => "ew-resize",
        CursorShape.NotAllowed => "not-allowed",
        CursorShape.Wait => "wait",
        CursorShape.None => "none",
        CursorShape.Move => "move",
        _ => "default",
    };

    static PhysicalKey MapPhysicalKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return PhysicalKey.Unknown;
        if (key.Length == 1)
        {
            char c = key[0];
            if (c is >= 'a' and <= 'z') return (PhysicalKey)((int)PhysicalKey.KeyA + (c - 'a'));
            if (c is >= 'A' and <= 'Z') return (PhysicalKey)((int)PhysicalKey.KeyA + (c - 'A'));
            if (c is >= '0' and <= '9') return (PhysicalKey)((int)PhysicalKey.Digit0 + (c - '0'));
            return c switch
            {
                ' ' => PhysicalKey.Space,
                '-' or '_' => PhysicalKey.Minus,
                '=' or '+' => PhysicalKey.Equal,
                '[' or '{' => PhysicalKey.BracketLeft,
                ']' or '}' => PhysicalKey.BracketRight,
                '\\' or '|' => PhysicalKey.Backslash,
                ';' or ':' => PhysicalKey.Semicolon,
                '\'' or '"' => PhysicalKey.Quote,
                '`' or '~' => PhysicalKey.Backquote,
                ',' or '<' => PhysicalKey.Comma,
                '.' or '>' => PhysicalKey.Period,
                '/' or '?' => PhysicalKey.Slash,
                _ => PhysicalKey.Unknown,
            };
        }

        return key switch
        {
            "Enter" or "Return" => PhysicalKey.Enter,
            "Backspace" or "Back" => PhysicalKey.Backspace,
            "Tab" => PhysicalKey.Tab,
            "Escape" => PhysicalKey.Escape,
            "Space" => PhysicalKey.Space,
            "ArrowLeft" or "Left" => PhysicalKey.ArrowLeft,
            "ArrowRight" or "Right" => PhysicalKey.ArrowRight,
            "ArrowUp" or "Up" => PhysicalKey.ArrowUp,
            "ArrowDown" or "Down" => PhysicalKey.ArrowDown,
            "Delete" => PhysicalKey.Delete,
            "Insert" => PhysicalKey.Insert,
            "Home" => PhysicalKey.Home,
            "End" => PhysicalKey.End,
            "PageUp" or "Prior" => PhysicalKey.PageUp,
            "PageDown" or "Next" => PhysicalKey.PageDown,
            "Shift" or "ShiftLeft" => PhysicalKey.ShiftLeft,
            "ShiftRight" => PhysicalKey.ShiftRight,
            "Control" or "ControlLeft" => PhysicalKey.ControlLeft,
            "ControlRight" => PhysicalKey.ControlRight,
            "Alt" or "AltLeft" => PhysicalKey.AltLeft,
            "AltRight" => PhysicalKey.AltRight,
            "Meta" or "MetaLeft" => PhysicalKey.MetaLeft,
            "MetaRight" => PhysicalKey.MetaRight,
            "F1" => PhysicalKey.F1,
            "F2" => PhysicalKey.F2,
            "F3" => PhysicalKey.F3,
            "F4" => PhysicalKey.F4,
            "F5" => PhysicalKey.F5,
            "F6" => PhysicalKey.F6,
            "F7" => PhysicalKey.F7,
            "F8" => PhysicalKey.F8,
            "F9" => PhysicalKey.F9,
            "F10" => PhysicalKey.F10,
            "F11" => PhysicalKey.F11,
            "F12" => PhysicalKey.F12,
            _ => PhysicalKey.Unknown,
        };
    }

    static Type[] SafeGetTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException rtle) { return rtle.Types.Where(t => t is not null).ToArray()!; }
    }

    static void InitializeUserAssemblyThemes(Assembly userAssembly, CollectibleUserAssemblyContext alc)
    {
        try
        {
            // 1. If the user project references AwAUI.Shadcn, automatically register ShadcnTheme tokens & layers.
            foreach (AssemblyName refName in userAssembly.GetReferencedAssemblies())
            {
                if (string.Equals(refName.Name, "AwAUI.Shadcn", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Assembly shadcnAsm = alc.LoadFromAssemblyName(refName);
                        Type? themeType = shadcnAsm.GetType("AwAUI.Shadcn.ShadcnTheme", throwOnError: false);
                        themeType?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)?.Invoke(null, null);
                    }
                    catch { }
                    break;
                }
            }

            // 2. If the user assembly defines an AwAUI.UI.Application subclass (e.g. ShadcnGalleryApp),
            //    run its Initialize() hook so project-wide themes and global stylesheets are registered.
            Type[] types;
            try { types = userAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException rtle) { types = rtle.Types.Where(t => t is not null).ToArray()!; }

            foreach (Type t in types)
            {
                if (t.IsAbstract || !typeof(Application).IsAssignableFrom(t))
                    continue;
                ConstructorInfo? ctor = t.GetConstructor(Type.EmptyTypes);
                if (ctor is null) continue;
                try
                {
                    if (ctor.Invoke(null) is Application app)
                        app.Initialize();
                }
                catch { }
                break;
            }
        }
        catch { }
    }

    void UnloadUserAssembly()
    {
        try { _host.Mount(new Div()); } catch { }
        if (_userAssembly is not null)
        {
            foreach (Type t in SafeGetTypes(_userAssembly))
                HotReloadRegistry.RemoveOverride(t);
            HotReloadAgentClient.UnloadPatchesForAssembly(_userAssembly);
        }
        _mountedComponent = null;
        _componentType = null;
        _userAssembly = null;
        _loadedAssemblyPath = null;
        _loadedAssemblyTicks = 0;
        _loadedAssemblyLength = 0;
        if (_userAlc is not null)
        {
            try { _userAlc.Unload(); } catch { }
            _userAlc = null;
        }
    }

    public void Dispose()
    {
        UnloadUserAssembly();
        try { _host.Dispose(); } catch { }
        try { _renderer.Dispose(); } catch { }
        try { _window.Dispose(); } catch { }
    }

    sealed class CollectibleUserAssemblyContext : AssemblyLoadContext
    {
        readonly AssemblyDependencyResolver? _resolver;
        readonly string? _probeDirectory;
        readonly Dictionary<string, string>? _referencePaths;

        public CollectibleUserAssemblyContext(string assemblyPath, IReadOnlyList<string>? referencePaths = null)
            : base($"AwAUI.PreviewUser.{Path.GetFileNameWithoutExtension(assemblyPath)}", isCollectible: true)
        {
            _probeDirectory = Path.GetDirectoryName(assemblyPath);
            _resolver = File.Exists(assemblyPath) ? new AssemblyDependencyResolver(assemblyPath) : null;
            if (referencePaths is { Count: > 0 })
            {
                _referencePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string p in referencePaths)
                {
                    if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                    if (IsReferenceAssemblyPath(p)) continue;
                    string simpleName = Path.GetFileNameWithoutExtension(p);
                    if (!string.IsNullOrEmpty(simpleName) && !_referencePaths.ContainsKey(simpleName))
                        _referencePaths[simpleName] = p;
                }
            }
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // 1. Share AwAUI core assemblies with the worker's Default ALC so UIHost & Component types match
            if (assemblyName.Name is not null && assemblyName.Name.StartsWith("AwAUI.", StringComparison.Ordinal))
            {
                if (TryLoadFromDefault(assemblyName) is Assembly awauiDefault)
                    return awauiDefault;
            }

            // 2. Prefer runtime implementation assemblies from .deps.json or the target output directory
            string? resolvedPath = _resolver?.ResolveAssemblyToPath(assemblyName);
            if (resolvedPath is null && !string.IsNullOrEmpty(_probeDirectory) && !string.IsNullOrEmpty(assemblyName.Name))
            {
                string candidate = Path.Combine(_probeDirectory!, assemblyName.Name + ".dll");
                if (File.Exists(candidate)) resolvedPath = candidate;
            }
            if (resolvedPath is not null && File.Exists(resolvedPath) && !IsReferenceAssemblyPath(resolvedPath))
            {
                if (TryLoadImplementationFromPath(resolvedPath) is Assembly localAsm)
                    return localAsm;
            }

            // 3. Defer BCL / shared-framework assemblies (e.g. System.Runtime) to the Default ALC
            //    BEFORE consulting fallback MSBuild referencePaths, which may include ref/ assemblies.
            if (TryLoadFromDefault(assemblyName) is Assembly frameworkAsm)
                return frameworkAsm;

            // 4. Fallback to MSBuild runtime reference paths (e.g. NuGet/project refs in unbuilt standalone mode)
            if (_referencePaths is not null
                && !string.IsNullOrEmpty(assemblyName.Name)
                && _referencePaths.TryGetValue(assemblyName.Name!, out string? refPath)
                && !string.IsNullOrEmpty(refPath)
                && File.Exists(refPath))
            {
                if (TryLoadImplementationFromPath(refPath) is Assembly refAsm)
                    return refAsm;
            }

            return null;
        }

        static Assembly? TryLoadFromDefault(AssemblyName assemblyName)
        {
            if (string.IsNullOrEmpty(assemblyName.Name))
                return null;

            foreach (Assembly loaded in Default.Assemblies)
            {
                if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            }

            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch
            {
                return null;
            }
        }

        Assembly? TryLoadImplementationFromPath(string path)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (IsReferenceAssemblyImage(bytes))
                    return null;
                using var ms = new MemoryStream(bytes, writable: false);
                return LoadFromStream(ms);
            }
            catch (BadImageFormatException)
            {
                return null;
            }
        }

        internal static bool IsReferenceAssemblyPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string normalized = path.Replace('\\', '/');
            if (normalized.Contains("/ref/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("/refint/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains(".Ref/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        internal static bool IsReferenceAssemblyImage(byte[] peBytes)
        {
            try
            {
                using var ms = new MemoryStream(peBytes, writable: false);
                using var peReader = new PEReader(ms);
                if (!peReader.HasMetadata) return false;
                MetadataReader mr = peReader.GetMetadataReader();
                foreach (CustomAttributeHandle handle in mr.GetAssemblyDefinition().GetCustomAttributes())
                {
                    CustomAttribute attr = mr.GetCustomAttribute(handle);
                    string? typeName = null;
                    string? ns = null;
                    if (attr.Constructor.Kind == HandleKind.MemberReference)
                    {
                        MemberReference memberRef = mr.GetMemberReference((MemberReferenceHandle)attr.Constructor);
                        if (memberRef.Parent.Kind == HandleKind.TypeReference)
                        {
                            TypeReference tr = mr.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                            typeName = mr.GetString(tr.Name);
                            ns = mr.GetString(tr.Namespace);
                        }
                    }
                    else if (attr.Constructor.Kind == HandleKind.MethodDefinition)
                    {
                        MethodDefinition md = mr.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor);
                        TypeDefinition td = mr.GetTypeDefinition(md.GetDeclaringType());
                        typeName = mr.GetString(td.Name);
                        ns = mr.GetString(td.Namespace);
                    }
                    if (string.Equals(typeName, "ReferenceAssemblyAttribute", StringComparison.Ordinal)
                        && string.Equals(ns, "System.Runtime.CompilerServices", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        }
    }
}
