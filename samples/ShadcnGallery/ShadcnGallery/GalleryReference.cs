namespace ShadcnGallery;

// The Radix documentation trees are bundled so Composition works offline.
// Source: https://ui.shadcn.com/docs/components (see THIRD-PARTY-NOTICES.txt).
internal static class GalleryReference
{
    public static string? Composition(string id) => id switch
    {
        "accordion" => """
            Accordion
            ├── AccordionItem
            │   ├── AccordionTrigger
            │   └── AccordionContent
            └── AccordionItem
                ├── AccordionTrigger
                └── AccordionContent
            """,
        "alert" => """
            Alert
            ├── Icon
            ├── AlertTitle
            ├── AlertDescription
            └── AlertAction
            """,
        "alert-dialog" => """
            AlertDialog
            ├── AlertDialogTrigger
            └── AlertDialogContent
                ├── AlertDialogHeader
                │   ├── AlertDialogMedia
                │   ├── AlertDialogTitle
                │   └── AlertDialogDescription
                └── AlertDialogFooter
                    ├── AlertDialogCancel
                    └── AlertDialogAction
            """,
        "attachment" => """
            Attachment
            ├── AttachmentMedia
            ├── AttachmentContent
            │   ├── AttachmentTitle
            │   └── AttachmentDescription
            ├── AttachmentActions
            │   └── AttachmentAction
            └── AttachmentTrigger

            AttachmentGroup
            ├── Attachment
            └── Attachment
            """,
        "avatar" => """
            Avatar
            ├── AvatarImage
            ├── AvatarFallback
            └── AvatarBadge

            AvatarGroup
            ├── Avatar
            │   ├── AvatarImage
            │   ├── AvatarFallback
            │   └── AvatarBadge
            ├── Avatar
            │   ├── AvatarImage
            │   ├── AvatarFallback
            │   └── AvatarBadge
            └── AvatarGroupCount
            """,
        "breadcrumb" => """
            Breadcrumb
            └── BreadcrumbList
                ├── BreadcrumbItem
                │   └── BreadcrumbLink
                ├── BreadcrumbSeparator
                ├── BreadcrumbItem
                │   └── BreadcrumbLink
                ├── BreadcrumbSeparator
                └── BreadcrumbItem
                    └── BreadcrumbPage
            """,
        "bubble" => """
            Bubble
            ├── BubbleContent
            └── BubbleReactions

            BubbleGroup
            ├── Bubble
            │   └── BubbleContent
            └── Bubble
                └── BubbleContent
            """,
        "button-group" => """
            ButtonGroup
            ├── Button or Input
            ├── ButtonGroupSeparator
            └── ButtonGroupText
            """,
        "card" => """
            Card
            ├── CardHeader
            │   ├── CardTitle
            │   ├── CardDescription
            │   └── CardAction
            ├── CardContent
            └── CardFooter
            """,
        "carousel" => """
            Carousel
            ├── CarouselContent
            │   ├── CarouselItem
            │   └── CarouselItem
            ├── CarouselPrevious
            └── CarouselNext
            """,
        "code-block" => """
            CodeBlock
            ├── CodeBlockHeader
            │   ├── CodeBlockTitle
            │   └── CodeBlockActions
            │       └── CodeBlockCopyButton
            ├── CodeBlockActions (floating, when there is no header)
            ├── CodeBlockContent
            │   └── CodeBlockLine
            └── CodeBlockFooter
            """,
        "collapsible" => """
            Collapsible
            ├── CollapsibleTrigger
            └── CollapsibleContent
            """,
        "combobox" => """
            Combobox
            ├── ComboboxInput
            └── ComboboxContent
                ├── ComboboxEmpty
                └── ComboboxList
                    ├── ComboboxItem
                    └── ComboboxItem

            Combobox
            ├── ComboboxChips
            │   ├── ComboboxValue
            │   │   └── ComboboxChip
            │   └── ComboboxChipsInput
            └── ComboboxContent
                ├── ComboboxEmpty
                └── ComboboxList
                    ├── ComboboxItem
                    └── ComboboxItem

            Combobox
            ├── ComboboxInput
            └── ComboboxContent
                ├── ComboboxEmpty
                └── ComboboxList
                    ├── ComboboxGroup
                    │   ├── ComboboxLabel
                    │   └── ComboboxCollection
                    │       ├── ComboboxItem
                    │       └── ComboboxItem
                    ├── ComboboxSeparator
                    └── ComboboxGroup
                        ├── ComboboxLabel
                        └── ComboboxCollection
                            ├── ComboboxItem
                            └── ComboboxItem
            """,
        "command" => """
            Command
            ├── CommandInput
            └── CommandList
                ├── CommandEmpty
                ├── CommandGroup
                │   ├── CommandItem
                │   └── CommandItem
                ├── CommandSeparator
                └── CommandGroup
                    ├── CommandItem
                    └── CommandItem
            """,
        "context-menu" => """
            ContextMenu
            ├── ContextMenuTrigger
            └── ContextMenuContent
                ├── ContextMenuGroup
                │   ├── ContextMenuLabel
                │   ├── ContextMenuItem
                │   └── ContextMenuItem
                ├── ContextMenuSeparator
                ├── ContextMenuGroup
                │   ├── ContextMenuLabel
                │   ├── ContextMenuCheckboxItem
                │   └── ContextMenuCheckboxItem
                ├── ContextMenuSeparator
                ├── ContextMenuGroup
                │   ├── ContextMenuLabel
                │   └── ContextMenuRadioGroup
                │       ├── ContextMenuRadioItem
                │       └── ContextMenuRadioItem
                └── ContextMenuSub
                    ├── ContextMenuSubTrigger
                    └── ContextMenuSubContent
                        └── ContextMenuGroup
                            ├── ContextMenuItem
                            └── ContextMenuItem
            """,
        "date-picker" => """
            Popover
            ├── PopoverTrigger
            └── PopoverContent
                └── Calendar
            """,
        "dialog" => """
            Dialog
            ├── DialogTrigger
            └── DialogContent
                ├── DialogHeader
                │   ├── DialogTitle
                │   └── DialogDescription
                └── DialogFooter
            """,
        "drawer" => """
            Drawer
            ├── DrawerTrigger
            └── DrawerContent
                ├── DrawerHeader
                │   ├── DrawerTitle
                │   └── DrawerDescription
                └── DrawerFooter
            """,
        "dropdown-menu" => """
            DropdownMenu
            ├── DropdownMenuTrigger
            └── DropdownMenuContent
                ├── DropdownMenuGroup
                │   ├── DropdownMenuLabel
                │   ├── DropdownMenuItem
                │   └── DropdownMenuItem
                ├── DropdownMenuSeparator
                ├── DropdownMenuGroup
                │   ├── DropdownMenuLabel
                │   ├── DropdownMenuCheckboxItem
                │   └── DropdownMenuCheckboxItem
                ├── DropdownMenuSeparator
                ├── DropdownMenuGroup
                │   ├── DropdownMenuLabel
                │   └── DropdownMenuRadioGroup
                │       ├── DropdownMenuRadioItem
                │       └── DropdownMenuRadioItem
                └── DropdownMenuSub
                    ├── DropdownMenuSubTrigger
                    └── DropdownMenuSubContent
                        └── DropdownMenuGroup
                            ├── DropdownMenuLabel
                            ├── DropdownMenuItem
                            └── DropdownMenuItem
            """,
        "empty" => """
            Empty
            ├── EmptyHeader
            │   ├── EmptyMedia
            │   ├── EmptyTitle
            │   └── EmptyDescription
            └── EmptyContent
            """,
        "field" => """
            Field
            ├── FieldLabel
            ├── Input / Textarea / Switch / Select
            ├── FieldDescription
            └── FieldError

            FieldGroup
            ├── Field
            │   ├── FieldLabel
            │   ├── Input / Textarea / Switch / Select
            │   ├── FieldDescription
            │   └── FieldError
            ├── FieldSeparator
            └── Field
                ├── FieldLabel
                └── Input / Textarea / Switch / Select

            FieldSet
            ├── FieldLegend
            ├── FieldDescription
            └── FieldGroup
                ├── Field
                │   ├── FieldLabel
                │   ├── Input / Textarea / Switch / Select
                │   ├── FieldDescription
                │   └── FieldError
                └── Field
                    ├── FieldLabel
                    └── Input / Textarea / Switch / Select
            """,
        "hover-card" => """
            HoverCard
            ├── HoverCardTrigger
            └── HoverCardContent
            """,
        "input-group" => """
            InputGroup
            ├── InputGroupInput or InputGroupTextarea
            ├── InputGroupAddon
            ├── InputGroupButton
            └── InputGroupText
            """,
        "input-otp" => """
            InputOTP
            ├── InputOTPGroup
            │   ├── InputOTPSlot
            │   ├── InputOTPSlot
            │   └── InputOTPSlot
            ├── InputOTPSeparator
            ├── InputOTPGroup
            │   ├── InputOTPSlot
            │   ├── InputOTPSlot
            │   └── InputOTPSlot
            ├── InputOTPSeparator
            └── InputOTPGroup
                ├── InputOTPSlot
                └── InputOTPSlot
            """,
        "item" => """
            ItemGroup
            └── Item
                ├── ItemHeader
                ├── ItemMedia
                ├── ItemContent
                │   ├── ItemTitle
                │   └── ItemDescription
                ├── ItemActions
                └── ItemFooter
            """,
        "kbd" => """
            Kbd
            KbdGroup
            ├── Kbd
            └── Kbd
            """,
        "marker" => """
            Marker
            ├── MarkerIcon
            └── MarkerContent
            """,
        "menubar" => """
            Menubar
            ├── MenubarMenu
            │   ├── MenubarTrigger
            │   └── MenubarContent
            │       ├── MenubarGroup
            │       │   ├── MenubarLabel
            │       │   ├── MenubarItem
            │       │   └── MenubarItem
            │       ├── MenubarSeparator
            │       ├── MenubarGroup
            │       │   ├── MenubarLabel
            │       │   ├── MenubarCheckboxItem
            │       │   └── MenubarCheckboxItem
            │       ├── MenubarSeparator
            │       ├── MenubarGroup
            │       │   ├── MenubarLabel
            │       │   └── MenubarRadioGroup
            │       │       ├── MenubarRadioItem
            │       │       └── MenubarRadioItem
            │       └── MenubarSub
            │           ├── MenubarSubTrigger
            │           └── MenubarSubContent
            │               └── MenubarGroup
            │                   ├── MenubarLabel
            │                   ├── MenubarItem
            │                   └── MenubarItem
            └── MenubarMenu
                ├── MenubarTrigger
                └── MenubarContent
                    └── MenubarGroup
                        ├── MenubarLabel
                        ├── MenubarItem
                        └── MenubarItem
            """,
        "message" => """
            Message
            ├── MessageAvatar
            └── MessageContent
                ├── MessageHeader
                ├── Bubble
                └── MessageFooter

            MessageGroup
            ├── Message
            └── Message
            """,
        "native-select" => """
            NativeSelect
            ├── NativeSelectOption
            ├── NativeSelectOption
            ├── NativeSelectOption
            └── NativeSelectOption

            NativeSelect
            ├── NativeSelectOptGroup
            │   ├── NativeSelectOption
            │   └── NativeSelectOption
            └── NativeSelectOptGroup
                ├── NativeSelectOption
                └── NativeSelectOption
            """,
        "navigation-menu" => """
            NavigationMenu
            ├── NavigationMenuList
            │   ├── NavigationMenuItem
            │   │   ├── NavigationMenuTrigger
            │   │   └── NavigationMenuContent
            │   │       ├── NavigationMenuLink
            │   │       └── NavigationMenuLink
            │   └── NavigationMenuItem
            │       └── NavigationMenuLink
            └── NavigationMenuIndicator
            """,
        "pagination" => """
            Pagination
            └── PaginationContent
                ├── PaginationItem
                │   └── PaginationPrevious
                ├── PaginationItem
                │   └── PaginationLink
                ├── PaginationItem
                │   └── PaginationEllipsis
                └── PaginationItem
                    └── PaginationNext
            """,
        "popover" => """
            Popover
            ├── PopoverTrigger
            └── PopoverContent
            """,
        "questionnaire" => """
            Questionnaire
            ├── QuestionnaireProgress
            ├── QuestionnaireItem
            │   ├── QuestionnaireTitle
            │   ├── QuestionnaireDescription
            │   ├── QuestionnaireChoices
            │   │   ├── QuestionnaireChoice
            │   │   └── QuestionnaireInput
            │   └── QuestionnaireError
            └── QuestionnaireActions
                ├── QuestionnairePrevious
                ├── QuestionnaireSkip
                ├── QuestionnaireNext
                └── QuestionnaireSubmit
            """,
        "radio-group" => """
            RadioGroup
            ├── RadioGroupItem
            └── RadioGroupItem
            """,
        "resizable" => """
            ResizablePanelGroup
            ├── ResizablePanel
            ├── ResizableHandle
            └── ResizablePanel
            """,
        "scroll-area" => """
            ScrollArea
            └── ScrollBar
            """,
        "select" => """
            Select
            ├── SelectTrigger
            │   └── SelectValue
            └── SelectContent
                ├── SelectGroup
                │   ├── SelectLabel
                │   ├── SelectItem
                │   └── SelectItem
                ├── SelectSeparator
                └── SelectGroup
                    ├── SelectLabel
                    ├── SelectItem
                    └── SelectItem
            """,
        "sheet" => """
            Sheet
            ├── SheetTrigger
            └── SheetContent
                ├── SheetHeader
                │   ├── SheetTitle
                │   └── SheetDescription
                └── SheetFooter
            """,
        "sidebar" => """
            SidebarProvider
            ├── Sidebar
            │   ├── SidebarHeader
            │   ├── SidebarContent
            │   │   ├── SidebarGroup
            │   │   │   ├── SidebarGroupLabel
            │   │   │   ├── SidebarGroupAction
            │   │   │   ├── SidebarGroupContent
            │   │   │   └── SidebarMenu
            │   │   │       ├── SidebarMenuItem
            │   │   │       │   ├── SidebarMenuButton
            │   │   │       │   ├── SidebarMenuAction
            │   │   │       │   └── SidebarMenuBadge
            │   │   │       └── SidebarMenuItem
            │   │   │           ├── SidebarMenuButton
            │   │   │           └── SidebarMenuSub
            │   │   │               ├── SidebarMenuSubItem
            │   │   │               └── SidebarMenuSubItem
            │   │   └── SidebarGroup
            │   │       └── SidebarMenu
            │   │           ├── SidebarMenuItem
            │   │           └── SidebarMenuItem
            │   ├── SidebarFooter
            │   └── SidebarRail
            ├── SidebarInset
            └── SidebarTrigger
            """,
        "table" => """
            Table
            ├── TableCaption
            ├── TableHeader
            │   └── TableRow
            │       ├── TableHead
            │       ├── TableHead
            │       ├── TableHead
            │       └── TableHead
            ├── TableBody
            │   ├── TableRow
            │   │   ├── TableCell
            │   │   ├── TableCell
            │   │   ├── TableCell
            │   │   └── TableCell
            │   └── TableRow
            │       ├── TableCell
            │       ├── TableCell
            │       ├── TableCell
            │       └── TableCell
            └── TableFooter
            """,
        "tabs" => """
            Tabs
            ├── TabsList
            │   ├── TabsTrigger
            │   └── TabsTrigger
            ├── TabsContent
            └── TabsContent
            """,
        "toggle-group" => """
            ToggleGroup
            ├── ToggleGroupItem
            └── ToggleGroupItem
            """,
        "tooltip" => """
            Tooltip
            ├── TooltipTrigger
            └── TooltipContent
            """,
        "trace" => """
            Trace
            └── TraceLine
                ├── TraceIcon
                ├── TraceTitle
                ├── TraceDescription
                └── TraceIcon

            Trace
            └── TraceCollapsible
                ├── TraceCollapsibleTrigger
                │   └── TraceLine
                └── TraceCollapsibleContent
            """,
        _ => null,
    };
}
