# MVVM & Reactive State

AwAUI supports three complementary state management models that interoperate cleanly:

1. **Fine-grained Reactive Signals (`State<T>`, `[State]`, `Computed<T>`, `[Computed]`)** in `AwAUI.UI` — ideal for local component state, derived values, and direct declarative `.awaui` bindings.
2. **Reactive Shared Stores (`ReactiveStore`, `Stores`, `StoreRegistry`, `ProvideStore` / `UseStore`)** in `AwAUI.UI` — Pinia/Zustand + Provide/Inject ergonomics on top of AwAUI's native fine-grained reactivity, zero reflection, NativeAOT-safe, with scoped lifecycle cleanup, selector subscriptions, snapshots, and `StoreDevTools` hooks.
3. **Classic MVVM (`AwAUI.Mvvm`)** — ideal for ViewModels implementing `INotifyPropertyChanged`, `ICommand`, validation, collection filtering/sorting, ViewModel-first navigation (`ViewLocator` / `ViewHost`), and `IServiceProvider` dependency injection.

---

## Reactive Signals: `State<T>` and `Computed<T>`

### `State<T>`

`State<T>` holds a mutable value and automatically tracks which `Component.Build()` or `Computed<T>` scopes read `.Value`:

```csharp
readonly State<int> _count = new(0);
readonly State<List<TodoItem>> _items = new([]);
```

- **Reading**: Accessing `_count.Value` inside `Build()` or `Computed<T>` registers a dependency. Use `_count.Peek()` to read without registering a dependency.
- **Writing**: Assigning `_count.Value = next` ignores equal values (via `EqualityComparer<T>.Default` or a custom comparer). Non-UI-thread writes are automatically marshaled to the UI dispatcher (`IDispatcher`).
- **Collections**: Replace collection state immutably rather than mutating in place, or use `Update`:

```csharp
_items.Update(list => [..list, newItem]);
```

- **Lazy initialization**: Pass a factory `new State<ExpensiveData>(() => LoadData())` to defer initialization until first read/write.

### `Computed<T>`

`Computed<T>` derives a cached value from one or more `State<T>` or other `Computed<T>` cells:

```csharp
readonly Computed<int> _activeCount;

public App()
{
    _activeCount = new Computed<int>(() => _items.Value.Count(i => !i.Done));
}
```

- Evaluated lazily and cached until an upstream dependency changes.
- Downstream observers only recompute when the computed output actually changes.
- Must be pure (writing to a `State<T>` inside a `Computed<T>` callback throws `InvalidOperationException`).

### Effects, Batching & Untracking (`Reactive`)

Use `Reactive.Effect` (or `UseEffect` inside a `Component` subclass, which auto-disposes on unmount) to run side effects whenever tracked signals change. Return an optional cleanup `Action` that runs before the next re-execution and on dispose:

```csharp
var userId = new State<int>(1);

using var sub = Reactive.Effect(() =>
{
    int id = userId.Value;
    var subscription = SubscribeNotifications(id);
    return () => subscription.Dispose(); // cleanup on dependency change or dispose
});
```

- `Reactive.Batch(() => { ... })`: coalesces multiple `State<T>` writes so effects flush once at the end of the outermost batch.
- `Reactive.Untrack(() => state.Value)` / `Reactive.Untrack(() => { ... })`: reads reactive cells without registering a dependency.

---

## Reactive Shared Stores: `ReactiveStore`, `Stores` & `ProvideStore` / `UseStore`

For cross-component and global shared state without MVVM boilerplate, subclass `ReactiveStore` (zero reflection, NativeAOT-safe) and declare modular stores (`UserStore`, `ThemeStore`, `EditorStore`, etc.) using `[State]` / `[Computed]` (or `State<T>` / `Computed<T>`):

```csharp
public sealed partial class UserStore : ReactiveStore
{
    [State("Guest")] public partial string Name { get; set; }
    [State(0)] public partial int UnreadCount { get; set; }

    [Computed] public bool ComputeHasUnread() => UnreadCount > 0;

    protected override void OnInit()
    {
        // Auto-disposed when the store is disposed or its scope unmounts
        AddEffect(() => Console.WriteLine($"Active user: {Name}"));
    }

    // Both direct property writes and batched RunAction / RunActionAsync are supported
    public void SignIn(string name) => RunAction(nameof(SignIn), () =>
    {
        Name = name;
        UnreadCount = 0;
    });

    public async Task RefreshUnreadAsync(Func<Task<int>> fetch) =>
        await RunActionAsync(nameof(RefreshUnreadAsync), async () =>
        {
            UnreadCount = await fetch();
        });
}
```

