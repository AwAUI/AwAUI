# Navigation & Routing (`AwAUI.Router`)

`AwAUI.Router` is an optional, NativeAOT-compatible navigation and routing package for AwAUI that combines **code-based routing** (`go_router` style) and **compile-time file-based routing** (Expo Router style using C#-valid file naming) on top of a single reactive runtime engine.

- Zero third-party dependencies and zero runtime reflection.
- Supports both `:id` / `:id(int)` / `*slug` and `{id}` / `{id:int}` / `{*slug}` path templates.
- Both modes can be used standalone or mixed by customizing the generated `AppRoutes.CreateBuilder()`.
- Leaves `AwAUI.UI`'s minimal `NavigationHost` / `NavigationStack` untouched for simple apps.

---

## Installation

Add the `AwAUI.Router` package (which bundles both the runtime library and the compile-time Roslyn source generator):

```xml
<ItemGroup>
  <PackageReference Include="AwAUI.Router" Version="0.2.14" />
</ItemGroup>
```

To enable file-based routing, also point `AwAUIRoutesDir` at your pages folder:

```xml
<PropertyGroup>
  <AwAUIRoutesDir>Pages</AwAUIRoutesDir>
  <!-- Optional overrides: -->
  <!-- <AwAUIRoutesClassName>AppRoutes</AwAUIRoutesClassName> -->
  <!-- <AwAUIRoutesCaseStyle>kebab</AwAUIRoutesCaseStyle> (kebab | lower | preserve) -->
</PropertyGroup>
```

---

## Mode 1: Code-Based Routing (`go_router` Style)

```csharp
using AwAUI.Router;

var router = Router.Create(cfg =>
{
    cfg.InitialLocation = "/";
    cfg.GlobalGuard(ctx =>
        ctx.Meta.RequiresAuth == true && !Auth.IsSignedIn
            ? GuardResult.Redirect($"/login?returnTo={Uri.EscapeDataString(ctx.FullPath)}")
            : GuardResult.Allow());

    cfg.Shell<MainLayout>(shell =>
    {
        shell.Page<HomePage>("/", name: "home", meta: new RouteMeta { Title = "Home" });
        shell.Page<UserDetailPage>("/users/{id:int}", name: "user-detail",
            meta: new RouteMeta { Title = "User", RequiresAuth = true });
        shell.Page<DocsPage>("/docs/*slug", name: "docs");
        shell.Redirect("/old", "/", permanent: true);
    });

    cfg.Page<LoginPage>("/login", name: "login");
    cfg.NotFound<NotFoundPage>();
});
```

Mount the router with `<RouterView Router="router" />`, and place `<RouterOutlet />` inside layout shells (`MainLayout`).

### Stateful Multi-Branch Tabs (`StatefulShellRoute`)

Keep each tab's component tree, scroll offset, and independent stack alive across tab switches:

```csharp
cfg.StatefulShell<TabsShell>(shell =>
{
    shell.Id = "tabs";
    shell.Branch(b => b.Page<FeedPage>("/feed"), id: "feed", initialLocation: "/feed");
    shell.Branch(b => b.Page<ProfilePage>("/profile"), id: "profile", initialLocation: "/profile");
});

// Switch tabs while preserving state:
await router.GoBranchAsync("tabs", 1);
```

---

## Mode 2: File-Based Routing (C#-Valid Conventions)

All file and folder names follow valid C# identifier rules so they work seamlessly with `.awaui`, `.awaui.cs` code-behind, Visual Studio, and Rider:

| File / Folder under `AwAUIRoutesDir` | Route Role / URL |
|---|---|
| `Index.awaui` | `/` (index route of current folder) |
| `About.awaui` / `UserProfile.cs` | `/about`, `/user-profile` |
| `Users/_Id.awaui` | `/users/:id` (dynamic parameter) |
| `Docs/__Slug.awaui` | `/docs/*slug` (catch-all) |
| `_Tabs_/_Layout.awaui` + `_Tabs_/Feed.awaui` | `/feed` (route group — nested layout without affecting URL) |
| `_Layout.awaui` | Nested `ShellRoute` layout for folder and subfolders |
| `_NotFound.awaui` or `_404.awaui` | Scoped 404 fallback |
| `_Loading.awaui` / `_Error.awaui` | Scoped async loading & error fallbacks |
| `_Imports.awaui` | Ignored by router |

Override paths or attach metadata via `@attribute` in `.awaui` or standard attributes in `.awaui.cs` / `.cs`:

```razor
@using AwAUI.Router
@attribute [Route("/orders/{orderId:int}")]
@attribute [RouteName("order-detail")]
@attribute [RouteMeta(Title = "Order Detail", RequiresAuth = true)]
```

### Hybrid Mode (Customize Generated Routes)

`AppRoutes.CreateBuilder()` returns a mutable `RouterBuilder`, plus strongly-typed helpers (`AppRoutes.Paths.*` and `AppRoutes.Names.*`):

```csharp
var builder = AppRoutes.CreateBuilder();
builder.GlobalGuard(AuthGuard);
builder.Page<PluginPage>("/plugins/:key", name: "plugin");
var router = builder.Build();

await router.GoAsync(AppRoutes.Paths.UsersId(42));
```

---

## Shared Capabilities

- **Declarative & Stack Navigation**: `GoAsync`, `GoNamedAsync`, `ReplaceAsync`, `PushAsync` (returns `Task<object?>` completed by `Pop(result)`), `GoBackAsync`, `PopToAsync`, `PopToRootAsync`.
- **Reactive State & Hooks**: `this.UseRouter()`, `this.UseRoute()`, `this.UseRouteParams()`, `this.UseQueryParams()`, `router.IsActive("/settings")`, and `<RouterLink To="/about" ActiveClass="active" />`.
- **Guards & Lifecycle**: Global, layout, and route entering guards (`GuardResult.Allow/Redirect/Cancel/Error`), leave guards (`RouteComponent.CanLeaveRouteAsync`, `Component.CanNavigateAway`, `this.UseRouteLeaveGuard(...)`), and `OnRouteEnter` / `OnRouteUpdate` / `OnRouteLeave` / `OnRouteReturn`.
- **Async Lazy Loading**: `LazyPage("/heavy", async (ctx, ct) => ...)` with automatic loading/error fallbacks and cancellation when superseded.
- **Browser History & Deep Links**:
  - `PlatformRouterHistory.FromPlatform(platform, RouterHistoryMode.Path /* or Hash */, basePath: "/app")` binds directly to `BrowserLocationHistoryService` (`pushState`/`replaceState`/`popstate`/`hashchange`) on Browser WASM and falls back to `MemoryRouterHistory` on Desktop/Mobile.
  - Pass `BackButtonService` and `ActivationService` (`IAppActivationService`) to `<RouterView />` for hardware back buttons and cold/hot-start DeepLink URIs.

See the runnable dual-mode sample in [samples/RouterDemo](../samples/RouterDemo).
