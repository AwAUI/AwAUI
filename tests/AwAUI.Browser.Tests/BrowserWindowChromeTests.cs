using AwAUI.Browser;
using AwAUI.Platform;

namespace AwAUI.Browser.Tests;

/// <summary>
/// 浏览器 / PWA 窗口外观定制纯逻辑测试（<c>color-scheme</c>、<c>theme-color</c> 与 <c>window-controls-overlay</c> 避让区，design/58 D99）。
/// </summary>
public class BrowserWindowChromeTests
{
    [Fact]
    public void Color_scheme_maps_window_theme_to_css_values()
    {
        Assert.Equal("", BrowserWindowChromeLogic.ResolveColorScheme(WindowTheme.System));
        Assert.Equal("light", BrowserWindowChromeLogic.ResolveColorScheme(WindowTheme.Light));
        Assert.Equal("dark", BrowserWindowChromeLogic.ResolveColorScheme(WindowTheme.Dark));
    }

    [Fact]
    public void Theme_color_formats_hex_and_clears_on_null_or_transparent()
    {
        Assert.Null(BrowserWindowChromeLogic.FormatThemeColor(null));
        Assert.Null(BrowserWindowChromeLogic.FormatThemeColor(Color.Transparent));
        Assert.Equal("#000000", BrowserWindowChromeLogic.FormatThemeColor(Color.Black));
        Assert.Equal("#181825", BrowserWindowChromeLogic.FormatThemeColor(Color.Parse("#181825")));
        Assert.Equal("#3b82f6", BrowserWindowChromeLogic.FormatThemeColor(Color.Parse("#3b82f6")));
    }

    [Fact]
    public void Pwa_window_controls_overlay_computes_left_and_right_insets()
    {
        // 桌面 Windows PWA：右侧三键占 138px，标题栏高 32px
        var winPwa = BrowserWindowChromeLogic.ComputePwaTitleBarInsets(
            visible: true, viewportWidth: 1200, rectX: 0, rectY: 0, rectWidth: 1062, rectHeight: 32);
        Assert.Equal(new Thickness(0, 32, 138, 0), winPwa);

        // 桌面 macOS PWA：左侧红绿灯占 78px，标题栏高 28px
        var macPwa = BrowserWindowChromeLogic.ComputePwaTitleBarInsets(
            visible: true, viewportWidth: 1200, rectX: 78, rectY: 0, rectWidth: 1122, rectHeight: 28);
        Assert.Equal(new Thickness(78, 28, 0, 0), macPwa);

        // 普通网页或不可见时归零
        Assert.Equal(Thickness.Zero, BrowserWindowChromeLogic.ComputePwaTitleBarInsets(
            visible: false, viewportWidth: 1200, rectX: 0, rectY: 0, rectWidth: 1062, rectHeight: 32));
    }

    [Fact]
    public void Browser_js_setThemeColor_saves_and_restores_preexisting_meta_content()
    {
        string repoRoot = FindRepoRoot();
        string jsPath = Path.Combine(repoRoot, "src", "Browser", "AwAUI.Browser", "wwwroot", "awaui-browser.js");
        Assert.True(File.Exists(jsPath), $"Missing {jsPath}");

        string script = """
            const { pathToFileURL } = await import('node:url');
            const mod = await import(pathToFileURL(process.argv[1]).href);

            function makeEl(tag, attrs = {}) {
                const map = new Map(Object.entries(attrs));
                return {
                    tagName: tag.toUpperCase(),
                    removed: false,
                    getAttribute(k) { return map.has(k) ? map.get(k) : null; },
                    setAttribute(k, v) { map.set(k, String(v)); },
                    hasAttribute(k) { return map.has(k); },
                    removeAttribute(k) { map.delete(k); },
                    remove() {
                        this.removed = true;
                        const idx = headChildren.indexOf(this);
                        if (idx >= 0) headChildren.splice(idx, 1);
                    },
                };
            }

            const headChildren = [];
            globalThis.document = {
                head: { appendChild(el) { headChildren.push(el); } },
                createElement(tag) { return makeEl(tag); },
                querySelector(sel) {
                    if (sel === 'meta[name="theme-color"][data-awaui="1"]')
                        return headChildren.find(e => e.tagName === 'META' && e.getAttribute('name') === 'theme-color' && e.getAttribute('data-awaui') === '1') || null;
                    if (sel === 'meta[name="theme-color"]')
                        return headChildren.find(e => e.tagName === 'META' && e.getAttribute('name') === 'theme-color') || null;
                    return null;
                },
            };

            // 1. Pre-existing non-AwAUI meta tag: save original once, restore on null
            const existing = makeEl('meta', { name: 'theme-color', content: '#fafafa' });
            headChildren.push(existing);
            mod.setThemeColor('#181825');
            if (existing.getAttribute('content') !== '#181825') throw new Error('override failed');
            if (existing.getAttribute('data-awaui-orig') !== '#fafafa') throw new Error('orig not saved');
            mod.setThemeColor('#3b82f6');
            if (existing.getAttribute('data-awaui-orig') !== '#fafafa') throw new Error('orig overwritten');
            mod.setThemeColor(null);
            if (existing.removed) throw new Error('preexisting meta removed');
            if (existing.getAttribute('content') !== '#fafafa') throw new Error('orig not restored');
            if (existing.hasAttribute('data-awaui-orig')) throw new Error('data-awaui-orig not removed');

            // 2. AwAUI-created meta tag: removed cleanly on null
            headChildren.length = 0;
            mod.setThemeColor('#112233');
            if (headChildren.length !== 1 || headChildren[0].getAttribute('data-awaui') !== '1') throw new Error('created meta missing');
            mod.setThemeColor(null);
            if (headChildren.length !== 0) throw new Error('created meta not removed');
            """;

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "node",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--input-type=module");
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add(jsPath);

        using var proc = System.Diagnostics.Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        Assert.True(proc.ExitCode == 0, $"node failed ({proc.ExitCode}): {stderr}\n{stdout}");
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx"))
                || Directory.Exists(Path.Combine(dir.FullName, "src", "Browser", "AwAUI.Browser")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