### 1. Zero-Provider Global Access (`Stores` & `UseStore<T>()`)

Read and mutate global stores directly with zero top-level Provider boilerplate (Pinia / Zustand style). Components only rebuild when the specific reactive properties they read actually change:

```csharp
// Inside any Component:
var user = UseStore<UserStore>(); // resolves nearest scoped provider, then StoreRegistry, then Stores.Default

// Outside components (services, startup, callbacks):
var user = Stores.Get<UserStore>();
user.SignIn("Ada");

// Optional factory registration for constructor dependencies (zero reflection):
Stores.Register(() => new ApiUserStore(httpClient));
```

### 2. Scoped Provide / Inject (`ProvideStore` / `StoreProvider<TStore>`)

Isolate page-level or feature-level store instances and automatically dispose them when the scope unmounts:

```csharp
// Factory-managed scope: created once on mount, preserved across parent rebuilds, auto-disposed on unmount
protected override Node Build() =>
    ProvideStore(() => new EditorStore(), new EditorPage());

// Or wrap a subtree/window/test with its own StoreRegistry:
ProvideStore(new StoreRegistry(), new MainShell(), disposeOnUnmount: true);
```

Descendant components at any depth call `UseStore<EditorStore>()` (or `TryUseStore<EditorStore>(out var store)`) and automatically bind to the nearest enclosing scope without prop drilling.

### 3. External Subscriptions, Snapshots & DevTools Hooks

- **Fine-grained selector subscription**: `using var sub = user.Subscribe(() => user.UnreadCount, (next, prev) => ...);` — fires only when the selected slice changes and auto-unsubscribes when disposed or when the store disposes.
- **Raw state & action listeners**: `user.Subscribe(change => ...)` and `user.SubscribeActions(ev => ...)` observe `[State]` writes and `RunAction` / `RunActionAsync` phases (`Before`, `After`, `Error`).
- **Zero-reflection snapshots**: `StoreSnapshot snap = user.GetSnapshot();` — for `partial` `ReactiveStore` subclasses, `AwAUI.Generators` automatically emits `CollectSnapshot` at compile time (runs inside `Reactive.Untrack`).
- **DevTools hooks**: `StoreDevTools.StoreCreated`, `StoreDisposed`, `StateChanged`, `ActionExecuted`, `GetActiveStores()`, and `CaptureAllSnapshots()`.

---

## Reactive Async Derivation: `Resource<T>` & `AsyncResource<T>`

For imperative one-shot loads with race protection, use `Resource<T>` (`Load(ct => ...)`). For **reactive** async derivations that automatically re-run when upstream `State<T>` / `Computed<T>` dependencies change—canceling the in-flight request and discarding stale completions—use `AsyncResource<T>` (or `AsyncResource.From`):

```csharp
readonly State<int> _selectedId = new(1);
readonly AsyncResource<UserDetail> _user;

public UserPanel()
{
    _user = AsyncResource.From(
        () => _selectedId.Value,
        (id, ct) => api.GetUserAsync(id, ct));
}
```

- Exposes `Status` (`AsyncResourceStatus.Pending` / `Ready` / `Error`), `Value`, `HasValue`, `Error`, `IsPending`, `IsReady`, `IsError`, `IsRefreshing`, and `Reload()` / `Refresh()`.
- Automatically marshals state updates back to the UI `IDispatcher`.
- Keeps the previous `Value` during refreshes and errors by default (`keepPreviousDataOnError: true`) so the UI never flashes empty.
- Dispose `_user` in `OnUnmount()` (or pass to `OnCleanup(...)`).

---

## Server-State Caching, Queries & Mutations: `QueryClient`

For application-wide async/server state with shared caching, request deduplication, stale-while-revalidate (SWR), polling, pagination, and optimistic mutations, use `QueryClient` in `AwAUI.UI` (zero reflection, NativeAOT-safe):

```csharp
var queryClient = new QueryClient
{
    DefaultStaleTime = TimeSpan.FromSeconds(30),
    DefaultRetryCount = 2,
};
// Optional: wire host focus & app lifecycle so polling pauses in background
// and stale queries refetch on window focus.
using var hostBinding = queryClient.Attach(host);
```

