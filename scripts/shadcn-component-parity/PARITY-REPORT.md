# shadcn/ui (new-york-v4 / Radix) ↔ AwAUI.Shadcn 差异报告

生成时间：2027-01-02T08:00:09.670Z

## 对比基准（钉住版本）

| 项 | 值 |
| --- | --- |
| 官方仓库 | `shadcn-ui/ui` |
| 官方 commit | `7d685c2bd1f478c9227ccf762c5724d98d15bbcd` |
| 钉住 commit | `7d685c2bd1f478c9227ccf762c5724d98d15bbcd` |
| 是否一致 | 是 |
| 官方源码目录 | `D:\ui`（可用环境变量 `SHADCN_UI_DIR` 覆盖） |
| 官方文件 | `apps/v4/registry/new-york-v4/ui/*.tsx`（Radix base） |
| 官方示例 | `apps/v4/registry/new-york-v4/examples/*.tsx` |
| 官方导航/主题 | `apps/v4/lib/config.ts`、`apps/v4/content/docs/**/meta.json`、`apps/v4/app/globals.css` |
| 本库组件 | `src/AwAUI.Shadcn/*.awaui|*.cs`、`src/AwAUI.Shadcn/Styles/shadcn.css` |
| 本库 Gallery | `samples/ShadcnGallery/ShadcnGallery/*` |

仅比较 new-york-v4 / Radix 一套；官方 base / aria / 其它 style 不在范围内。

## 1. 总览

| 项目 | 结果 |
| --- | --- |
| 官方 CVA 变体组 | 19 |
| 本库用 `Cva<>` 对齐 | 14 |
| 本库用 C# 手写分支实现 | 5 |
| 完全缺失 | 无 |
| 变体选项有差异 | itemVariants |
| data-slot 类一致 | 96 |
| data-slot RTL 等价（ml/ms 等改写） | 7 |
| data-slot 类有实质差异 | 43 |
| 官方有、本库无 | 85 |
| 本库有、官方无（内部拆分槽位） | 198 |

## 2. CVA 变体差异

| 官方变体 | 本库实现 | 文件 | 基础类差异 | 选项差异 |
| --- | --- | --- | --- | --- |
| `alertVariants` | C# 分支 | Alert.awaui | 0 / 2 | 一致 |
| `attachmentVariants` | Cva<> | Attachment.cs | 0 / 0 | 一致 |
| `attachmentMediaVariants` | Cva<> | Attachment.cs | 0 / 0 | 一致 |
| `badgeVariants` | Cva<> | Badge.awaui | 0 / 0 | 一致 |
| `bubbleVariants` | Cva<> | Bubble.cs | 0 / 1 | 一致 |
| `bubbleReactionsVariants` | Cva<> | Bubble.cs | 0 / 0 | 一致 |
| `buttonGroupVariants` | Cva<> | ButtonGroup.cs | 1 / 0 | 一致 |
| `buttonVariants` | Cva<> | Button.awaui | 0 / 2 | 一致 |
| `emptyMediaVariants` | Cva<> | Empty.cs | 0 / 0 | 一致 |
| `fieldVariants` | Cva<> | Field.cs | 0 / 0 | 一致 |
| `inputGroupAddonVariants` | Cva<> | InputGroup.cs | 0 / 0 | 一致 |
| `inputGroupButtonVariants` | Cva<> | InputGroup.cs | 0 / 0 | 一致 |
| `itemVariants` | Cva<> | Item.cs | 0 / 0 | 多 xs |
| `itemMediaVariants` | Cva<> | Item.cs | 0 / 0 | 一致 |
| `markerVariants` | Cva<> | Marker.cs | 0 / 0 | 一致 |
| `navigationMenuTriggerStyle` | C# 分支 | NavigationMenu.cs | 0 / 0 | 一致 |
| `sidebarMenuButtonVariants` | C# 分支 | Sidebar.cs | 0 / 3 | 一致 |
| `tabsListVariants` | C# 分支 | Tabs.cs | 0 / 1 | 一致 |
| `toggleVariants` | C# 分支 | ToggleVariants.cs | 0 / 0 | 一致 |

（基础类差异列：官方有而本库无 / 本库有而官方无 的 token 数，已做 RTL 归一化。）

### 2.1 data-slot 类实质差异（43）

#### `accordion-content`

- 官方：`pt-0 pb-4`
- 本库：`overflow-hidden text-sm`
- 缺：pt-0 pb-4
- 多：overflow-hidden text-sm

#### `accordion-trigger`

- 官方：`flex flex-1 items-start justify-between gap-4 rounded-md py-4 text-left text-sm font-medium transition-all outline-none hover:underline focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 disabled:pointer-events-none disabled:opacity-50 [&[data-state=open]>svg]:rotate-180`
- 本库：`flex flex-1 items-start justify-between gap-4 rounded-md border-0 bg-transparent px-0 py-4 text-left text-sm font-medium transition-all outline-none hover:underline focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 disabled:pointer-events-none disabled:opacity-50 [&[data-state=open]>svg]:rotate-180`
- 缺：—
- 多：border-0 bg-transparent px-0

#### `alert-dialog-content`

- 官方：`group/alert-dialog-content fixed top-[50%] left-[50%] z-50 grid w-full max-w-[calc(100%-2rem)] translate-x-[-50%] translate-y-[-50%] gap-4 rounded-lg border bg-background p-6 shadow-lg duration-200 data-[size=sm]:max-w-xs data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=closed]:zoom-out-95 data-[state=open]:animate-in data-[state=open]:fade-in-0 data-[state=open]:zoom-in-`
- 本库：`group/alert-dialog-content fixed top-[50%] left-[50%] z-50 grid w-full max-w-[calc(100%-2rem)] translate-x-[-50%] translate-y-[-50%] gap-4 rounded-lg border bg-background p-6 shadow-lg animation-duration-200 outline-none data-[size=sm]:max-w-xs data-[state=closed]:animate-aw-dialog-panel-out data-[state=open]:animate-aw-dialog-panel-in data-[size=default]:sm:max-w-lg motion-reduce:animate-none!`
- 缺：—
- 多：animation-duration-200 outline-none motion-reduce:animate-none!

#### `avatar-image`

- 官方：`aspect-square size-full`
- 本库：`aspect-square size-full rounded-full object-cover`
- 缺：—
- 多：rounded-full object-cover

#### `breadcrumb-ellipsis`

- 官方：`flex size-9 items-center justify-center`
- 本库：`relative flex size-9 items-center justify-center`
- 缺：—
- 多：relative

#### `bubble-content`

