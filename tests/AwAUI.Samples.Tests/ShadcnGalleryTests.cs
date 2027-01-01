using AwAUI.Platform;
using AwAUI.UI;
using ShadcnGallery;

namespace AwAUI.Samples.Tests;

[Collection("Application")]
public class ShadcnGalleryTests
{
    public static IEnumerable<object[]> Previews =>
        GalleryCatalog.Pages.Where(page => page.RelatedPage is not null).Select(page => new object[] { page.Id });

    [Fact]
    public void Every_link_resolves_to_a_unique_page_with_embedded_source()
    {
        var pages = GalleryCatalog.Pages.ToDictionary(page => page.Id);
        var links = GalleryCatalog.SidebarGroups.SelectMany(group => group.Items).ToArray();
        Assert.Equal(pages.Count, links.Count(link => !link.IsExternal));
        Assert.Equal(links.Length, links.DistinctBy(link => link.Key).Count());
        Assert.Equal(links.Length, links.DistinctBy(link => link.PageId).Count());
        foreach (var link in links)
        {
            if (link.IsExternal)
            {
                Assert.StartsWith("/docs/", link.PageId);
                Assert.DoesNotContain("..", link.PageId);
                continue;
            }
            var page = pages[link.PageId];
            Assert.Equal(page.Sections.Count, page.Sections.Distinct().Count());
            if (page.RelatedPage is { } related)
            {
                Assert.True(pages.ContainsKey(related));
                Assert.Equal(link.Label, page.Title);
            }
            foreach (var variant in page.Variants)
            {
                Assert.Contains(variant.Title, page.Sections);
                Assert.DoesNotContain("Source resource not found", GalleryCatalog.ReadSource(variant.SourceFile));
            }
            string source = GalleryCatalog.ReadSource(page.SourceFile);
            Assert.False(string.IsNullOrWhiteSpace(source));
            Assert.DoesNotContain("Source resource not found", source);
        }
    }

    [Fact]
    public void Copy_page_includes_the_main_example_and_the_variant_sources()
    {
        var page = GalleryCatalog.Components.Single(p => p.Id == "dropdown-menu");
        var markdown = page.Markdown();
        Assert.StartsWith("# Dropdown Menu", markdown);
        Assert.Contains("https://ui.shadcn.com/docs/components/radix/dropdown-menu", markdown);
        Assert.Contains("dotnet add package AwAUI.Shadcn", markdown);
        Assert.Contains("## Usage", markdown);
        Assert.Contains(page.Composition!, markdown);
        Assert.Contains(GalleryCatalog.ReadSource(page.SourceFile), markdown);
        foreach (var example in page.Variants)
            Assert.Contains(GalleryCatalog.ReadSource(example.SourceFile), markdown);
    }