### Queries (`UseQuery` & `QueryKey`)

`QueryKey` is an immutable value-equality key (`QueryKey.Of("todos", "list")` or implicit `"profile"`) supporting hierarchical prefix matching (`StartsWith`):

```csharp
using var todos = queryClient.UseQuery(
    QueryKey.Of("todos", "list"),
    ct => api.GetTodosAsync(ct),
    new QueryOptions<TodoItem[]>
    {
        StaleTime = TimeSpan.FromSeconds(30),
        RefetchInterval = TimeSpan.FromSeconds(15), // pauses automatically in background
        RefetchOnWindowFocus = true,
        RetryCount = 3,
    });
```

- **Request deduplication**: concurrent observers or `FetchQueryAsync` calls for the same `QueryKey` share a single in-flight request.
- **SWR (`StaleTime`)**: fresh cache hits return immediately without fetching; stale hits show cached data immediately while refreshing in the background (`IsFetching == true`, `HasData == true`).
- **Dynamic reactive keys**: pass a key selector `() => QueryKey.Of("user", selectedId.Value)` to switch cache entries reactively as signals change.
- **Prefix invalidation**: `await queryClient.InvalidateQueries(QueryKey.Of("todos"))` marks every matching key stale and refetches only entries with active observers.
- **Retry & error preservation**: exponential backoff via `DefaultRetryDelay` / `QueryOptions<T>.RetryDelay`, keeping the last successful `Data` on failure.

### Paginated / Infinite Queries (`UseInfiniteQuery`)

```csharp
using var feed = queryClient.UseInfiniteQuery<FeedPage, string?>(
    QueryKey.Of("feed"),
    initialPageParam: null,
    fetcher: (cursor, ct) => api.GetFeedPageAsync(cursor, ct),
    getNextPageParam: (lastPage, _) => lastPage.NextCursor);

if (feed.HasNextPage)
    await feed.FetchNextPageAsync();
```

Supports both forward (`FetchNextPageAsync` / `HasNextPage`) and backward (`FetchPreviousPageAsync` / `HasPreviousPage`) cursor or offset pagination, plus `RefetchAsync()` to refresh all loaded pages in order.

### Mutations & Optimistic Updates (`UseMutation`)

```csharp
using var addTodo = queryClient.UseMutation<string, TodoItem, TodoItem[]?>(
    (title, ct) => api.CreateTodoAsync(title, ct),
    new MutationOptions<string, TodoItem, TodoItem[]?>
    {
        // 1. Cancel in-flight fetches before optimistic write so late responses cannot overwrite it
        CancelQueryKeys = [QueryKey.Of("todos")],
        // 2. Snapshot current cache and apply optimistic update
        OnMutate = (title, _) =>
        {
            var prev = queryClient.GetQueryData<TodoItem[]>(QueryKey.Of("todos", "list"));
            queryClient.SetQueryData<TodoItem[]>(
                QueryKey.Of("todos", "list"),
                list => [..(list ?? []), new TodoItem(title)]);
            return Task.FromResult(prev);
        },
        // 3. Roll back to snapshot on failure
        OnError = (_, _, snapshot) =>
        {
            if (snapshot is not null)
                queryClient.SetQueryData(QueryKey.Of("todos", "list"), snapshot);
            return Task.CompletedTask;
        },
        // 4. Revalidate canonical server data on success
        InvalidateQueryKeys = [QueryKey.Of("todos")],
    });
```

---

## Classic MVVM: `AwAUI.Mvvm`

Reference `AwAUI.Mvvm` when migrating existing MVVM codebases or structuring larger applications with ViewModels, commands, and DI.

### `ObservableObject`

Base class implementing `INotifyPropertyChanged`:

```csharp
using AwAUI.Mvvm;

public sealed class ProfileViewModel : ObservableObject
{
    string _name = "AwAUI Developer";
    int _visits = 1;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public int Visits
    {
        get => _visits;
        set => SetProperty(ref _visits, value);
    }

    public void Reset()
    {
        Name = "AwAUI Developer";
        Visits = 1;
    }
}
```

`ObservableObject` provides:
- `SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)`
- `SetProperty<T>(ref T field, T value, IEqualityComparer<T>? comparer, [CallerMemberName] string? propertyName = null)`
- `RaisePropertyChanged(string? propertyName)` and `RaisePropertyChanged(params string[] propertyNames)`