- 官方：`w-fit max-w-full min-w-0 overflow-hidden rounded-xl border border-transparent px-3 py-2 text-sm leading-relaxed wrap-break-word group-data-[align=end]/bubble:self-end [button]:text-left [button,a]:transition-colors [button,a]:outline-none [button,a]:focus-visible:border-ring [button,a]:focus-visible:ring-3 [button,a]:focus-visible:ring-ring/50`
- 本库：`w-fit max-w-full min-w-0 overflow-hidden rounded-xl border border-transparent px-3 py-2 text-sm leading-relaxed wrap-break-word  group-data-[align=end]/message:self-end group-data-[align=start]/bubble:self-start group-data-[align=end]/bubble:self-end  [button]:text-start [button,a]:transition-colors  [button,a]:outline-none [button,a]:focus-visible:border-ring [button,a]:focus-visible:ring-3  [but`
- 缺：—
- 多：group-data-[align=end]/message:self-end group-data-[align=start]/bubble:self-start

#### `card`

- 官方：`flex flex-col gap-6 rounded-xl border bg-card py-6 text-card-foreground shadow-sm`
- 本库：`group/card flex flex-col gap-6 rounded-xl border bg-card py-6 text-card-foreground shadow-sm data-[size=sm]:gap-4 data-[size=sm]:py-4`
- 缺：—
- 多：group/card data-[size=sm]:gap-4 data-[size=sm]:py-4

#### `carousel-content`

- 官方：`flex`
- 本库：`overflow-hidden select-none`
- 缺：flex
- 多：overflow-hidden select-none

#### `carousel-item`

- 官方：`min-w-0 shrink-0 grow-0 basis-full`
- 本库：`min-w-0 shrink-0 grow-0 basis-full  ps-4`
- 缺：—
- 多：ps-4

#### `chart`

- 官方：`flex aspect-video justify-center text-xs [&_.recharts-cartesian-axis-tick_text]:fill-muted-foreground [&_.recharts-cartesian-grid_line[stroke='#ccc']]:stroke-border/50 [&_.recharts-curve.recharts-tooltip-cursor]:stroke-border [&_.recharts-dot[stroke='#fff']]:stroke-transparent [&_.recharts-layer]:outline-hidden [&_.recharts-polar-grid_[stroke='#ccc']]:stroke-border [&_.recharts-radial-bar-backgrou`
- 本库：`flex w-full flex-col gap-2 text-xs text-foreground`
- 缺：aspect-video [&_.recharts-cartesian-axis-tick_text]:fill-muted-foreground [&_.recharts-cartesian-grid_line[stroke='#ccc']]:stroke-border/50 [&_.recharts-curve.recharts-tooltip-cursor]:stroke-border [&_.recharts-dot[stroke='#fff']]:stroke-transparent [&_.recharts-layer]:outline-hidden [&_.recharts-polar-grid_[stroke='#ccc']]:stroke-border [&_.recharts-radial-bar-background-sector]:fill-muted [&_.recharts-rectangle.recharts-tooltip-cursor]:fill-muted [&_.recharts-reference-line_[stroke='#ccc']]:stroke-border [&_.recharts-sector]:outline-hidden [&_.recharts-sector[stroke='#fff']]:stroke-transparent [&_.recharts-surface]:outline-hidden
- 多：w-full flex-col gap-2 text-foreground

#### `combobox-content`

- 官方：`group/combobox-content relative max-h-96 w-(--anchor-width) max-w-(--available-width) min-w-[calc(var(--anchor-width)+--spacing(7))] origin-(--transform-origin) overflow-hidden rounded-md bg-popover text-popover-foreground shadow-md ring-1 ring-foreground/10 duration-100 data-[chips=true]:min-w-(--anchor-width) data-[side=bottom]:slide-in-from-top-2 data-[side=left]:slide-in-from-right-2 data-[sid`
- 本库：`group/combobox-content relative z-50 max-h-96 w-[var(--aw-popper-anchor-width,14rem)] overflow-hidden rounded-md border bg-popover p-0 text-popover-foreground shadow-md ring-1 ring-foreground/10 outline-hidden *:data-[slot=input-group]:m-1 *:data-[slot=input-group]:mb-0 *:data-[slot=input-group]:h-8 *:data-[slot=input-group]:border-input/30 *:data-[slot=input-group]:bg-input/30 *:data-[slot=input-`
- 缺：w-[var(--anchor-width)] max-w-[var(--available-width)] min-w-[calc(var(--anchor-width)+--spacing(7))] origin-[var(--aw-popper-transform-origin)] data-[chips=true]:min-w-[var(--anchor-width)]
- 多：z-50 w-[var(--aw-popper-anchor-width)] border p-0 outline-hidden

#### `combobox-empty`

- 官方：`hidden w-full justify-center py-2 text-center text-sm text-muted-foreground group-data-empty/combobox-content:flex`
- 本库：`w-full justify-center py-6 text-center text-sm text-muted-foreground`
- 缺：hidden py-2 group-data-empty/combobox-content:flex
- 多：py-6

#### `combobox-item`

- 官方：`relative flex w-full cursor-default items-center gap-2 rounded-sm py-1.5 pr-8 pl-2 text-sm outline-hidden select-none data-highlighted:bg-accent data-highlighted:text-accent-foreground data-[disabled]:pointer-events-none data-[disabled]:opacity-50 [&_svg]:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-4`
- 本库：`relative flex w-full cursor-default items-center gap-2 rounded-sm ps-2 pe-8 py-1.5 text-sm outline-hidden select-none data-[disabled=true]:pointer-events-none data-[disabled=true]:opacity-50 data-[selected=true]:bg-accent data-[selected=true]:text-accent-foreground [&_svg]:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-4 [&_svg:not([class*='text-'])]:text-muted-foreground`
- 缺：data-highlighted:bg-accent data-highlighted:text-accent-foreground data-[disabled]:pointer-events-none data-[disabled]:opacity-50
- 多：data-[disabled=true]:pointer-events-none data-[disabled=true]:opacity-50 data-[selected=true]:bg-accent data-[selected=true]:text-accent-foreground [&_svg:not([class*='text-'])]:text-muted-foreground

#### `combobox-label`

- 官方：`px-2 py-1.5 text-xs text-muted-foreground pointer-coarse:px-3 pointer-coarse:py-2 pointer-coarse:text-sm`
- 本库：`px-2 py-1.5 text-xs font-medium text-muted-foreground pointer-coarse:px-3 pointer-coarse:py-2 pointer-coarse:text-sm`
- 缺：—
- 多：font-medium

#### `command-group`