    [Fact]
    public async Task Copy_page_and_official_links_use_the_selected_component()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("button"));
        app.Click(app.ById("sg-copy-page"));
        Assert.Equal(GalleryCatalog.Components.Single(p => p.Id == "button").Markdown(),
            await app.Platform.HeadlessClipboard.GetTextAsync());
        app.Click(app.Find(e => e.GetAttribute("aria-label") == "Base UI on ui.shadcn.com"));
        Assert.Equal("https://ui.shadcn.com/docs/components/base/button",
            Assert.Single(app.Platform.HeadlessLauncher.LaunchUriCalls).AbsoluteUri);
        Assert.Equal("Button", app.ById("sg-page-title").TextContent);
    }

    [Fact]
    public void Page_actions_do_not_open_the_preview_menu()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("dropdown-menu"));
        app.Click(app.ById("sg-copy-options"));
        app.Advance(250);
        Assert.True(app.HasText("Copy as Markdown"));
        Assert.True(app.HasText("Copy .awaui source"));
        Assert.True(app.HasText("Copy official link"));
        Assert.False(app.HasText("My Account"));
        app.Key(PhysicalKey.Escape);
        app.Advance(250);
        Assert.Null(app.TryFind(e => e.GetAttribute("data-slot") == "dropdown-menu-content" && e.IsVisible));
    }

    [Fact]
    public void Sonner_action_undoes_the_example_and_dismisses_the_original()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("sonner"));
        app.Click(app.ById("sg-sonner-show"));
        app.Advance(250);
        Assert.True(app.HasText("Event has been created"));
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "sonner-action" && e.TextContent.Trim() == "Undo"));
        app.Advance(600);
        Assert.True(app.HasText("Event creation undone"));
        Assert.False(app.HasText("Event has been created"));
    }

    [Theory]
    [InlineData("alert-dialog", 224)]
    [InlineData("dropdown-menu", 288)]
    [InlineData("accordion", 300)]
    [InlineData("navigation-menu", 384)]
    public void Preview_frame_uses_the_example_height(string id, int expected)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp(id), width: 1240);
        var frame = app.ById("sg-preview").GetBoundingClientRect();
        Assert.Equal(638, frame.Width);
        Assert.Equal(expected, frame.Height);
    }

    [Theory]
    [MemberData(nameof(Previews))]
    public void Component_preview_renders_its_own_page(string id)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp(id));
        var page = GalleryCatalog.Pages.Single(p => p.Id == id);
        Assert.Equal(page.Title, app.ById("sg-page-title").TextContent);
        var preview = app.ById("sg-preview");
        Assert.NotEmpty(preview.ElementChildren);
        Assert.True(preview.GetBoundingClientRect().Height >= 160);
        foreach (var variant in page.Variants)
        {
            var panel = app.ById("sg-preview-" + Path.GetFileNameWithoutExtension(variant.SourceFile));
            Assert.NotEmpty(panel.ElementChildren);
            Assert.True(panel.GetBoundingClientRect().Height >= 160, variant.Title);
        }
        var images = app.All(e => e is ImageElement { Source: not null }).Cast<ImageElement>().ToArray();
        if (images.Length != 0)
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (images.Any(image => image.LoadState == ImageLoadState.Loading) &&
                   timeout.Elapsed < TimeSpan.FromSeconds(5)) app.Settle();
            Assert.All(images, image => Assert.Equal(ImageLoadState.Ready, image.LoadState));
        }
        app.AssertHealthyFrame("ShadcnGallery/" + id);
    }

    [Fact]
    public void Attachment_preview_and_remove_are_independent_actions()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("attachment"));
        app.Click(app.ById("preview-workspace"));
        app.Advance(300);
        Assert.NotNull(app.Find(e => e.GetAttribute("data-slot") == "dialog-content" && e.IsVisible));
        app.Key(PhysicalKey.Escape);
        app.Advance(300);
        app.Click(app.ById("remove-workspace"));
        app.Advance(300);
        Assert.Null(app.TryFind(e => e.GetAttribute("data-slot") == "dialog-content" && e.IsVisible));
        Assert.Null(app.TryFind(e => e.Id == "preview-workspace"));
        Assert.NotNull(app.ById("preview-office-reference"));
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "button" && e.TextContent.Trim() == "Restore"));
        Assert.NotNull(app.ById("preview-workspace"));
    }

    [Fact]
    public void Checkbox_table_header_tracks_mixed_checked_and_unchecked_rows()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("checkbox"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == "Table"));
        app.Advance(500);
        var header = app.ById("people-select-all");
        Assert.Equal("mixed", header.GetAttribute("aria-checked"));
        app.Click(header);
        for (int row = 1; row <= 4; row++)
            Assert.Equal("true", app.ById($"people-{row}").GetAttribute("aria-checked"));
        app.Click(app.ById("people-2"));
        Assert.Equal("mixed", header.GetAttribute("aria-checked"));
        app.Click(header);
        app.Click(header);
        for (int row = 1; row <= 4; row++)
            Assert.Equal("false", app.ById($"people-{row}").GetAttribute("aria-checked"));
    }

    [Fact]
    public async Task Payment_actions_follow_the_sorted_row_and_selection_uses_the_filtered_results()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("data-table"));
        app.Click(app.ById("payment-sort"));
        var first = app.ById("payment-menu-3u1reuv4");
        Assert.True(first.GetBoundingClientRect().Y < app.ById("payment-menu-m5gr84i9").GetBoundingClientRect().Y);
        app.Click(first);
        app.Advance(250);
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-item"
            && e.TextContent.Trim() == "Copy payment ID"));
        app.Advance(250);
        Assert.Equal("3u1reuv4", await app.Platform.HeadlessClipboard.GetTextAsync());
        app.Click(app.ById("payment-filter"));
        app.Type("abe45");
        app.Click(app.ById("payment-select-all"));
        Assert.True(app.HasText("1 of 1 row(s) selected."));
        Assert.Equal("true", app.ById("payment-select-3u1reuv4").GetAttribute("aria-checked"));
        app.Click(app.ById("payment-columns"));
        app.Advance(250);
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-checkbox-item"
            && e.TextContent.Trim() == "Amount"));
        app.Advance(250);
        var row = app.All(e => e.GetAttribute("data-slot") == "table-row"
            && e.TextContent.Contains("abe45@example.com")).First();
        Assert.DoesNotContain("$242.00", row.TextContent);
        app.Click(app.ById("payment-menu-3u1reuv4"));
        app.Advance(250);
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-item"
            && e.TextContent.Trim() == "View payment details"));
        app.Advance(250);
        var dialog = app.Find(e => e.GetAttribute("data-slot") == "dialog-content" && e.IsVisible);
        Assert.Contains("abe45@example.com", dialog.TextContent);
        Assert.Contains("$242.00", dialog.TextContent);
        Assert.Contains("3u1reuv4", dialog.TextContent);
    }

    [Fact]
    public void Outline_reveals_the_last_section_and_resets_on_navigation()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("code-block"), height: 640);
        var body = app.ById("sg-body").ScrollController;
        var outline = app.Find(e => e.HasClass("sg-toc"));
        Assert.True(outline.ScrollController.MaxOffset.Y > 0);
        body.JumpTo(0, body.MaxOffset.Y);
        app.Settle();
        app.Advance(450);
        var end = app.Find(e => e.GetAttribute("aria-current") == "location");
        Assert.Equal("API Reference", end.TextContent.Trim());
        Assert.True(end.GetBoundingClientRect().Bottom <= outline.GetBoundingClientRect().Bottom + 1);
        Assert.True(outline.ScrollController.Offset.Y > 0);
        app.Click(app.ById("sg-nav-comp-checkbox"));
        app.Advance(450);
        Assert.Equal(0, outline.ScrollController.Offset.Y);
        Assert.Equal(0, body.Offset.Y);
        Assert.Equal("Installation", app.Find(e => e.GetAttribute("aria-current") == "location").TextContent.Trim());
        app.Click(app.Find(e => e.GetAttribute("data-heading") == "API Reference"));
        app.Advance(450);
        Assert.Equal("API Reference", app.Find(e => e.GetAttribute("aria-current") == "location").TextContent.Trim());
    }

    [Theory]
    [InlineData("Jumping to Messages", "thread-jump", "thread-commands")]
    [InlineData("Tracking the Reader's Position", "thread-outline", "thread-tracking")]
    public void Transcript_menus_jump_from_latest_to_first_turn(string heading, string trigger, string viewport)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("message-scroller"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == heading));
        app.Advance(500);
        var scroll = app.ById(viewport).ScrollController;
        Assert.True(scroll.MaxOffset.Y > 0);
        Assert.InRange(scroll.MaxOffset.Y - scroll.Offset.Y, 0, 1);
        app.Click(app.ById(trigger));
        app.Advance(250);
        Assert.Equal(4, app.All(e => e.GetAttribute("data-slot") == "dropdown-menu-item" && e.IsVisible).Count);
        app.Key(PhysicalKey.Enter);
        app.Advance(700);
        Assert.InRange(scroll.Offset.Y, 0, 5);
    }

    [Fact]
    public void Loading_previous_messages_preserves_the_visible_turn()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("message-scroller"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == "Loading Earlier Messages"));
        app.Advance(500);
        var viewport = app.ById("thread-history");
        var messages = viewport.ElementChildren[0];
        Assert.Equal(4, messages.ElementChildren.Count);
        var original = messages.ElementChildren[0];
        var y = original.GetBoundingClientRect().Y;
        app.Click(app.ById("thread-load-history"));
        app.Advance(250);
        Assert.Equal(10, messages.ElementChildren.Count);
        Assert.Same(original, messages.ElementChildren[6]);
        Assert.InRange(Math.Abs(original.GetBoundingClientRect().Y - y), 0, 1);
        Assert.True(viewport.ScrollController.Offset.Y > 0);
        Assert.Equal("History Loaded", app.ById("thread-load-history").TextContent.Trim());
    }

    [Theory]
    [InlineData(981)]
    [InlineData(1024)]
    [InlineData(1121)]
    [InlineData(1181)]
    [InlineData(1280)]
    public void Desktop_navigation_does_not_overlap_or_clip_header_actions(int width)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("button"), width: width);
        var links = app.All(e => e.HasClass("sg-top-link"));
        var search = app.ById("sg-search-trigger").GetBoundingClientRect();
        var theme = app.ById("sg-theme-toggle").GetBoundingClientRect();
        Assert.True(search.Width > 0 && theme.X + theme.Width <= width, $"Search {search}, theme {theme}");
        foreach (var link in links)
        {
            var rect = link.GetBoundingClientRect();
            Assert.True(rect.Right <= search.X, $"{link.TextContent} at {rect}, search {search}");
        }
    }

    static bool Within(Element element, Element container)
    {
        for (var parent = element.Parent; parent != null; parent = parent.Parent)
            if (parent == container) return true;
        return false;
    }

    [Fact]
    public void Verification_form_distributes_digits_and_clears_them_on_resend_and_verify()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("input-otp"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == "Form"));
        app.Advance(500);
        var group = app.ById("otp-verification");
        var slots = app.All(e => e.GetAttribute("data-slot") == "input-otp-slot"
            && Within(e, group)).OfType<InputElement>().ToList();
        Assert.Equal(6, slots.Count);
        foreach (var button in new[] { "otp-resend", "otp-verify" })
        {
            app.Click(slots[0]);
            app.Type("123456");
            Assert.Equal("123456", string.Concat(slots.Select(slot => slot.Value)));
            app.Click(app.ById(button));
            Assert.All(slots, slot => Assert.Empty(slot.Value));
        }
    }

    [Theory]
    [InlineData("Start Line", 995)]
    [InlineData("RTL", 1)]
    public void Code_examples_have_the_expected_first_line_number(string section, int first)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("code-block"));
        var heading = app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == section);
        app.Click(heading);
        app.Advance(500);
        var panel = app.ById("sg-preview-DemoCodeBlock" + (section == "RTL" ? "Rtl" : "StartLine"));
        var lines = app.All(e => e.GetAttribute("data-slot") == "code-block-line-number"
            && Within(e, panel));
        Assert.NotEmpty(lines);
        for (int i = 0; i < lines.Count; i++)
            Assert.Equal((first + i).ToString(System.Globalization.CultureInfo.InvariantCulture), lines[i].TextContent);
    }

    [Fact]
    public void Bubble_error_details_open_from_the_info_button_and_close_on_escape()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("bubble"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == "Popover"));
        app.Advance(500);
        var info = app.ById("bubble-error-details");
        Assert.Equal("false", info.GetAttribute("aria-expanded"));
        app.Click(info);
        app.Advance(300);
        Assert.Equal("true", info.GetAttribute("aria-expanded"));
        Assert.True(app.HasText("Command failed with exit code 1"));
        app.Key(PhysicalKey.Escape);
        app.Advance(300);
        Assert.Equal("false", info.GetAttribute("aria-expanded"));
    }

    [Fact]
    public void Lint_example_starts_wrapped_and_can_switch_back()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("code-block"));
        app.Click(app.Find(e => e.HasClass("sg-toc-btn") && e.TextContent.Trim() == "Actions"));
        app.Advance(500);
        var button = app.ById("lint-toggle-wrap");
        var lines = app.Find(e => e.GetAttribute("data-slot") == "code-block-lines"
            && e.TextContent.Contains("$ pnpm lint"));
        Assert.True(lines.HasClass("whitespace-pre-wrap"));
        app.Click(button);
        Assert.True(lines.HasClass("whitespace-pre"));
        app.Click(button);
        Assert.True(lines.HasClass("whitespace-pre-wrap"));
    }

    [Fact]
    public void Code_block_wrap_control_changes_the_preview_in_place()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("code-block"));
        var toggle = app.ById("code-toggle-wrap");
        Assert.Equal("false", toggle.GetAttribute("aria-pressed"));
        var lines = app.All(e => e.GetAttribute("data-slot") == "code-block-lines")[0];
        Assert.True(lines.HasClass("whitespace-pre"));
        app.Click(toggle);
        Assert.Equal("true", toggle.GetAttribute("aria-pressed"));
        Assert.True(lines.HasClass("whitespace-pre-wrap"));
    }

    [Fact]
    public void Directory_and_pager_follow_component_order()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("components"));
        app.Click(app.ById("sg-index-accordion"));
        Assert.Equal("Accordion", app.ById("sg-page-title").TextContent);
        Assert.Equal("page", app.ById("sg-nav-comp-accordion").GetAttribute("aria-current"));
        app.Click(app.ById("sg-next"));
        Assert.Equal("Alert", app.ById("sg-page-title").TextContent);
        app.Click(app.ById("sg-previous"));
        Assert.Equal("Accordion", app.ById("sg-page-title").TextContent);
    }

    [Theory]
    [InlineData(360)]
    [InlineData(430)]
    public void Narrow_viewport_opens_navigation_sheet_and_selects_a_component(int width)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("components"), width: width, height: 780);
        foreach (var id in new[] { "sg-mobile-trigger", "sg-search-trigger", "sg-theme-toggle" })
        {
            var rect = app.ById(id).GetBoundingClientRect();
            Assert.True(rect.Width > 0 && rect.X >= 0 && rect.X + rect.Width <= width, $"{id} at {rect}");
        }
        app.Click(app.ById("sg-mobile-trigger"));
        app.Advance(500);
        app.Click(app.ById("sg-mobile-comp-accordion"));
        app.Advance(500);
        Assert.Equal("Accordion", app.ById("sg-page-title").TextContent);
        var preview = app.ById("sg-preview").GetBoundingClientRect();
        Assert.True(preview.X >= 0 && preview.X + preview.Width <= width);
        app.AssertHealthyFrame("ShadcnGallery/narrow");
    }

    [Fact]
    public void Search_filters_the_directory_and_navigates_by_keyboard()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("installation"));
        app.Click(app.ById("sg-search-trigger"));
        app.Advance(300);
        app.Type("dropdown menu");
        app.Advance(200);
        app.Key(PhysicalKey.Enter);
        app.Advance(300);
        Assert.Equal("Dropdown Menu", app.ById("sg-page-title").TextContent);
        Assert.NotNull(app.ById("sg-open-dropdown"));
    }

    [Fact]
    public void Search_prioritizes_exact_chat_over_chain_of_thought_and_chat_replays_locally()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("installation"));
        app.Click(app.ById("sg-search-trigger"));
        app.Advance(300);
        app.Type("Chat");
        app.Key(PhysicalKey.Enter);
        app.Advance(300);
        Assert.Equal("Chat", app.ById("sg-page-title").TextContent);
        app.Click(app.ById("chat-context"));
        app.Advance(200);
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-item"
            && e.TextContent.Trim() == "Web Search"));
        app.Advance(200);
        Assert.Equal("Web Search", app.ById("chat-selected-tool").TextContent.Trim());
        app.Click(app.ById("chat-send"));
        Assert.False(app.HasText("What should we build?"));
        Assert.True(app.HasText("Add a dark mode toggle to the settings page."));
        for (int i = 0; i < 30; i++) app.Advance(100);
        Assert.Contains("The layout already uses next-themes", app.ById("sg-preview").TextContent);
        app.Click(app.ById("chat-reset"));
        Assert.True(app.HasText("What should we build?"));
        Assert.Null(app.TryFind(e => e.Id == "chat-selected-tool"));
        app.AssertHealthyFrame("ShadcnGallery/chat");
    }

    [Fact]
    public void Prompt_input_keeps_model_and_effort_but_clears_local_attachments_after_send()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("ai-prompt-input"));
        var files = app.Platform.HeadlessStorageProvider;
        files.EnqueueOpenFiles(files.CreateFile("photo.png"), files.CreateFile("notes.txt"));
        app.Click(app.ById("prompt-attach"));
        app.Advance(200);
        Assert.Contains("photo.png", app.ById("sg-preview").TextContent);
        Assert.Contains("notes.txt", app.ById("sg-preview").TextContent);
        app.Click(app.Find(e => e.GetAttribute("aria-label") == "Remove photo.png"));
        Assert.DoesNotContain("photo.png", app.ById("sg-preview").TextContent);
        foreach (var (trigger, label) in new[] { ("prompt-model", "Claude Haiku 4.5"), ("prompt-effort", "High") })
        {
            app.Click(app.ById(trigger));
            app.Advance(200);
            app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-radio-item"
                && e.TextContent.Trim() == label));
            app.Advance(200);
            Assert.Contains(label, app.ById(trigger).TextContent);
        }
        app.Click(app.ById("prompt-input"));
        app.Type("Read these notes");
        app.Key(PhysicalKey.Enter);
        app.Advance(200);
        Assert.DoesNotContain("notes.txt", app.ById("sg-preview").TextContent);
        Assert.Contains("Claude Haiku 4.5", app.ById("prompt-model").TextContent);
        Assert.Contains("High", app.ById("prompt-effort").TextContent);
        app.AssertHealthyFrame("ShadcnGallery/prompt-input");
    }

    [Fact]
    public void Checkpoint_restore_and_continue_change_only_the_later_turn()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("ai-checkpoint"));
        app.Click(app.ById("checkpoint-restore"));
        Assert.DoesNotContain("Update the docs", app.ById("sg-preview").TextContent);
        Assert.Contains("Button renamed", app.ById("sg-preview").TextContent);
        app.Click(app.ById("checkpoint-continue"));
        Assert.Contains("Update the docs", app.ById("sg-preview").TextContent);
    }

    [Fact]
    public void Confirmation_reset_allows_a_different_decision()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("ai-confirmation"));
        app.Click(app.ById("allow-toggle"));
        app.Click(app.ById("allow-no"));
        Assert.Contains("unchanged", app.ById("sg-preview").TextContent);
        app.Click(app.ById("allow-toggle"));
        app.Click(app.ById("allow-toggle"));
        app.Click(app.ById("allow-yes"));
        Assert.Contains("simulated build folder is empty", app.ById("sg-preview").TextContent);
    }

    [Fact]
    public void Tool_output_opens_a_sheet_and_resets_the_transcript()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("ai-tool"));
        app.Click(app.Find(e => e.GetAttribute("data-heading") == "Output in a Sheet"));
        app.Advance(600);
        app.Click(app.ById("tool-send"));
        app.Click(app.ById("tool-file"));
        app.Advance(350);
        Assert.Contains("acme-chat", app.Find(e => e.GetAttribute("data-slot") == "sheet-content").TextContent);
        app.Key(PhysicalKey.Escape);
        app.Advance(350);
        app.Click(app.ById("tool-send"));
        Assert.Null(app.TryFind(e => e.Id == "tool-file"));
    }

    [Fact]
    public void Plan_replay_restarts_and_completes_all_steps()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("ai-plan"), height: 1100);
        app.Click(app.ById("ai-replay"));
        Assert.Contains("0 of 4", app.ById("sg-preview").TextContent);
        for (int step = 1; step <= 4; step++)
        {
            app.Advance(650);
            Assert.Contains($"{step} of 4", app.ById("sg-preview").TextContent);
        }
        for (int i = 0; i < 15; i++) app.Advance(80);
        Assert.NotNull(app.ById("ai-replay"));
        app.AssertHealthyFrame("ShadcnGallery/plan");
    }

    [Fact]
    public void View_code_preserves_preview_state_and_resets_on_navigation()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("switch", dark: true));
        var control = app.ById("airplane-mode");
        app.Click(control);
        Assert.Equal("true", control.GetAttribute("aria-checked"));
        app.Click(app.ById("sg-code-tab"));
        Assert.NotNull(app.ById("sg-source-panel"));
        app.Click(app.ById("sg-preview-tab"));
        Assert.Equal("true", app.ById("airplane-mode").GetAttribute("aria-checked"));
        app.Click(app.ById("sg-code-tab"));
        app.Click(app.ById("sg-next"));
        Assert.Null(app.TryFind(e => e.Id == "sg-source-panel"));
        Assert.Equal("Table", app.ById("sg-page-title").TextContent);
    }

    [Fact]
    public void Dropdown_opens_submenu_and_escape_returns_to_parent()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("dropdown-menu"));
        app.Click(app.ById("sg-open-dropdown"));
        app.Advance(250);
        Assert.True(app.HasText("My Account"));
        Assert.Equal("true", app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-item"
            && e.TextContent.Trim() == "API").GetAttribute("aria-disabled"));
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-sub-trigger"));
        app.Advance(250);
        Assert.True(app.HasText("Email"));
        app.Key(PhysicalKey.Escape);
        app.Advance(250);
        Assert.Null(app.TryFind(e => e.GetAttribute("data-slot") == "dropdown-menu-sub-content" && e.IsVisible));
        Assert.True(app.HasText("My Account"));
    }

    [Fact]
    public void Context_menu_keeps_the_bookmark_choice()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("context-menu"));
        var trigger = app.All(e => e.GetAttribute("data-slot") == "context-menu-trigger").First();
        void Open()
        {
            app.Click(trigger, PointerButtons.Right);
            app.Advance(250);
        }
        Open();
        var bookmarks = app.Find(e => e.GetAttribute("data-slot") == "context-menu-checkbox-item"
            && e.TextContent.Trim() == "Show Bookmarks");
        Assert.Equal("true", bookmarks.GetAttribute("aria-checked"));
        app.Click(bookmarks);
        app.Advance(250);
        Open();
        Assert.Equal("false", app.Find(e => e.GetAttribute("data-slot") == "context-menu-checkbox-item"
            && e.TextContent.Trim() == "Show Bookmarks").GetAttribute("aria-checked"));
    }

    [Fact]
    public void Menubar_moves_between_menus_and_keeps_the_selected_profile()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("menubar"));
        var buttons = app.All(e => e.GetAttribute("data-slot") == "menubar-trigger");
        app.Click(buttons[0]);
        app.Advance(250);
        Assert.NotNull(app.TryFind(e => e.GetAttribute("data-slot") == "menubar-item"
            && e.TextContent.TrimStart().StartsWith("New Tab", StringComparison.Ordinal)));
        app.Key(PhysicalKey.ArrowRight);
        app.Advance(250);
        Assert.NotNull(app.TryFind(e => e.GetAttribute("data-slot") == "menubar-item"
            && e.TextContent.TrimStart().StartsWith("Undo", StringComparison.Ordinal)));
        app.Key(PhysicalKey.Escape);
        app.Advance(250);
        app.Click(buttons[3]);
        app.Advance(250);
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "menubar-radio-item" && e.TextContent.Trim() == "Andy"));
        app.Advance(250);
        app.Click(buttons[3]);
        app.Advance(250);
        Assert.Equal("true", app.Find(e => e.GetAttribute("data-slot") == "menubar-radio-item"
            && e.TextContent.Trim() == "Andy").GetAttribute("aria-checked"));
    }

    [Fact]
    public void Rtl_demo_opens_a_left_facing_submenu_in_a_ltr_gallery()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("dropdown-menu"));
        app.Click(app.Find(e => e.GetAttribute("class")?.Contains("sg-toc-btn") == true
            && e.TextContent.Trim() == "RTL"));
        app.Advance(500);
        app.Click(app.ById("sg-rtl-menu"));
        app.Advance(250);
        var content = app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-content");
        Assert.Equal("rtl", content.GetAttribute("dir"));
        app.Click(app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-sub-trigger"
            && e.TextContent.Trim() == "الحساب"));
        app.Advance(250);
        var child = app.Find(e => e.GetAttribute("data-slot") == "dropdown-menu-sub-content");
        Assert.True(child.GetBoundingClientRect().X < content.GetBoundingClientRect().X);
    }

    [Theory]
    [InlineData("Checkboxes", "sg-checkbox-menu", "dropdown-menu-checkbox-item", "Panel", "Status Bar", "true")]
    [InlineData("Radio Group", "sg-radio-menu", "dropdown-menu-radio-item", "Top", "Bottom", "false")]
    public void Menu_selection_survives_closing_and_reopening(string heading, string trigger, string slot,
        string item, string previous, string expectedPrevious)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("dropdown-menu"));
        app.Click(app.Find(e => e.GetAttribute("class")?.Contains("sg-toc-btn") == true
            && e.TextContent.Trim() == heading));
        app.Advance(500);
        app.Click(app.ById(trigger));
        app.Advance(250);
        var target = app.Find(e => e.GetAttribute("data-slot") == slot && e.TextContent.Trim() == item);
        Assert.Equal("false", target.GetAttribute("aria-checked"));
        app.Click(target);
        app.Advance(250);
        Assert.Null(app.TryFind(e => e.GetAttribute("data-slot") == slot && e.IsVisible));
        app.Click(app.ById(trigger));
        app.Advance(250);
        Assert.Equal("true", app.Find(e => e.GetAttribute("data-slot") == slot
            && e.TextContent.Trim() == item).GetAttribute("aria-checked"));
        Assert.Equal(expectedPrevious, app.Find(e => e.GetAttribute("data-slot") == slot
            && e.TextContent.Trim() == previous).GetAttribute("aria-checked"));
    }

    [Fact]
    public void File_tree_folders_and_sidebar_sub_items_align_to_the_leading_edge()
    {
        using (var app = new SampleHarness(new ShadcnGalleryApp("ai-file-tree")))
        {
            var trigger = app.Find(e => e.GetAttribute("data-slot") == "collapsible-trigger"
                && e.TextContent.Trim() == "app");
            var triggerBox = trigger.GetBoundingClientRect();
            var chevronBox = trigger.ElementChildren[0].GetBoundingClientRect();
            Assert.True(chevronBox.X - triggerBox.X < 20,
                $"Folder trigger chevron should be left-aligned (dx={chevronBox.X - triggerBox.X})");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("sidebar")))
        {
            var sub = app.Find(e => e.GetAttribute("data-slot") == "sidebar-menu-sub-button");
            var subBox = sub.GetBoundingClientRect();
            var textBox = sub.ElementChildren[0].GetBoundingClientRect();
            Assert.True(textBox.X - subBox.X < 20,
                $"Sidebar sub-button label should be left-aligned (dx={textBox.X - subBox.X})");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("ai-sources")))
        {
            var preview = app.ById("sg-preview");
            app.Click(app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "collapsible-trigger"));
            app.Advance(300);
            var source = app.All(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "source")[0];
            var sourceBox = source.GetBoundingClientRect();
            var iconBox = source.ElementChildren[0].GetBoundingClientRect();
            Assert.True(iconBox.X - sourceBox.X < 24,
                $"Source link content should be left-aligned (dx={iconBox.X - sourceBox.X})");
        }
    }

    [Fact]
    public void Combobox_native_select_and_field_separator_keep_icon_and_divider_geometry()
    {
        using (var app = new SampleHarness(new ShadcnGalleryApp("combobox")))
        {
            var preview = app.ById("sg-preview");
            var wrapper = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "combobox-input-wrapper");
            var input = app.Find(e => wrapper.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "combobox-input");
            var icon = app.Find(e => wrapper.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "combobox-trigger-icon");
            var inputBox = input.GetBoundingClientRect();
            var iconBox = icon.GetBoundingClientRect();
            Assert.InRange(wrapper.GetBoundingClientRect().Width, 198, 202);
            Assert.InRange(inputBox.Width, 198, 202);
            Assert.True(iconBox.X >= inputBox.X && iconBox.Right <= inputBox.Right,
                $"Combobox icon ({iconBox.X}..{iconBox.Right}) must sit inside input ({inputBox.X}..{inputBox.Right})");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("native-select")))
        {
            var preview = app.ById("sg-preview");
            var trigger = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "native-select");
            var icon = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "native-select-icon");
            var valueBox = trigger.ElementChildren[0].GetBoundingClientRect();
            var triggerBox = trigger.GetBoundingClientRect();
            var iconBox = icon.GetBoundingClientRect();
            Assert.True(valueBox.X - triggerBox.X < 20,
                $"NativeSelect value should be left-aligned (dx={valueBox.X - triggerBox.X})");
            Assert.True(valueBox.Right <= iconBox.X,
                $"NativeSelect value ({valueBox.Right}) must not overlap chevron ({iconBox.X})");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("field")))
        {
            var preview = app.ById("sg-preview");
            var host = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "field-separator");
            var line = app.Find(e => host.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "separator");
            var hostBox = host.GetBoundingClientRect();
            var lineBox = line.GetBoundingClientRect();
            Assert.InRange(lineBox.Y - hostBox.Y, hostBox.Height * 0.4f, hostBox.Height * 0.6f);
        }
    }

    [Fact]
    public void Responsive_utilities_survive_multi_stylesheet_tailwind_cascade()
    {
        using (var app = new SampleHarness(new ShadcnGalleryApp("pagination")))
        {
            var preview = app.ById("sg-preview");
            var prevSpan = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("aria-label") == "Go to previous page")
                .ElementChildren.Single(e => string.Equals(e.Tag, "span", StringComparison.OrdinalIgnoreCase));
            var nextSpan = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("aria-label") == "Go to next page")
                .ElementChildren.Single(e => string.Equals(e.Tag, "span", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(AwAUI.Css.Values.CssDisplay.Block, prevSpan.ComputedStyle!.Display);
            Assert.Equal(AwAUI.Css.Values.CssDisplay.Block, nextSpan.ComputedStyle!.Display);
            Assert.True(prevSpan.GetBoundingClientRect().Width > 20, "Previous label should be visible at desktop width");
            Assert.True(nextSpan.GetBoundingClientRect().Width > 20, "Next label should be visible at desktop width");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("empty")))
        {
            var preview = app.ById("sg-preview");
            var empty = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "empty");
            Assert.True(empty.ComputedStyle!.PaddingTop.Resolve(0) >= 44f,
                $"Empty should apply md:p-12 (48px), got {empty.ComputedStyle!.PaddingTop.Resolve(0)}");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("input")))
        {
            var preview = app.ById("sg-preview");
            var input = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "input");
            Assert.InRange(input.ComputedStyle!.FontSize, 13.5f, 14.5f);
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("dialog")))
        {
            var preview = app.ById("sg-preview");
            app.Click(app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "button"));
            app.Advance(300);
            var header = app.Find(e => e.GetAttribute("data-slot") == "dialog-header");
            Assert.Equal(AwAUI.Css.Values.CssTextAlign.Start, header.ComputedStyle!.TextAlign);
        }
    }

    [Fact]
    public void Rtl_sidebar_file_tree_and_datepicker_clear_keep_expected_geometry()
    {
        using (var app = new SampleHarness(new ShadcnGalleryApp("sidebar", rtl: true)))
        {
            var preview = app.ById("sg-preview");
            var container = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "sidebar-container");
            var inset = app.Find(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "sidebar-inset");
            var containerBox = container.GetBoundingClientRect();
            var insetBox = inset.GetBoundingClientRect();
            Assert.True(containerBox.X >= insetBox.Right - 2,
                $"RTL sidebar ({containerBox.X}..{containerBox.Right}) must not overlap inset ({insetBox.X}..{insetBox.Right})");
        }

        using (var app = new SampleHarness(new ShadcnGalleryApp("ai-file-tree", rtl: true)))
        {
            var preview = app.ById("sg-preview");
            var content = app.All(e => preview.IsInclusiveAncestorOf(e)
                && e.GetAttribute("data-slot") == "collapsible-content")[0].ElementChildren[0];
            Assert.True(content.ComputedStyle!.BorderRightWidth > 0, "RTL FileTree indent border should be on the right");
            Assert.Equal(0f, content.ComputedStyle!.BorderLeftWidth);
        }

        using (var app = new SampleHarness(new DatePickerClearTestApp()))
        {
            var wrapper = app.Find(e => e.GetAttribute("data-slot") == "date-picker-trigger-wrapper");
            var trigger = app.Find(e => e.GetAttribute("data-slot") == "date-picker-trigger");
            var clear = app.Find(e => e.GetAttribute("data-slot") == "date-picker-trigger-clear");
            var wrapperBox = wrapper.GetBoundingClientRect();
            var triggerBox = trigger.GetBoundingClientRect();
            var clearBox = clear.GetBoundingClientRect();
            Assert.InRange(wrapperBox.Width, 238, 242);
            Assert.InRange(triggerBox.Width, 238, 242);
            Assert.True(clearBox.X >= triggerBox.X && clearBox.Right <= triggerBox.Right,
                $"DatePicker inline clear ({clearBox.X}..{clearBox.Right}) must sit inside trigger ({triggerBox.X}..{triggerBox.Right})");
        }
    }

    sealed class DatePickerClearTestApp : AwAUI.UI.Application
    {
        public override void Initialize() => AwAUI.Shadcn.ShadcnTheme.Register();

        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is AwAUI.UI.SingleViewApplicationLifetime singleView)
                singleView.MainView = new DatePickerClearView();
        }
    }

    sealed class DatePickerClearView : AwAUI.UI.Component
    {
        protected override AwAUI.UI.Node Build() => new AwAUI.UI.Div
        {
            Class = "p-6",
            Children =
            [
                new AwAUI.Shadcn.DatePicker
                {
                    Class = "w-60",
                    ShowClear = true,
                    DefaultSelectedDate = new DateTime(2026, 6, 15),
                },
            ],
        };
    }
}
