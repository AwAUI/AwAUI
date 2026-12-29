using System;
using System.Collections.Generic;
using AwAUI.UI;
using ShadcnGallery.Examples.Variants;

namespace ShadcnGallery;

public sealed record GalleryVariant(string Title, string SourceFile, Func<Action<string>, Node> Build);

internal static class GalleryVariants
{
    static GalleryVariant Demo<T>(string title) where T : Component, new() =>
        new(title, typeof(T).Name + ".awaui", static _ => new T());

    static GalleryVariant LinkDemo<T>(string title, Func<Action<string>, T> build) where T : Component =>
        new(title, typeof(T).Name + ".awaui", build);

    public static IReadOnlyList<GalleryVariant> For(string id) => id switch
    {
        "ai-reasoning" => [Demo<DemoAiReasoningDuration>("Duration")],
        "ai-plan" => [Demo<DemoAiPlanDetails>("Details")],
        "ai-queue" => [Demo<DemoAiQueueDescriptions>("Descriptions")],
        "ai-stack-trace" => [Demo<DemoAiStackTraceFrames>("Frame Links")],
        "ai-subagent" => [Demo<DemoAiSubagentRunning>("Running"), Demo<DemoAiSubagentDetails>("Details")],
        "ai-terminal" => [Demo<DemoAiTerminalError>("Exit Code")],
        "ai-test-results" => [Demo<DemoAiTestResultsSuites>("Suites")],
        "ai-tool" =>
        [
            Demo<DemoAiToolStates>("States"),
            Demo<DemoAiToolSheet>("Output in a Sheet"),
            Demo<Examples.AiConfirmationPreview>("Approval"),
        ],
        "dropdown-menu" =>
        [
            Demo<DemoDropdownMenuBasic>("Basic"),
            Demo<DemoDropdownMenuSubmenu>("Submenu"),
            Demo<DemoDropdownMenuShortcuts>("Shortcuts"),
            Demo<DemoDropdownMenuIcons>("Icons"),
            Demo<DemoDropdownMenuCheckboxes>("Checkboxes"),
            Demo<DemoDropdownMenuCheckboxesIcons>("Checkboxes Icons"),
            Demo<DemoDropdownMenuRadioGroupDemo>("Radio Group"),
            Demo<DemoDropdownMenuRadioIcons>("Radio Icons"),
            Demo<DemoDropdownMenuDestructive>("Destructive"),
            Demo<DemoDropdownMenuAvatar>("Avatar"),
            Demo<DemoDropdownMenuComplex>("Complex"),
            Demo<DemoDropdownMenuRtl>("RTL"),
        ],
        "context-menu" =>
        [
            Demo<DemoContextMenuBasic>("Basic"),
            Demo<DemoContextMenuSubmenu>("Submenu"),
            Demo<DemoContextMenuShortcuts>("Shortcuts"),
            Demo<DemoContextMenuGroups>("Groups"),
            Demo<DemoContextMenuIcons>("Icons"),
            Demo<DemoContextMenuCheckboxes>("Checkboxes"),
            Demo<DemoContextMenuRadio>("Radio"),
            Demo<DemoContextMenuDestructive>("Destructive"),
            Demo<DemoContextMenuRtl>("RTL"),
        ],
        "menubar" =>
        [
            Demo<DemoMenubarCheckbox>("Checkbox"),
            Demo<DemoMenubarRadio>("Radio"),
            Demo<DemoMenubarSubmenu>("Submenu"),
            Demo<DemoMenubarIcons>("With Icons"),
            Demo<DemoMenubarRtl>("RTL"),
        ],
        "button" =>
        [
            Demo<DemoButtonSize>("Size"),
            Demo<DemoButtonDefault>("Default"),
            Demo<DemoButtonOutline>("Outline"),
            Demo<DemoButtonSecondary>("Secondary"),
            Demo<DemoButtonGhost>("Ghost"),
            Demo<DemoButtonDestructive>("Destructive"),
            Demo<DemoButtonLink>("Link"),
            Demo<DemoButtonIcon>("Icon"),
            Demo<DemoButtonWithIcon>("With Icon"),
            Demo<DemoButtonRounded>("Rounded"),
            Demo<DemoButtonSpinner>("Spinner"),
            Demo<DemoButtonGroup>("Button Group"),
            LinkDemo("As Child", static navigate => new DemoButtonAsChild { Navigate = navigate }),
            Demo<DemoButtonRtl>("RTL"),
        ],
        "button-group" =>
        [
            Demo<DemoButtonGroupOrientation>("Orientation"),
            Demo<DemoButtonGroupSize>("Size"),
            Demo<DemoButtonGroupNested>("Nested"),
            Demo<DemoButtonGroupSeparatorDemo>("Separator"),
            Demo<DemoButtonGroupSplit>("Split"),
            Demo<DemoButtonGroupInput>("Input"),
            Demo<DemoButtonGroupInputGroup>("Input Group"),
            Demo<DemoButtonGroupDropdown>("Dropdown Menu"),
            Demo<DemoButtonGroupSelect>("Select"),
            Demo<DemoButtonGroupPopover>("Popover"),
            Demo<DemoButtonGroupRtl>("RTL"),
        ],
        "badge" =>
        [
            Demo<DemoBadgeVariants>("Variants"),
            Demo<DemoBadgeWithIconLeft>("With Icon"),
            Demo<DemoBadgeWithSpinner>("With Spinner"),
            LinkDemo("Link", static navigate => new DemoBadgeAsLink { Navigate = navigate }),
            Demo<DemoBadgeCustomColors>("Custom Colors"),
            Demo<DemoBadgeRtl>("RTL"),
        ],
        "alert" =>
        [
            Demo<DemoAlertBasic>("Basic"),
            Demo<DemoAlertDestructive>("Destructive"),
            Demo<DemoAlertActionExample>("Action"),
            Demo<DemoAlertColors>("Custom Colors"),
            Demo<DemoAlertRtl>("RTL"),
        ],
        "alert-dialog" =>
        [
            Demo<DemoAlertDialogBasic>("Basic"),
            Demo<DemoAlertDialogSmall>("Small"),
            Demo<DemoAlertDialogWithMedia>("Media"),
            Demo<DemoAlertDialogSmallWithMedia>("Small with Media"),
            Demo<DemoAlertDialogDestructive>("Destructive"),
            Demo<DemoAlertDialogRtl>("RTL"),
        ],
        "accordion" =>
        [
            Demo<DemoAccordionBasic>("Basic"),
            Demo<DemoAccordionMultiple>("Multiple"),
            Demo<DemoAccordionDisabled>("Disabled"),
            Demo<DemoAccordionBorders>("Borders"),
            Demo<DemoAccordionCard>("Card"),
            Demo<DemoAccordionRtl>("RTL"),
        ],
        "select" =>
        [
            Demo<DemoSelectAlignItem>("Align Item With Trigger"),
            Demo<DemoSelectGroups>("Groups"),
            Demo<DemoSelectScrollable>("Scrollable"),
            Demo<DemoSelectDisabled>("Disabled"),
            Demo<DemoSelectInvalid>("Invalid"),
            Demo<DemoSelectRtl>("RTL"),
        ],
        "native-select" =>
        [
            Demo<DemoNativeSelectGroups>("Groups"),
            Demo<DemoNativeSelectDisabled>("Disabled"),
            Demo<DemoNativeSelectInvalid>("Invalid"),
            Demo<DemoNativeSelectRtl>("RTL"),
        ],
        "tabs" =>
        [
            Demo<DemoTabsLine>("Line"),
            Demo<DemoTabsVertical>("Vertical"),
            Demo<DemoTabsDisabled>("Disabled"),
            Demo<DemoTabsIcons>("Icons"),
            Demo<DemoTabsRtl>("RTL"),
        ],
        "input" =>
        [
            Demo<DemoInputBasic>("Basic"),
            Demo<DemoInputField>("Field"),
            Demo<DemoInputFieldgroup>("Field Group"),
            Demo<DemoInputDisabled>("Disabled"),
            Demo<DemoInputInvalid>("Invalid"),
            Demo<DemoInputFile>("File"),
            Demo<DemoInputInline>("Inline"),
            Demo<DemoInputGrid>("Grid"),
            Demo<DemoInputRequired>("Required"),
            Demo<DemoInputBadge>("Badge"),
            Demo<DemoInputInputGroup>("Input Group"),
            Demo<DemoInputButtonGroup>("Button Group"),
            Demo<DemoInputForm>("Form"),
            Demo<DemoInputRtl>("RTL"),
        ],
        "textarea" =>
        [
            Demo<DemoTextareaField>("Field"),
            Demo<DemoTextareaDisabled>("Disabled"),
            Demo<DemoTextareaInvalid>("Invalid"),
            Demo<DemoTextareaButton>("Button"),
            Demo<DemoTextareaRtl>("RTL"),
        ],
        "input-otp" =>
        [
            Demo<DemoInputOTPPattern>("Pattern"),
            Demo<DemoInputOTPWithSeparator>("Separator"),
            Demo<DemoInputOTPDisabled>("Disabled"),
            Demo<DemoInputOTPControlled>("Controlled"),
            Demo<DemoInputOTPInvalid>("Invalid"),
            Demo<DemoInputOTPFourDigits>("Four Digits"),
            Demo<DemoInputOTPAlphanumeric>("Alphanumeric"),
            Demo<DemoInputOTPForm>("Form"),
            Demo<DemoInputOTPRtl>("RTL"),
        ],
        "checkbox" =>
        [
            Demo<DemoCheckboxInvalid>("Invalid State"),
            Demo<DemoCheckboxBasic>("Basic"),
            Demo<DemoCheckboxDescription>("Description"),
            Demo<DemoCheckboxDisabled>("Disabled"),
            Demo<DemoCheckboxGroup>("Group"),
            Demo<DemoCheckboxInTable>("Table"),
            Demo<DemoCheckboxRtl>("RTL"),
        ],
        "switch" =>
        [
            Demo<DemoSwitchDescription>("Description"),
            Demo<DemoSwitchChoiceCard>("Choice Card"),
            Demo<DemoSwitchDisabled>("Disabled"),
            Demo<DemoSwitchInvalid>("Invalid"),
            Demo<DemoSwitchSizes>("Size"),
            Demo<DemoSwitchRtl>("RTL"),
        ],
        "slider" =>
        [
            Demo<DemoSliderRange>("Range"),
            Demo<DemoSliderMultiple>("Multiple Thumbs"),
            Demo<DemoSliderVertical>("Vertical"),
            Demo<DemoSliderControlled>("Controlled"),
            Demo<DemoSliderDisabled>("Disabled"),
            Demo<DemoSliderRtl>("RTL"),
        ],
        "toggle" =>
        [
            Demo<DemoToggleOutline>("Outline"),
            Demo<DemoToggleText>("With Text"),
            Demo<DemoToggleSizes>("Size"),
            Demo<DemoToggleDisabled>("Disabled"),
            Demo<DemoToggleRtl>("RTL"),
        ],
        "toggle-group" =>
        [
            Demo<DemoToggleGroupOutline>("Outline"),
            Demo<DemoToggleGroupSizes>("Size"),
            Demo<DemoToggleGroupSpacing>("Spacing"),
            Demo<DemoToggleGroupVertical>("Vertical"),
            Demo<DemoToggleGroupDisabled>("Disabled"),
            Demo<DemoToggleGroupFontWeightSelector>("Custom"),
            Demo<DemoToggleGroupRtl>("RTL"),
        ],
        "radio-group" =>
        [
            Demo<DemoRadioGroupDescription>("Description"),
            Demo<DemoRadioGroupChoiceCard>("Choice Card"),
            Demo<DemoRadioGroupFieldset>("Fieldset"),
            Demo<DemoRadioGroupDisabled>("Disabled"),
            Demo<DemoRadioGroupInvalid>("Invalid"),
            Demo<DemoRadioGroupRtl>("RTL"),
        ],
        "spinner" =>
        [
            Demo<DemoSpinnerCustom>("Customization"),
            Demo<DemoSpinnerSize>("Size"),
            Demo<DemoSpinnerButton>("Button"),
            Demo<DemoSpinnerBadge>("Badge"),
            Demo<DemoSpinnerInputGroup>("Input Group"),
            Demo<DemoSpinnerEmpty>("Empty"),
            Demo<DemoSpinnerRtl>("RTL"),
        ],
        "skeleton" =>
        [
            Demo<DemoSkeletonAvatar>("Avatar"),
            Demo<DemoSkeletonCard>("Card"),
            Demo<DemoSkeletonText>("Text"),
            Demo<DemoSkeletonForm>("Form"),
            Demo<DemoSkeletonTable>("Table"),
            Demo<DemoSkeletonRtl>("RTL"),
        ],
        "kbd" =>
        [
            Demo<DemoKbdGroupExample>("Group"),
            Demo<DemoKbdButton>("Button"),
            Demo<DemoKbdTooltip>("Tooltip"),
            Demo<DemoKbdInputGroup>("Input Group"),
            Demo<DemoKbdRtl>("RTL"),
        ],
        "separator" =>
        [
            Demo<DemoSeparatorVertical>("Vertical"),
            Demo<DemoSeparatorMenu>("Menu"),
            Demo<DemoSeparatorList>("List"),
            Demo<DemoSeparatorRtl>("RTL"),
        ],
        "tooltip" =>
        [
            Demo<DemoTooltipSides>("Side"),
            Demo<DemoTooltipKeyboard>("With Keyboard Shortcut"),
            Demo<DemoTooltipDisabled>("Disabled Button"),
            Demo<DemoTooltipRtl>("RTL"),
        ],
        "popover" =>
        [
            Demo<DemoPopoverBasic>("Basic"),
            Demo<DemoPopoverAlignments>("Align"),
            Demo<DemoPopoverForm>("With Form"),
            Demo<DemoPopoverRtl>("RTL"),
        ],
        "field" =>
        [
            Demo<DemoFieldInput>("Input"),
            Demo<DemoFieldTextarea>("Textarea"),
            Demo<DemoFieldSelect>("Select"),
            Demo<DemoFieldSlider>("Slider"),
            Demo<DemoFieldCheckbox>("Checkbox"),
            Demo<DemoFieldRadio>("Radio"),
            Demo<DemoFieldSwitch>("Switch"),
            Demo<DemoFieldChoiceCard>("Choice Card"),
            Demo<DemoFieldResponsive>("Responsive Layout"),
            Demo<DemoFieldFieldset>("FieldSet"),
            Demo<DemoFieldGroupExample>("FieldGroup"),
            Demo<DemoFieldRtl>("RTL"),
        ],
        "hover-card" =>
        [
            Demo<Examples.HoverCardPreview>("Basic"),
            Demo<DemoHoverCardSides>("Sides"),
            Demo<DemoHoverCardRtl>("RTL"),
        ],
        "sheet" =>
        [
            Demo<DemoSheetSide>("Side"),
            Demo<DemoSheetNoCloseButton>("No Close Button"),
            Demo<DemoSheetRtl>("RTL"),
        ],
        "drawer" =>
        [
            Demo<DemoDrawerScrollableContent>("Scrollable Content"),
            Demo<DemoDrawerWithSides>("Sides"),
            Demo<DemoDrawerDialogDemo>("Responsive Dialog"),
            Demo<DemoDrawerRtl>("RTL"),
        ],
        "dialog" =>
        [
            Demo<DemoDialogCloseButton>("Custom Close Button"),
            Demo<DemoDialogNoCloseButton>("No Close Button"),
            Demo<DemoDialogStickyFooter>("Sticky Footer"),
            Demo<DemoDialogScrollableContent>("Scrollable Content"),
            Demo<DemoDialogRtl>("RTL"),
        ],
        "command" =>
        [
            Demo<DemoCommandBasic>("Basic"),
            Demo<DemoCommandWithShortcuts>("Shortcuts"),
            Demo<DemoCommandWithGroups>("Groups"),
            Demo<DemoCommandManyItems>("Scrollable"),
            Demo<DemoCommandRtl>("RTL"),
        ],
        "avatar" =>
        [
            Demo<DemoAvatarBasic>("Basic"),
            Demo<DemoAvatarWithBadge>("Badge"),
            Demo<DemoAvatarBadgeIconExample>("Badge with Icon"),
            Demo<DemoAvatarGroupExample>("AvatarGroup"),
            Demo<DemoAvatarGroupCountExample>("AvatarGroupCount"),
            Demo<DemoAvatarGroupCountIconExample>("Avatar Group with Icon"),
            Demo<DemoAvatarSizeExample>("Sizes"),
            Demo<DemoAvatarDropdown>("Dropdown"),
            Demo<DemoAvatarRtl>("RTL"),
        ],
        "card" =>
        [
            Demo<DemoCardSmall>("Size"),
            Demo<DemoCardSpacing>("Spacing"),
            Demo<DemoCardEdgeToEdge>("Edge to Edge"),
            Demo<DemoCardImage>("Image"),
            Demo<DemoCardRtl>("RTL"),
        ],
        "collapsible" =>
        [
            Demo<DemoCollapsibleBasic>("Basic"),
            Demo<DemoCollapsibleSettings>("Settings Panel"),
            Demo<DemoCollapsibleFileTree>("File Tree"),
            Demo<DemoCollapsibleRtl>("RTL"),
        ],
        "empty" =>
        [
            Demo<DemoEmptyOutline>("Outline"),
            Demo<DemoEmptyMuted>("Background"),
            Demo<DemoEmptyAvatar>("Avatar"),
            Demo<DemoEmptyAvatarGroup>("Avatar Group"),
            Demo<DemoEmptyInputGroup>("InputGroup"),
            Demo<DemoEmptyRtl>("RTL"),
        ],
        "input-group" =>
        [
            Demo<DemoInputGroupInlineStart>("inline-start"),
            Demo<DemoInputGroupInlineEnd>("inline-end"),
            Demo<DemoInputGroupBlockStart>("block-start"),
            Demo<DemoInputGroupBlockEnd>("block-end"),
            Demo<DemoInputGroupIcon>("Icon"),
            Demo<DemoInputGroupTextExample>("Text"),
            Demo<DemoInputGroupButtonExample>("Button"),
            Demo<DemoInputGroupKbd>("Kbd"),
            Demo<DemoInputGroupDropdown>("Dropdown"),
            Demo<DemoInputGroupSpinner>("Spinner"),
            Demo<DemoInputGroupTextareaExample>("Textarea"),
            Demo<DemoInputGroupCustom>("Custom Input"),
            Demo<DemoInputGroupRtl>("RTL"),
        ],
        "item" =>
        [
            Demo<DemoItemVariant>("Variant"),
            Demo<DemoItemSizeDemo>("Size"),
            Demo<DemoItemIcon>("Icon"),
            Demo<DemoItemAvatar>("Avatar"),
            Demo<DemoItemImage>("Image"),
            Demo<DemoItemGroupExample>("Group"),
            Demo<DemoItemHeaderDemo>("Header"),
            LinkDemo("Link", static navigate => new DemoItemLink { Navigate = navigate }),
            Demo<DemoItemDropdown>("Dropdown"),
            Demo<DemoItemRtl>("RTL"),
        ],
        "progress" =>
        [
            Demo<DemoProgressWithLabel>("Label"),
            Demo<DemoProgressControlled>("Controlled"),
            Demo<DemoProgressRtl>("RTL"),
        ],
        "resizable" =>
        [
            Demo<DemoResizableVertical>("Vertical"),
            Demo<DemoResizableHandleDemo>("Handle"),
            Demo<DemoResizableRtl>("RTL"),
        ],
        "table" =>
        [
            Demo<DemoTableFooterExample>("Footer"),
            Demo<DemoTableActions>("Actions"),
            Demo<DemoTableRtl>("RTL"),
        ],
        "sonner" =>
        [
            Demo<DemoSonnerTypes>("Types"),
            Demo<DemoSonnerDescription>("Description"),
            Demo<DemoSonnerPosition>("Position"),
        ],
        "aspect-ratio" =>
        [
            Demo<DemoAspectRatioSquare>("Square"),
            Demo<DemoAspectRatioPortrait>("Portrait"),
            Demo<DemoAspectRatioRtl>("RTL"),
        ],
        "label" =>
        [
            Demo<Examples.FieldPreview>("Label in Field"),
            Demo<DemoLabelRtl>("RTL"),
        ],
        "breadcrumb" =>
        [
            LinkDemo("Basic", static navigate => new DemoBreadcrumbBasic { Navigate = navigate }),
            LinkDemo("Custom separator", static navigate => new DemoBreadcrumbSeparatorDemo { Navigate = navigate }),
            LinkDemo("Dropdown", static navigate => new DemoBreadcrumbDropdown { Navigate = navigate }),
            LinkDemo("Collapsed", static navigate => new DemoBreadcrumbEllipsisDemo { Navigate = navigate }),
            LinkDemo("Link component", static navigate => new DemoBreadcrumbLinkDemo { Navigate = navigate }),
            LinkDemo("RTL", static navigate => new DemoBreadcrumbRtl { Navigate = navigate }),
        ],
        "calendar" =>
        [
            Demo<DemoCalendarHijri>("Persian / Hijri / Jalali Calendar"),
            Demo<DemoCalendarBasic>("Basic"),
            Demo<DemoCalendarRange>("Range Calendar"),
            Demo<DemoCalendarCaption>("Month and Year Selector"),
            Demo<DemoCalendarWithPresets>("Presets"),
            Demo<DemoCalendarWithTime>("Date and Time Picker"),
            Demo<DemoCalendarBookedDates>("Booked dates"),
            Demo<DemoCalendarCustomDays>("Custom Cell Size"),
            Demo<DemoCalendarWeekNumbers>("Week Numbers"),
            Demo<DemoCalendarRtl>("RTL"),
        ],
        "carousel" =>
        [
            Demo<DemoCarouselSize>("Sizes"),
            Demo<DemoCarouselSpacing>("Spacing"),
            Demo<DemoCarouselOrientation>("Orientation"),
            Demo<DemoCarouselDApiDemo>("API"),
            Demo<DemoCarouselPlugin>("Plugins"),
            Demo<DemoCarouselRtl>("RTL"),
        ],
        "chart" =>
        [
            Demo<DemoChartExample>("Your First Chart"),
            Demo<DemoChartBarDemoGrid>("Add a Grid"),
            Demo<DemoChartBarDemoAxis>("Add an Axis"),
            Demo<DemoChartBarDemoTooltip>("Add Tooltip"),
            Demo<DemoChartBarDemoLegend>("Add Legend"),
            Demo<DemoChartTooltipDemo>("Tooltip"),
            Demo<DemoChartRtl>("RTL"),
        ],
        "combobox" =>
        [
            Demo<DemoComboboxBasic>("Basic"),
            Demo<DemoComboboxMultiple>("Multiple"),
            Demo<DemoComboboxWithClear>("Clear Button"),
            Demo<DemoComboboxWithGroupsAndSeparator>("Groups"),
            Demo<DemoComboboxWithCustomItems>("Custom Items"),
            Demo<DemoComboboxInvalid>("Invalid"),
            Demo<DemoComboboxDisabled>("Disabled"),
            Demo<DemoComboboxAutoHighlight>("Auto Highlight"),
            Demo<DemoComboboxPopup>("Popup"),
            Demo<DemoComboboxInputGroup>("Input Group"),
            Demo<DemoComboboxRtl>("RTL"),
        ],
        "data-table" =>
        [
            Demo<DemoDataTableColumnHeader>("Column header"),
            Demo<DemoDataTablePagination>("Pagination"),
            Demo<DemoDataTableViewOptions>("Column Visibility"),
            Demo<DemoDataTableRtl>("RTL"),
        ],
        "date-picker" =>
        [
            Demo<DemoDatePickerSimple>("Basic"),
            Demo<DemoDatePickerWithRange>("Range Picker"),
            Demo<DemoDatePickerBirth>("Date of Birth"),
            Demo<DemoDatePickerInput>("Input"),
            Demo<DemoDatePickerTime>("Time Picker"),
            Demo<DemoDatePickerNaturalLanguage>("Natural Language Picker"),
            Demo<DemoDatePickerRtl>("RTL"),
        ],
        "navigation-menu" =>
        [
            LinkDemo("RTL", static navigate => new DemoNavigationMenuRtl { Navigate = navigate }),
        ],
        "pagination" =>
        [
            Demo<DemoPaginationSimple>("Simple"),
            Demo<DemoPaginationIconsOnly>("Icons Only"),
            Demo<DemoPaginationRtl>("RTL"),
        ],
        "scroll-area" =>
        [
            Demo<DemoScrollAreaHorizontalDemo>("Horizontal"),
            Demo<DemoScrollAreaRtl>("RTL"),
        ],
        "code-block" =>
        [
            Demo<DemoCodeBlockBasic>("Basic"),
            Demo<DemoCodeBlockHeaderExample>("Header"),
            Demo<DemoCodeBlockActionsExample>("Actions"),
            Demo<DemoCodeBlockFloatingActions>("Floating Actions"),
            Demo<DemoCodeBlockLineNumbers>("Line Numbers"),
            Demo<DemoCodeBlockStartLine>("Start Line"),
            Demo<DemoCodeBlockWrap>("Wrap"),
            Demo<DemoCodeBlockHighlightedLines>("Highlighted Lines"),
            Demo<DemoCodeBlockDiff>("Diff"),
            Demo<DemoCodeBlockHeight>("Height"),
            Demo<DemoCodeBlockShowMore>("Show More"),
            Demo<DemoCodeBlockMaxHeight>("Max Height"),
            Demo<DemoCodeBlockSize>("Size"),
            Demo<DemoCodeBlockDestructive>("Destructive"),
            Demo<DemoCodeBlockTrace>("Trace"),
            Demo<DemoCodeBlockTabs>("Tabs"),
            Demo<DemoCodeBlockChat>("Message"),
            Demo<DemoCodeBlockTypeset>("Typeset"),
            Demo<DemoCodeBlockRtl>("RTL"),
            Demo<DemoCodeBlockHighlighting>("Syntax Highlighting"),
            Demo<DemoCodeBlockLanguages>("Languages"),
            Demo<DemoCodeBlockAnsi>("Terminal Output"),
            Demo<DemoCodeBlockStreaming>("Streaming"),
            Demo<DemoCodeBlockMarkdown>("Markdown"),
        ],
        "attachment" =>
        [
            Demo<DemoAttachmentImage>("Image"),
            Demo<DemoAttachmentStates>("States"),
            Demo<DemoAttachmentSizes>("Sizes"),
            Demo<DemoAttachmentGroupDemo>("Group"),
            Demo<DemoAttachmentTriggerDemo>("Trigger"),
        ],
        "bubble" =>
        [
            Demo<DemoBubbleVariantsDemo>("Variants"),
            Demo<DemoBubbleAlignmentDemo>("Alignment"),
            Demo<DemoBubbleGroupDemo>("BubbleGroup"),
            Demo<DemoBubbleLinkButtonDemo>("Links and Buttons"),
            Demo<DemoBubbleReactionsDemo>("Reactions"),
            Demo<DemoBubbleCollapsible>("Show More / Collapsible"),
            Demo<DemoBubbleTooltipDemo>("Tooltip"),
            Demo<DemoBubblePopoverDemo>("Popover"),
        ],
        "marker" =>
        [
            Demo<DemoMarkerVariantsDemo>("Variants"),
            Demo<DemoMarkerStatusDemo>("Status"),
            Demo<DemoMarkerShimmerDemo>("Shimmer"),
            Demo<DemoMarkerSeparatorDemo>("Separator"),
            Demo<DemoMarkerBorderDemo>("Border"),
            Demo<DemoMarkerIconDemo>("With Icon"),
            Demo<DemoMarkerLinkButtonDemo>("Links and Buttons"),
        ],
        "message" =>
        [
            Demo<DemoMessageAvatarDemo>("Avatar"),
            Demo<DemoMessageGroupDemo>("Group"),
            Demo<DemoMessageHeaderFooterDemo>("Header and Footer"),
            Demo<DemoMessageActionsDemo>("Actions"),
            Demo<DemoMessageAttachmentDemo>("Attachment"),
        ],
        "questionnaire" =>
        [
            Demo<DemoQuestionnaireMultiple>("Multiple Selection"),
            Demo<DemoQuestionnaireFreeform>("Freeform Answer"),
            Demo<DemoQuestionnaireSkipExample>("Explicit Skip"),
            Demo<DemoQuestionnaireShortcuts>("Shortcuts"),
            Demo<DemoQuestionnaireValidation>("Custom Validation"),
            Demo<DemoQuestionnaireControlled>("Controlled"),
            Demo<DemoQuestionnaireResume>("Resume"),
            Demo<DemoQuestionnaireConditional>("Conditional Items"),
            Demo<DemoQuestionnaireNavigationState>("Navigation State"),
            Demo<DemoQuestionnaireProgressExample>("Custom Progress"),
            Demo<DemoQuestionnaireAnimated>("Animated Items"),
            Demo<DemoQuestionnaireCard>("Card"),
            Demo<DemoQuestionnaireDialog>("Dialog"),
        ],
        "trace" =>
        [
            Demo<DemoTraceStatic>("TraceLine"),
            Demo<DemoTraceStatus>("Status"),
            Demo<DemoTraceDescriptionDemo>("Description"),
            Demo<DemoTraceCollapsibleDemo>("Collapsible"),
            Demo<DemoTraceOpen>("Open State"),
            Demo<DemoTraceLink>("Link"),
            Demo<DemoTraceDialog>("Dialog"),
            Demo<DemoTraceSheet>("Sheet"),
            Demo<DemoTraceGroupDemo>("Group"),
            Demo<DemoTraceSources>("Sources"),
            Demo<DemoTraceSteps>("Chain of Thought"),
            Demo<DemoTraceCommit>("Commit"),
            Demo<DemoTraceTurn>("Whole Turn"),
            Demo<DemoTraceThinking>("Reasoning"),
            Demo<DemoTraceToolCalls>("Tool"),
        ],
        "message-scroller" =>
        [
            Demo<DemoMessageScrollerAnchoring>("Anchoring Turns"),
            Demo<DemoMessageScrollerGroupChat>("Group Chat"),
            Demo<DemoMessageScrollerPreviousContext>("Keeping Context Visible"),
            Demo<DemoMessageScrollerStreaming>("Following the Live Edge"),
            Demo<DemoMessageScrollerOpeningPosition>("Opening Saved Threads"),
            Demo<DemoMessageScrollerLoadHistory>("Loading Earlier Messages"),
            Demo<DemoMessageScrollerAnimation>("Animating New Messages"),
            Demo<DemoMessageScrollerCommands>("Jumping to Messages"),
            Demo<DemoMessageScrollerVisibility>("Tracking the Reader's Position"),
            Demo<DemoMessageScrollerScrollable>("Reading Scroll State"),
        ],
        _ => [],
    };
}