- 官方：`overflow-hidden p-1 text-foreground [&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:py-1.5 [&_[cmdk-group-heading]]:text-xs [&_[cmdk-group-heading]]:font-medium [&_[cmdk-group-heading]]:text-muted-foreground`
- 本库：`overflow-hidden p-1 text-foreground [&_[data-slot=command-group-heading]]:px-2 [&_[data-slot=command-group-heading]]:py-1.5 [&_[data-slot=command-group-heading]]:text-xs [&_[data-slot=command-group-heading]]:font-medium [&_[data-slot=command-group-heading]]:text-muted-foreground`
- 缺：[&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:py-1.5 [&_[cmdk-group-heading]]:text-xs [&_[cmdk-group-heading]]:font-medium [&_[cmdk-group-heading]]:text-muted-foreground
- 多：[&_[data-slot=command-group-heading]]:px-2 [&_[data-slot=command-group-heading]]:py-1.5 [&_[data-slot=command-group-heading]]:text-xs [&_[data-slot=command-group-heading]]:font-medium [&_[data-slot=command-group-heading]]:text-muted-foreground

#### `command-input-wrapper`

- 官方：`flex h-10 w-full rounded-md bg-transparent py-3 text-sm outline-hidden placeholder:text-muted-foreground disabled:cursor-not-allowed disabled:opacity-50`
- 本库：`flex h-9 items-center gap-2 border-b px-3`
- 缺：h-10 w-full rounded-md bg-transparent py-3 text-sm outline-hidden placeholder:text-muted-foreground disabled:cursor-not-allowed disabled:opacity-50
- 多：h-9 items-center gap-2 border-b px-3

#### `drawer-overlay`

- 官方：`fixed inset-0 z-50 bg-black/50 data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:animate-in data-[state=open]:fade-in-0`
- 本库：`fixed inset-0 z-50 bg-black/50 data-[state=closed]:animate-aw-dialog-backdrop-out data-[state=open]:animate-aw-dialog-backdrop-in motion-reduce:animate-none!`
- 缺：—
- 多：motion-reduce:animate-none!

#### `dropdown-menu-label`

- 官方：`px-2 py-1.5 text-sm font-medium data-[inset]:pl-8`
- 本库：`px-2 py-1.5 text-sm font-medium text-muted-foreground data-[inset]:ps-8`
- 缺：—
- 多：text-muted-foreground

#### `input-group`

- 官方：`group/input-group relative flex w-full items-center rounded-md border border-input shadow-xs transition-[color,box-shadow] outline-none dark:bg-input/30 h-9 min-w-0 has-[>textarea]:h-auto has-[>[data-align=inline-end]]:[&>input]:pr-2 has-[>[data-align=block-start]]:h-auto has-[>[data-align=block-start]]:flex-col has-[>[data-align=block-start]]:[&>input]:pb-3 has-[>[data-align=block-end]]:h-auto ha`
- 本库：`group/input-group relative flex w-full items-center rounded-md border border-input shadow-xs transition-[color,box-shadow] outline-none dark:bg-input/30 h-9 min-w-0 has-[>textarea]:h-auto has-[>[data-align=inline-start]]:[&>input]:pl-2 has-[>[data-align=inline-end]]:[&>input]:pr-2 has-[>[data-align=block-start]]:h-auto has-[>[data-align=block-start]]:flex-col has-[>[data-align=block-start]]:[&>inp`
- 缺：—
- 多：has-[>[data-align=inline-start]]:[&>input]:ps-2 has-[[data-slot=input-group-control]:focus-visible]:border-ring has-[[data-slot=input-group-control]:focus-visible]:ring-[3px] has-[[data-slot=input-group-control]:focus-visible]:ring-ring/50 has-[[data-slot][aria-invalid=true]]:border-destructive has-[[data-slot][aria-invalid=true]]:ring-destructive/20 dark:has-[[data-slot][aria-invalid=true]]:ring-destructive/40

#### `item-separator`

- 官方：`my-0`
- 本库：`shrink-0 bg-border data-[orientation=horizontal]:h-px data-[orientation=horizontal]:w-full  data-[orientation=vertical]:h-full data-[orientation=vertical]:w-px my-0`
- 缺：—
- 多：shrink-0 bg-border data-[orientation=horizontal]:h-px data-[orientation=horizontal]:w-full data-[orientation=vertical]:h-full data-[orientation=vertical]:w-px

#### `menubar-trigger`

- 官方：`flex items-center rounded-sm px-2 py-1 text-sm font-medium outline-hidden select-none focus:bg-accent focus:text-accent-foreground data-[state=open]:bg-accent data-[state=open]:text-accent-foreground`
- 本库：`flex cursor-default items-center rounded-sm px-2 py-1 text-sm font-medium outline-hidden select-none focus:bg-accent focus:text-accent-foreground data-[state=open]:bg-accent data-[state=open]:text-accent-foreground`
- 缺：—
- 多：cursor-default

#### `message-scroller-item`

- 官方：`min-w-0 shrink-0 [contain-intrinsic-size:auto_10rem] [content-visibility:auto]`
- 本库：`min-w-0 shrink-0`
- 缺：[contain-intrinsic-size:auto_10rem] [content-visibility:auto]
- 多：—

#### `native-select-wrapper`

- 官方：`h-9 w-full min-w-0 appearance-none rounded-md border border-input bg-transparent px-3 py-2 pr-9 text-sm shadow-xs transition-[color,box-shadow] outline-none selection:bg-primary selection:text-primary-foreground placeholder:text-muted-foreground disabled:pointer-events-none disabled:cursor-not-allowed data-[size=sm]:h-8 data-[size=sm]:py-1 dark:bg-input/30 dark:hover:bg-input/50 focus-visible:bord`
- 本库：`group/native-select relative w-fit has-[button:disabled]:opacity-50`
- 缺：h-9 w-full min-w-0 appearance-none rounded-md border border-input bg-transparent px-3 py-2 pe-9 text-sm shadow-xs transition-[color,box-shadow] outline-none selection:bg-primary selection:text-primary-foreground placeholder:text-muted-foreground disabled:pointer-events-none disabled:cursor-not-allowed data-[size=sm]:h-8 data-[size=sm]:py-1 dark:bg-input/30 dark:hover:bg-input/50 focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:aria-invalid:ring-destructive/40
- 多：group/native-select relative w-fit has-[button:disabled]:opacity-50

#### `navigation-menu-content`

- 官方：`top-0 left-0 w-full p-2 pr-2.5 data-[motion=from-end]:slide-in-from-right-52 data-[motion=from-start]:slide-in-from-left-52 data-[motion=to-end]:slide-out-to-right-52 data-[motion=to-start]:slide-out-to-left-52 data-[motion^=from-]:animate-in data-[motion^=from-]:fade-in data-[motion^=to-]:animate-out data-[motion^=to-]:fade-out md:absolute md:w-auto group-data-[viewport=false]/navigation-menu:top`
- 本库：`absolute top-full start-0 mt-1.5 z-50 w-64 min-w-48 overflow-hidden rounded-md border bg-popover p-2 text-popover-foreground shadow-md outline-hidden motion-reduce:animate-none!`
- 缺：top-0 w-full pe-2.5 md:absolute md:w-auto group-data-[viewport=false]/navigation-menu:top-full group-data-[viewport=false]/navigation-menu:mt-1.5 group-data-[viewport=false]/navigation-menu:overflow-hidden group-data-[viewport=false]/navigation-menu:rounded-md group-data-[viewport=false]/navigation-menu:border group-data-[viewport=false]/navigation-menu:bg-popover group-data-[viewport=false]/navigation-menu:text-popover-foreground group-data-[viewport=false]/navigation-menu:shadow **:data-[slot=navigation-menu-link]:focus:ring-0 **:data-[slot=navigation-menu-link]:focus:outline-none
- 多：absolute top-full mt-1.5 z-50 w-64 min-w-48 overflow-hidden rounded-md border bg-popover text-popover-foreground shadow-md outline-hidden motion-reduce:animate-none!

#### `navigation-menu-indicator`

- 官方：`top-full z-[1] flex h-1.5 items-end justify-center overflow-hidden data-[state=hidden]:animate-out data-[state=hidden]:fade-out data-[state=visible]:animate-in data-[state=visible]:fade-in`
- 本库：`absolute top-full z-[1] flex h-1.5 items-end justify-center overflow-hidden transition-[left,width,opacity] duration-200 ease-out motion-reduce:transition-none data-[state=hidden]:opacity-0 data-[state=hidden]:pointer-events-none data-[state=visible]:opacity-100`
- 缺：—
- 多：absolute transition-[left,width,opacity] data-[state=hidden]:opacity-0 data-[state=hidden]:pointer-events-none data-[state=visible]:opacity-100

#### `navigation-menu-trigger`（cva 驱动）

- 官方：`group`
- 本库：`group inline-flex h-9 w-max items-center justify-center rounded-md bg-background px-4 py-2 text-sm font-medium transition-[color,box-shadow] outline-none hover:bg-accent hover:text-accent-foreground focus:bg-accent focus:text-accent-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:outline-1 disabled:pointer-events-none disabled:opacity-50 data-[state=open]:bg-accent/50 `
- 缺：—
- 多：inline-flex h-9 w-max items-center justify-center rounded-md bg-background px-4 py-2 text-sm font-medium transition-[color,box-shadow] outline-none hover:bg-accent hover:text-accent-foreground focus:bg-accent focus:text-accent-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:outline-1 disabled:pointer-events-none disabled:opacity-50 data-[state=open]:bg-accent/50 data-[state=open]:text-accent-foreground data-[state=open]:hover:bg-accent data-[state=open]:focus:bg-accent

#### `navigation-menu-viewport`

- 官方：`origin-top-center relative mt-1.5 h-[var(--radix-navigation-menu-viewport-height)] w-full overflow-hidden rounded-md border bg-popover text-popover-foreground shadow data-[state=closed]:animate-out data-[state=closed]:zoom-out-95 data-[state=open]:animate-in data-[state=open]:zoom-in-90 md:w-[var(--radix-navigation-menu-viewport-width)]`
- 本库：`absolute left-0 top-0 z-50 overflow-hidden rounded-md border bg-popover text-popover-foreground shadow-lg motion-reduce:transition-none  hidden`
- 缺：origin-top-center relative mt-1.5 h-[var(--radix-navigation-menu-viewport-height)] w-full shadow md:w-[var(--radix-navigation-menu-viewport-width)]
- 多：absolute start-0 top-0 z-50 shadow-lg hidden

#### `pagination-ellipsis`

- 官方：`flex size-9 items-center justify-center`
- 本库：`relative flex size-9 items-center justify-center`
- 缺：—
- 多：relative

#### `popover-content`

- 官方：`z-50 w-72 origin-(--radix-popover-content-transform-origin) rounded-md border bg-popover p-4 text-popover-foreground shadow-md outline-hidden data-[side=bottom]:slide-in-from-top-2 data-[side=left]:slide-in-from-right-2 data-[side=right]:slide-in-from-left-2 data-[side=top]:slide-in-from-bottom-2 data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=closed]:zoom-out-95 data-[s`
- 本库：`z-50 w-72 rounded-md border bg-popover p-4 text-popover-foreground shadow-md outline-hidden `
- 缺：origin-[var(--aw-popper-transform-origin)]
- 多：—

#### `radio-group-item`

- 官方：`aspect-square size-4 shrink-0 rounded-full border border-input text-primary shadow-xs transition-[color,box-shadow] outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 disabled:cursor-not-allowed disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:bg-input/30 dark:aria-invalid:ring-destructive/40`
- 本库：`inline-flex aspect-square size-4 shrink-0 items-center justify-center rounded-full border border-input bg-transparent p-0 text-primary shadow-xs transition-[color,box-shadow] outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 disabled:cursor-not-allowed disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:bg-input/30 dark`
- 缺：—
- 多：inline-flex items-center justify-center bg-transparent p-0

#### `resizable-handle`

- 官方：`relative flex w-px items-center justify-center bg-border after:absolute after:inset-y-0 after:left-1/2 after:w-1 after:-translate-x-1/2 focus-visible:ring-1 focus-visible:ring-ring focus-visible:ring-offset-1 focus-visible:outline-hidden aria-[orientation=horizontal]:h-px aria-[orientation=horizontal]:w-full aria-[orientation=horizontal]:after:left-0 aria-[orientation=horizontal]:after:h-1 aria-[o`
- 本库：`relative flex w-px items-center justify-center bg-border after:absolute after:inset-y-0 after:left-1/2 after:w-1 after:-translate-x-1/2 focus-visible:ring-1 focus-visible:ring-ring focus-visible:ring-offset-1 focus-visible:outline-hidden aria-[orientation=horizontal]:h-px aria-[orientation=horizontal]:w-full aria-[orientation=horizontal]:after:left-0 aria-[orientation=horizontal]:after:h-1 aria-[o`
- 缺：—
- 多：data-[resize-handle-active]:bg-primary

#### `scroll-area`

- 官方：`relative`
- 本库：`relative overflow-hidden`
- 缺：—
- 多：overflow-hidden

#### `scroll-area-scrollbar`

- 官方：`flex touch-none p-px transition-colors select-none`
- 本库：`absolute z-10 flex touch-none p-px transition-opacity duration-150 select-none motion-reduce:transition-none  `
- 缺：—
- 多：absolute z-10

#### `select-content`

- 官方：`relative z-50 max-h-(--radix-select-content-available-height) min-w-[8rem] origin-(--radix-select-content-transform-origin) overflow-x-hidden overflow-y-auto rounded-md border bg-popover text-popover-foreground shadow-md data-[side=bottom]:slide-in-from-top-2 data-[side=left]:slide-in-from-right-2 data-[side=right]:slide-in-from-left-2 data-[side=top]:slide-in-from-bottom-2 data-[state=closed]:ani`
- 本库：`relative z-50 flex min-w-[max(8rem,var(--aw-popper-anchor-width,0px))] max-w-[var(--aw-popper-available-width,100vw)] max-h-[var(--aw-popper-available-height,20rem)] flex-col overflow-hidden rounded-md border bg-popover text-popover-foreground shadow-md outline-hidden `
- 缺：min-w-[8rem] origin-[var(--aw-popper-transform-origin)] overflow-x-hidden overflow-y-auto
- 多：flex min-w-[max(8rem,var(--aw-popper-anchor-width))] max-w-[var(--aw-popper-available-width)] flex-col overflow-hidden outline-hidden

#### `sheet-content`

- 官方：`fixed z-50 flex flex-col gap-4 bg-background shadow-lg transition ease-in-out data-[state=closed]:animate-out data-[state=closed]:duration-300 data-[state=open]:animate-in data-[state=open]:duration-500`
- 本库：`fixed z-50 flex flex-col gap-4 bg-background shadow-lg data-[state=closed]:animate-aw-sheet-out data-[state=open]:animate-aw-sheet-in motion-reduce:animate-none!     w-3/4 sm:max-w-xs`
- 缺：—
- 多：motion-reduce:animate-none! w-3/4 sm:max-w-xs

#### `sheet-overlay`

- 官方：`fixed inset-0 z-50 bg-black/50 data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:animate-in data-[state=open]:fade-in-0`
- 本库：`fixed inset-0 z-50 bg-black/50 data-[state=open]:animate-aw-dialog-backdrop-in data-[state=closed]:animate-aw-dialog-backdrop-out motion-reduce:animate-none!`
- 缺：—
- 多：motion-reduce:animate-none!

#### `sidebar`

- 官方：`flex h-full w-(--sidebar-width) flex-col bg-sidebar text-sidebar-foreground`
- 本库：`group relative flex h-full w-[var(--sidebar-width)] flex-col bg-sidebar text-sidebar-foreground`
- 缺：—
- 多：group relative

#### `sidebar-group-action`

- 官方：`absolute top-3.5 right-3 flex aspect-square w-5 items-center justify-center rounded-md p-0 text-sidebar-foreground ring-sidebar-ring outline-hidden transition-transform hover:bg-sidebar-accent hover:text-sidebar-accent-foreground focus-visible:ring-2 [&>svg]:size-4 [&>svg]:shrink-0 group-data-[collapsible=icon]:hidden`
- 本库：`absolute top-3.5 end-3 flex aspect-square w-5 items-center justify-center rounded-md p-0 text-sidebar-foreground ring-sidebar-ring outline-hidden transition-transform hover:bg-sidebar-accent hover:text-sidebar-accent-foreground focus-visible:ring-2 disabled:pointer-events-none disabled:opacity-50 aria-disabled:pointer-events-none aria-disabled:opacity-50 [&>svg]:size-4 [&>svg]:shrink-0 after:absol`
- 缺：—
- 多：disabled:pointer-events-none disabled:opacity-50 aria-disabled:pointer-events-none aria-disabled:opacity-50 after:absolute after:-inset-2 md:after:hidden

#### `sidebar-menu-action`

- 官方：`absolute top-1.5 right-1 flex aspect-square w-5 items-center justify-center rounded-md p-0 text-sidebar-foreground ring-sidebar-ring outline-hidden transition-transform peer-hover/menu-button:text-sidebar-accent-foreground hover:bg-sidebar-accent hover:text-sidebar-accent-foreground focus-visible:ring-2 [&>svg]:size-4 [&>svg]:shrink-0 peer-data-[size=sm]/menu-button:top-1 peer-data-[size=default]/`
- 本库：`absolute top-1.5 end-1 flex aspect-square w-5 items-center justify-center rounded-md p-0 text-sidebar-foreground ring-sidebar-ring outline-hidden transition-transform peer-hover/menu-button:text-sidebar-accent-foreground hover:bg-sidebar-accent hover:text-sidebar-accent-foreground focus-visible:ring-2 disabled:pointer-events-none disabled:opacity-50 aria-disabled:pointer-events-none aria-disabled:`
- 缺：—
- 多：disabled:pointer-events-none disabled:opacity-50 aria-disabled:pointer-events-none aria-disabled:opacity-50 after:absolute after:-inset-2 md:after:hidden peer-data-[active=true]/menu-button:text-sidebar-accent-foreground data-[state=open]:opacity-100 md:opacity-0

#### `sidebar-rail`

- 官方：`absolute inset-y-0 z-20 hidden w-4 -translate-x-1/2 transition-all ease-linear group-data-[side=left]:-right-4 group-data-[side=right]:left-0 after:absolute after:inset-y-0 after:left-1/2 after:w-[2px] hover:after:bg-sidebar-border sm:flex in-data-[side=left]:cursor-w-resize in-data-[side=right]:cursor-e-resize [[data-side=left][data-state=collapsed]_&]:cursor-e-resize [[data-side=right][data-stat`
- 本库：`absolute inset-y-0 z-20 hidden w-4 -translate-x-1/2 rtl:translate-x-1/2 transition-all ease-linear sm:flex  group-data-[side=left]:-end-4 group-data-[side=right]:start-0  after:absolute after:inset-y-0 after:start-1/2 after:w-[2px] hover:after:bg-sidebar-border  in-data-[side=left]:cursor-w-resize in-data-[side=right]:cursor-e-resize  [[data-side=left][data-state=collapsed]_&]:cursor-e-resize [[da`
- 缺：—
- 多：rtl:translate-x-1/2

#### `sidebar-trigger`

- 官方：`size-7`
- 本库：`relative size-7`
- 缺：—
- 多：relative

#### `toggle-group`

- 官方：`group/toggle-group flex w-fit items-center gap-[--spacing(var(--gap))] rounded-md data-[spacing=default]:data-[variant=outline]:shadow-xs`
- 本库：`group/toggle-group flex w-fit items-center gap-[--spacing(var(--gap))] rounded-md data-[orientation=vertical]:flex-col data-[spacing=0]:data-[variant=outline]:shadow-xs`
- 缺：data-[spacing=default]:data-[variant=outline]:shadow-xs
- 多：data-[orientation=vertical]:flex-col data-[spacing=0]:data-[variant=outline]:shadow-xs

#### `tooltip-content`

- 官方：`z-50 w-fit origin-(--radix-tooltip-content-transform-origin) animate-in rounded-md bg-foreground px-3 py-1.5 text-xs text-balance text-background fade-in-0 zoom-in-95 data-[side=bottom]:slide-in-from-top-2 data-[side=left]:slide-in-from-right-2 data-[side=right]:slide-in-from-left-2 data-[side=top]:slide-in-from-bottom-2 data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=cl`
- 本库：`relative z-50 w-fit rounded-md bg-foreground px-3 py-1.5 text-xs text-balance text-background `
- 缺：origin-[var(--aw-popper-transform-origin)]
- 多：relative

### 2.2 RTL 等价改写（7）

这些槽位的类名差异只是把物理方向改成了逻辑方向（`ml-*`→`ms-*`、`text-left`→`text-start` 等），渲染结果等价，不算问题。

- `alert-dialog-header`
- `attachment-actions`
- `dialog-header`
- `drawer-header`
- `dropdown-menu-shortcut`
- `tabs-trigger`
- `toggle-group-item`

### 2.3 官方有、本库无的 data-slot（85）

多数是官方把内部结构写在同一个函数里的槽位，或本库用不同名字暴露。逐条：

- `alert-dialog-overlay` ← alert-dialog.tsx
- `breadcrumb-link` ← breadcrumb.tsx
- `carousel-next` ← carousel.tsx
- `carousel-previous` ← carousel.tsx
- `checkbox` ← checkbox.tsx
- `combobox-chip` ← combobox.tsx
- `combobox-chip-input` ← combobox.tsx
- `combobox-chips` ← combobox.tsx
- `combobox-list` ← combobox.tsx
- `combobox-trigger` ← combobox.tsx
- `command` ← command.tsx
- `context-menu-checkbox-item` ← context-menu.tsx
- `context-menu-content` ← context-menu.tsx
- `context-menu-item` ← context-menu.tsx
- `context-menu-label` ← context-menu.tsx
- `context-menu-radio-item` ← context-menu.tsx
- `context-menu-separator` ← context-menu.tsx
- `context-menu-shortcut` ← context-menu.tsx
- `context-menu-sub-content` ← context-menu.tsx
- `context-menu-sub-trigger` ← context-menu.tsx
- `dialog-overlay` ← dialog.tsx
- `dialog-portal` ← dialog.tsx
- `drawer-portal` ← drawer.tsx
- `dropdown-menu-checkbox-item` ← dropdown-menu.tsx
- `dropdown-menu-content` ← dropdown-menu.tsx
- `dropdown-menu-item` ← dropdown-menu.tsx
- `dropdown-menu-radio-item` ← dropdown-menu.tsx
- `dropdown-menu-sub-content` ← dropdown-menu.tsx
- `dropdown-menu-sub-trigger` ← dropdown-menu.tsx
- `form-description` ← form.tsx
- `form-item` ← form.tsx
- `form-label` ← form.tsx
- `form-message` ← form.tsx
- `hover-card-portal` ← hover-card.tsx
- `input` ← input.tsx
- `input-group-control` ← input-group.tsx
- `input-otp` ← input-otp.tsx
- `input-otp-group` ← input-otp.tsx
- `input-otp-slot` ← input-otp.tsx
- `label` ← label.tsx
- `menubar-checkbox-item` ← menubar.tsx
- `menubar-content` ← menubar.tsx
- `menubar-item` ← menubar.tsx
- `menubar-label` ← menubar.tsx
- `menubar-radio-item` ← menubar.tsx
- `menubar-separator` ← menubar.tsx
- `menubar-shortcut` ← menubar.tsx
- `menubar-sub-content` ← menubar.tsx
- `menubar-sub-trigger` ← menubar.tsx
- `message-scroller-button` ← message-scroller.tsx
- `native-select-optgroup` ← native-select.tsx
- `native-select-option` ← native-select.tsx
- `select-item` ← select.tsx
- `select-label` ← select.tsx
- `select-scroll-down-button` ← select.tsx
- `select-scroll-up-button` ← select.tsx
- `select-separator` ← select.tsx
- `select-trigger` ← select.tsx
- `separator` ← separator.tsx
- `sidebar-content` ← sidebar.tsx
- `sidebar-footer` ← sidebar.tsx
- `sidebar-group` ← sidebar.tsx
- `sidebar-group-content` ← sidebar.tsx
- `sidebar-header` ← sidebar.tsx
- `sidebar-input` ← sidebar.tsx
- `sidebar-inset` ← sidebar.tsx
- `sidebar-menu` ← sidebar.tsx
- `sidebar-menu-badge` ← sidebar.tsx
- `sidebar-menu-item` ← sidebar.tsx
- `sidebar-menu-skeleton` ← sidebar.tsx
- `sidebar-menu-sub` ← sidebar.tsx
- `sidebar-menu-sub-button` ← sidebar.tsx
- `sidebar-menu-sub-item` ← sidebar.tsx
- `sidebar-separator` ← sidebar.tsx
- `slider` ← slider.tsx
- `switch` ← switch.tsx
- `table-body` ← table.tsx
- `table-caption` ← table.tsx
- `table-cell` ← table.tsx
- `table-container` ← table.tsx
- `table-footer` ← table.tsx
- `table-head` ← table.tsx
- `table-header` ← table.tsx
- `table-row` ← table.tsx
- `textarea` ← textarea.tsx

### 2.4 本库有、官方无的 data-slot（198）

主要来自本库拆分出的 `*-wrapper` / `*-trigger` / `*-icon` / `*-chip` 等内部结构槽位。

- `accordion` ← 
- `ai-context` ← AiElements.cs
- `ai-context-row` ← AiElements.cs
- `ai-task-item` ← AiElements.cs
- `ai-task-item-file` ← AiElements.cs
- `alert` ← Alert.awaui
- `alert-action` ← AlertAction.awaui
- `alert-dialog` ← 
- `alert-dialog-action` ← 
- `alert-dialog-cancel` ← 
- `alert-dialog-portal` ← 
- `alert-dialog-trigger` ← 
- `artifact` ← AiElements.cs
- `artifact-actions` ← AiElements.cs
- `artifact-content` ← AiElements.cs
- `artifact-description` ← AiElements.cs
- `artifact-header` ← AiElements.cs
- `artifact-title` ← AiElements.cs
- `aspect-ratio` ← 
- `attachment` ← 
- `attachment-action` ← 
- `attachment-media` ← 
- `badge` ← 
- `breadcrumb` ← 
- `bubble` ← 
- `bubble-reactions` ← 
- `button` ← 
- `button-group` ← 
- `button-group-text` ← ButtonGroup.cs
- `calendar` ← Calendar.cs
- `calendar-caption` ← Calendar.cs
- `calendar-captions` ← Calendar.cs
- `calendar-empty` ← Calendar.cs
- `calendar-grid` ← Calendar.cs
- `calendar-month-select` ← Calendar.cs
- `calendar-months` ← Calendar.cs
- `calendar-navigation` ← Calendar.cs
- `calendar-navigation-end` ← Calendar.cs
- `calendar-navigation-start` ← Calendar.cs
- `calendar-week` ← Calendar.cs
- `calendar-week-number` ← Calendar.cs
- `calendar-week-number-header` ← Calendar.cs
- `calendar-weekday` ← Calendar.cs
- `calendar-weekdays` ← Calendar.cs
- `calendar-year-select` ← Calendar.cs
- `carousel` ← Carousel.cs
- `carousel-dots` ← Carousel.cs
- `carousel-track` ← Carousel.cs
- `chain-of-thought-step` ← AiElements.cs
- `chart-axis` ← Chart.cs
- `chart-legend` ← Chart.cs
- `chart-tooltip` ← Chart.cs
- `chart-tooltip-content` ← Chart.cs
- `chat` ← AiElements.cs
- `chat-footer` ← AiElements.cs
- `chat-header` ← AiElements.cs
- `chat-messages` ← AiElements.cs
- `checkpoint` ← AiElements.cs
- `code-block` ← CodeBlock.cs
- `collapsible` ← 
- `collapsible-content` ← Collapsible.cs
- `collapsible-trigger` ← Collapsible.cs
- `combobox-clear` ← 
- `combobox-collection` ← 
- `combobox-group` ← Combobox.cs
- `combobox-input` ← Combobox.cs
- `combobox-value` ← 
- `command-empty` ← CommandParts.cs
- `command-group-heading` ← CommandParts.cs
- `command-input` ← CommandParts.cs
- `command-loading` ← CommandParts.cs
- `confirmation` ← AiElements.cs
- `confirmation-accepted` ← AiElements.cs
- `confirmation-actions` ← AiElements.cs
- `confirmation-rejected` ← AiElements.cs
- `confirmation-request` ← AiElements.cs
- `confirmation-title` ← AiElements.cs
- `context-menu` ← 
- `context-menu-group` ← 
- `context-menu-portal` ← 
- `context-menu-radio-group` ← 
- `context-menu-sub` ← 
- `context-menu-trigger` ← ContextMenu.cs
- `date-picker-clear` ← DatePicker.cs
- `date-picker-preset` ← DatePicker.cs
- `dialog` ← 
- `dialog-close` ← 
- `dialog-content` ← DialogContent.cs
- `dialog-trigger` ← 
- `direction-provider` ← Direction.cs
- `drawer` ← 
- `drawer-close` ← 
- `drawer-content` ← Drawer.cs
- `drawer-trigger` ← 
- `dropdown-menu` ← 
- `dropdown-menu-group` ← 
- `dropdown-menu-portal` ← 
- `dropdown-menu-radio-group` ← 
- `dropdown-menu-sub` ← 
- `dropdown-menu-trigger` ← 
- `empty-icon` ← 
- `field` ← 
- `field-separator-content` ← Field.cs
- `file-tree` ← AiElements.cs
- `file-tree-file` ← AiElements.cs
- `form-control` ← 
- `hover-card` ← 
- `hover-card-content` ← HoverCard.cs
- `hover-card-trigger` ← 
- `inline-citation` ← AiElements.cs
- `inline-citation-card` ← AiElements.cs
- `input-group-addon` ← 
- `input-group-button` ← 
- `input-group-text` ← InputGroup.cs
- `input-otp-separator` ← 
- `item` ← 
- `item-media` ← 
- `markdown` ← Markdown.cs
- `marker` ← 
- `menubar-group` ← 
- `menubar-menu` ← 
- `menubar-portal` ← 
- `menubar-radio-group` ← 
- `menubar-sub` ← 
- `message-actions` ← AiElements.cs
- `message-response` ← Markdown.cs
- `pagination-item` ← 
- `pagination-link` ← 
- `plan-description` ← AiElements.cs
- `plan-footer` ← AiElements.cs
- `plan-header` ← AiElements.cs
- `plan-title` ← AiElements.cs
- `popover` ← 
- `popover-anchor` ← 
- `popover-trigger` ← 
- `prompt-input` ← AiElements.cs
- `prompt-input-body` ← AiElements.cs
- `prompt-input-footer` ← AiElements.cs
- `prompt-input-tools` ← AiElements.cs
- `questionnaire` ← Questionnaire.cs
- `queue` ← AiElements.cs
- `queue-item` ← AiElements.cs
- `queue-section-label` ← AiElements.cs
- `radio-group-indicator` ← RadioGroup.cs
- `resizable-panel` ← Resizable.cs
- `scroll-area-corner` ← ScrollArea.cs
- `scroll-area-thumb` ← ScrollArea.cs
- `scroll-area-viewport` ← ScrollArea.cs
- `select` ← 
- `select-group` ← 
- `select-value` ← 
- `sheet` ← 
- `sheet-close` ← 
- `sheet-portal` ← 
- `sheet-trigger` ← 
- `shimmer` ← AiElements.cs
- `sidebar-container` ← Sidebar.cs
- `sidebar-menu-button` ← Sidebar.cs
- `slot` ← Calendar.cs, DropdownMenu.cs, S2MenuParts.cs
- `sonner-toaster` ← Sonner.cs
- `spinner` ← Spinner.awaui
- `subagent` ← AiElements.cs
- `submenu is null ? "dropdown-menu-content" : "dropdown-menu-sub-content"` ← DropdownMenuSurface.cs
- `suggestions` ← AiElements.cs
- `tabs-list` ← Tabs.cs
- `terminal` ← AiElements.cs
- `test-case` ← AiElements.cs
- `test-results` ← AiElements.cs
- `toggle` ← Toggle.awaui
- `tool-input` ← AiElements.cs
- `tool-output` ← AiElements.cs
- `tooltip` ← 
- `tooltip-provider` ← 
- `tooltip-trigger` ← 
- `trace` ← Trace.cs
- `trace-collapsible` ← Trace.cs
- `trace-collapsible-content` ← Trace.cs
- `trace-collapsible-trigger` ← Trace.cs
- `trace-description` ← Trace.cs
- `trace-icon` ← Trace.cs
- `trace-line` ← Trace.cs
- `trace-status` ← Trace.cs
- `trace-title` ← Trace.cs
- `typography` ← Typography.cs
- `typography-blockquote` ← Typography.cs
- `typography-h1` ← Typography.cs
- `typography-h2` ← Typography.cs
- `typography-h3` ← Typography.cs
- `typography-h4` ← Typography.cs
- `typography-inline-code` ← Typography.cs
- `typography-large` ← Typography.cs
- `typography-lead` ← Typography.cs
- `typography-list` ← Typography.cs
- `typography-list-item` ← Typography.cs
- `typography-muted` ← Typography.cs
- `typography-ol` ← Typography.cs
- `typography-p` ← Typography.cs
- `typography-small` ← Typography.cs

## 3. 导航 / 路由差异

### 3.1 顶部导航

| 官方 | 本库 |
| --- | --- |
| Home / Docs / Components / Blocks / Charts / Directory / Typeset / Create | Docs / Components / Blocks / Charts / Directory / Typeset / Create |

- 本库缺少：Home
- 本库多出：无

### 3.2 组件文档页

- 官方 Radix 组件页：68 个
- 本库 Gallery 组件页：91 个
- 对齐：67 个
- 官方有本库无（1）：typography
- 本库有官方无（24）：ai-artifact、ai-chain-of-thought、ai-chat、ai-checkpoint、ai-confirmation、ai-context、ai-file-tree、ai-inline-citation、ai-message、ai-message-actions、ai-model-selector、ai-plan、ai-prompt-input、ai-queue、ai-reasoning、ai-shimmer、ai-sources、ai-stack-trace、ai-subagent、ai-suggestion、ai-task、ai-terminal、ai-test-results、ai-tool

### 3.3 AI Elements

- 官方：21 个 — chain-of-thought、chat、checkpoint、confirmation、context、file-tree、inline-citation、message、model-selector、plan、prompt-input、queue、reasoning、sources、stack-trace、subagent、suggestion、task、terminal、test-results、tool
- 本库：0 个 — 

### 3.4 文档侧边栏分组

- 官方 Get Started：index、[Installation](/docs/installation)、components-json、package-imports、theming、typeset、[Dark Mode](/docs/dark-mode)、[RTL](/docs/rtl)、[CLI](/docs/cli)、monorepo、skills、javascript、blocks、figma、[Changelog](/docs/changelog)、[llms.txt](/llms.txt)、legacy
- 本库侧边栏分组：Sections、Blocks、Extras

## 4. 演示 / 示例覆盖

| 组件 | 官方示例数 | 本库示例数 |
| --- | --- | --- |
| `accordion` | 1 | 6 |
| `alert` | 3 | 5 |
| `alert-dialog` | 1 | 6 |
| `aspect-ratio` | 1 | 3 |
| `attachment` | 0 | 5 |
| `avatar` | 1 | 9 |
| `badge` | 4 | 6 |
| `bubble` | 0 | 8 |
| `button` | 24 | 14 |
| `calendar` | 2 | 10 |
| `card` | 2 | 5 |
| `chart` | 6 | 7 |
| `checkbox` | 3 | 7 |
| `code-block` | 0 | 24 |
| `collapsible` | 1 | 4 |
| `combobox` | 4 | 11 |
| `command` | 2 | 5 |
| `context-menu` | 1 | 9 |
| `data-table` | 1 | 4 |
| `date-picker` | 3 | 7 |
| `dialog` | 2 | 5 |
| `drawer` | 2 | 4 |
| `dropdown-menu` | 4 | 12 |
| `empty` | 7 | 6 |
| `form` | 30 | 0 ← 缺 |
| `hover-card` | 1 | 3 |
| `input` | 21 | 14 |
| `input-group` | 11 | 13 |
| `input-otp` | 4 | 9 |
| `label` | 1 | 2 |
| `marker` | 0 | 7 |
| `menubar` | 1 | 5 |
| `message` | 0 | 5 |
| `message-scroller` | 0 | 10 |
| `pagination` | 1 | 3 |
| `popover` | 1 | 4 |
| `progress` | 1 | 3 |
| `questionnaire` | 0 | 13 |
| `radio-group` | 1 | 6 |
| `resizable` | 4 | 3 |
| `select` | 2 | 6 |
| `separator` | 1 | 4 |
| `sheet` | 2 | 3 |
| `skeleton` | 2 | 6 |
| `slider` | 1 | 6 |
| `sonner` | 2 | 3 |
| `spinner` | 10 | 7 |
| `switch` | 1 | 6 |
| `table` | 1 | 3 |
| `tabs` | 1 | 5 |
| `toggle` | 13 | 5 |
| `tooltip` | 1 | 4 |
| `trace` | 0 | 15 |
| `typography` | 14 | 0 ← 缺 |

本库示例数明显少于官方的组件：button、form、input、spinner、toggle、typography

## 5. 主题 token

- 官方 :root 变量 41 个，本库 41 个
- 官方有、本库无（light）：无
- 本库有、官方无（light）：无
- 官方有、本库无（dark）：无
- 本库有、官方无（dark）：无

## 6. 结论与建议

- 组件清单里本库只少官方文档页中的个别项；主要缺口在 **演示/示例数量** 和 **少数组件的类名实现**。
- 需要优先修复的是 2.1 中的实质差异（accordion-content、navigation-menu-viewport、popover-content 等），其余 RTL 改写与内部槽位不算缺陷。
- CVA 里 5 个用手写分支实现的组件建议逐步收敛到 `Cva<>`，减少与官方漂移。

## 7. 怎么跑 / 怎么当回归用

```
node extract.mjs          # 官方源码 + 本库源码 -> extract.json
node compare.mjs          # extract.json -> report.json + PARITY-REPORT.md（只看不评）
node compare.mjs --check  # 与 known-diffs.json 比对，出现新差异则 exit 1
node compare.mjs --write-baseline  # 把当前差异冻结成新的基线
```

基线文件：`known-diffs.json`，单位是一条可行动差异（`slot:<data-slot>`、`cva-base:<变体>`、`nav-page-missing:<id>`、`demo-missing:<组件>`、`theme-light:<token>` 等）。当前共 77 条。

注意：本工具只做源码字符串比对，不是渲染断言；上 CI 前请先读第 8 节。

## 8. 检测盲区（明确不在覆盖范围）

这些已知盲区会让报告既可能少报也可能多报，**不要把本报告当渲染层回归测试**：

1. **只读源码字符串，不跑渲染**。不看 CSS 优先级、不看实际布局、不看浏览器默认样式；`tailwind-merge`/`twMerge` 的冲突合并、CSS 变量最终值、`@theme` 映射均未求值。
2. **跨文件 `X.Y` 表达式解析不到**。`evaluate()` 遇到 `ToggleStyles.Base + " " + ToggleStyles.Size(Size)` 这类成员访问返回空串，因此这些 `data-slot` 拿不到类串。CVA 层已经笛开这个问题（手写分支改为 base-to-base 对比），但 **slot 层仍会漏判**：一个槽的真实差异可能因为解析空而根本没进入对比。
3. **空类槽位静默跳过**。427 个 `data-slot` 中只有 291 个抽到类串，剩下 136 个既不参与比较也不报“未知”，即本库可能真的漏了类也不会被发现。
4. **动画类白名单**。`animate-in`/`fade-in-0`/`zoom-in-95` 等被 `IGNORED` 放过（本库用 `animate-aw-*` 实现同样效果），因此**任何自定义动画都不会被检查**，动画时长/曲线完全不在覆盖内。
5. **只覆盖 new-york-v4 / Radix 一套**。官方 `base` / `aria` 风格、`registry/*/blocks`、`charts` 等未比。
6. **CVA 只比 token 集合**，不比顺序/冲突语义；手写分支靠 `HANDWRITTEN` 表 5 条人为映射，新增手写组件不会被自动识别。
7. **导航只比一级标签与页面 id**，不比路由嵌套、不比页面内部章节、不比重定向；`OpenOfficial()` 外链与真实站点路径未校验。
8. **演示覆盖只数数量**（`Demo<`/`LinkDemo(` 计数），不比每个 demo 的代码是否与官方示例等价。