### `RelayCommand`, `RelayCommand<T>`, and `AsyncRelayCommand`

`AwAUI.Mvvm` provides zero-dependency `ICommand` implementations compatible with `Button.Command` and `Button.CommandParameter`:

```csharp
public ICommand SaveCommand { get; }
public ICommand DeleteCommand { get; }
public AsyncRelayCommand RefreshCommand { get; }

public MyViewModel()
{
    SaveCommand = new RelayCommand(Save, () => CanSave);
    DeleteCommand = new RelayCommand<TodoItem>(item => { if (item is not null) Remove(item); });
    RefreshCommand = new AsyncRelayCommand(RefreshAsync);
}
```

- `RelayCommand` / `RelayCommand<T>`: Expose `NotifyCanExecuteChanged()` to re-evaluate `CanExecute`.
- `AsyncRelayCommand`: Inherits `ObservableObject`, tracks running execution state, prevents concurrent execution by default (`allowConcurrentExecutions = false`), and supports `Func<CancellationToken, Task>` cancellation.

---

## Bridging MVVM and Reactive UI

### `ObservableStateAdapter<T>`

Bridge any `INotifyPropertyChanged` property to AwAUI's fine-grained reactive graph so `.awaui` templates re-render automatically when ViewModel properties change (and vice versa). See `samples/ControlCatalog/ControlCatalog/Pages/MvvmPage.awaui` for a full interactive example.

### `CollectionView<T>`

`CollectionView<T>` provides reactive filtering and sorting over a source collection without mutating the underlying data list. Bind `@foreach (var item in View)` directly in `.awaui`.

---

## ViewModel-First Navigation: `ViewLocator` & `ViewHost`

`ViewLocator` (inheriting `DataTemplateViewLocator`) maps ViewModel types to `Node` views or factories, optionally activating views via `IServiceProvider` and propagating `DataContext` down the created node tree:

```csharp
var locator = new ViewLocator(serviceProvider)
    .Register<HomeViewModel, HomeView>()
    .Register<SettingsViewModel>(vm => new SettingsView { ViewModel = vm });
```

Render any ViewModel in `.awaui` or C# with `ViewHost`:

```razor
<ViewHost ViewModel="@currentVm.Value" Locator="@locator" />
```

`ViewHost` resolves the matching view from `Locator`, wraps it in a `DataContextScope`, and falls back to `Fallback` (or a `Text` node of `ViewModel?.ToString()`) if no template matches.

---

## Dependency Injection (`ServiceProviderExtensions`)

`ServiceProviderExtensions` resolves ViewModels and activates views from any standard `IServiceProvider` without taking a dependency on a specific DI container package:

- `provider.GetService<T>()` / `provider.GetRequiredService<T>()`
- `provider.Activate<T>(params object?[] parameters)` — selects the greediest public constructor satisfiable from explicit parameters, `IServiceProvider`, and default values.
- `provider.ResolveViewModel<T>(params object?[] parameters)` — returns a registered instance or falls back to `Activate<T>()`.
- `provider.Scope<TViewModel>(vm => new MyView())` — resolves `TViewModel` and wraps the built `Node` in a `DataContextScope`.

---

## Which Should I Choose?

| Scenario | Recommended Approach |
|---|---|
| Local UI state (toggles, drafts, dialog open/close, tabs) | `State<T>` / `[State]` + `Computed<T>` / `[Computed]` |
| Cross-component & global reactive shared state (modular stores, scoped Provide/Inject, subscriptions, snapshots) | `ReactiveStore` + `Stores` / `ProvideStore` / `UseStore<T>()` |
| Reactive side effects (subscriptions, timers, DOM/service sync with cleanup) | `Reactive.Effect` / `Component.UseEffect` |
| Reactive single-source async derivation (auto-cancel & stale protection) | `AsyncResource<T>` / `AsyncResource.From` (or `Resource<T>` for manual triggers) |
| Shared server state (caching, dedup, SWR, prefix invalidation, polling, pagination, optimistic mutations) | `QueryClient` (`UseQuery`, `UseInfiniteQuery`, `UseMutation`) |
| Shared ViewModels with `INotifyPropertyChanged`, commands, or existing Avalonia/WPF code | `AwAUI.Mvvm` (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`) + `ObservableStateAdapter<T>` |
| ViewModel-first navigation & DI | `ViewLocator` + `ViewHost` + `ServiceProviderExtensions` |
