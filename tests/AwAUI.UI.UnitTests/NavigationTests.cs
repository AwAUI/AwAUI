using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

public partial class NavigationTests
{
    sealed class DetailArgs
    {
        public DetailArgs(int id) => Id = id;

        public int Id { get; }
    }

    partial class NamedPage : Component
    {
        readonly string _name;

        public NamedPage() => _name = "page";

        public NamedPage(string name) => _name = name;

        protected override Node Build() => new Div { Id = _name, Children = { new Text(_name) } };
    }

    sealed partial class ConstructorArgsPage : Component
    {
        public ConstructorArgsPage(DetailArgs args) => Received = args;

        public DetailArgs Received { get; }

        protected override Node Build() => new Div { Id = "constructor-args" };
    }

    sealed partial class FactoryArgsPage : Component
    {
        public DetailArgs? Received { get; set; }

        protected override Node Build() => new Div { Id = "factory-args" };
    }

    sealed partial class AwarePage : Component
    {
        readonly string _name;
        readonly List<string> _log;

        public AwarePage(string name, List<string> log)
        {
            _name = name;
            _log = log;
        }

        protected override Node Build() => new Div { Id = _name };

        protected override void OnNavigatedTo(NavigationEventArgs args) => _log.Add(_name + ":to:" + args.Kind);

        protected override void OnNavigatedFrom(NavigationEventArgs args) => _log.Add(_name + ":from:" + args.Kind);

        protected override void OnNavigatedBackTo(NavigationEventArgs args) => _log.Add(_name + ":back:" + args.Kind + ":" + args.Result);
    }

    sealed partial class GuardedPage : Component
    {
        public TaskCompletionSource<bool> Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public NavigatingEventArgs? LastArgs { get; private set; }

        protected override Node Build() => new Div { Id = "guarded" };

        protected override Task<bool> CanNavigateAway(NavigatingEventArgs args)
        {
            LastArgs = args;
            return Gate.Task;
        }
    }

    sealed partial class DisposablePage : Component, IDisposable
    {
        public bool Disposed { get; private set; }

        protected override Node Build() => new Div { Id = "disposable" };

        public void Dispose() => Disposed = true;
    }

    sealed partial class NavigatorConsumerPage : Component
    {
        public Navigator? Navigator { get; private set; }

        protected override Node Build()
        {
            Navigator = UseNavigator();
            return new Div { Id = "consumer" };
        }
    }

    sealed class TestBackButtonService : IBackButtonService
    {
        public event Action? BackRequested;

        public void Raise() => BackRequested?.Invoke();
    }

    static RouteTable BasicRoutes() => new RouteTable()
        .Map("home", _ => new NamedPage("home"))
        .Map("detail", _ => new NamedPage("detail"))
        .Map("settings", _ => new NamedPage("settings"));

    [Fact]
    public void Push_replace_and_pop_to_root_update_stack_states_and_results()
    {
        var nav = new NavigationStack(BasicRoutes());
        var homeResult = nav.Push("home");
        var detailResult = nav.Push("detail");

        Assert.Equal(new[] { "home", "detail" }, nav.Stack.Select(e => e.Route).ToArray());
        Assert.Equal(NavigationLifecycleState.Backgrounded, nav.Stack[0].LifecycleState);
        Assert.Equal(NavigationLifecycleState.Active, nav.Stack[1].LifecycleState);
        Assert.False(homeResult.IsCompleted);
        Assert.False(detailResult.IsCompleted);
        Assert.True(nav.CanGoBack);

        var snapshotBeforeReplace = nav.Stack;
        var replace = nav.Replace("settings");
        Assert.True(replace.IsCompletedSuccessfully);
        Assert.Equal(new[] { "home", "settings" }, nav.Stack.Select(e => e.Route).ToArray());
        Assert.Equal(2, snapshotBeforeReplace.Count);
        Assert.Equal(NavigationLifecycleState.Destroyed, snapshotBeforeReplace[1].LifecycleState);
        Assert.True(detailResult.IsCanceled);

        var settingsResult = nav.Stack[1];
        var popToRoot = nav.PopToRoot();
        Assert.True(popToRoot.IsCompletedSuccessfully);
        Assert.Single(nav.Stack);
        Assert.Same(snapshotBeforeReplace[0], nav.Stack[0]);
        Assert.Equal(NavigationLifecycleState.Active, nav.Stack[0].LifecycleState);
        Assert.Equal(NavigationLifecycleState.Destroyed, settingsResult.LifecycleState);
        Assert.False(nav.CanGoBack);
    }

    [Fact]
    public async Task Pop_completes_the_pushed_pages_result_task()
    {
        var nav = new NavigationStack(BasicRoutes());
        _ = nav.Push("home");
        var resultTask = nav.Push("detail");
        nav.Pop(new DetailArgs(42));

        Assert.Equal(42, Assert.IsType<DetailArgs>(await resultTask).Id);
        Assert.Single(nav.Stack);
        Assert.Equal("home", nav.CurrentEntry!.Route);
    }

    [Fact]
    public void Constructor_and_factory_parameters_are_passed_and_validated()
    {
        var routes = new RouteTable()
            .Map<ConstructorArgsPage, DetailArgs>("ctor")
            .Map<FactoryArgsPage, DetailArgs>("factory", args => new FactoryArgsPage { Received = args })
            .Map<NamedPage>("plain");
        var nav = new NavigationStack(routes);
        var args = new DetailArgs(7);

        _ = nav.Push("ctor", args);
        Assert.Same(args, ((ConstructorArgsPage)nav.CurrentEntry!.Page).Received);
        Assert.Same(args, nav.CurrentEntry.Parameter);

        _ = nav.Push("factory", args);
        Assert.Same(args, ((FactoryArgsPage)nav.CurrentEntry!.Page).Received);

        Assert.Throws<ArgumentException>(() => { _ = nav.Push("factory", new object()); });
        Assert.Throws<ArgumentException>(() => { _ = nav.Push("plain", args); });
        Assert.Throws<NavigationException>(() => { _ = nav.Push("missing"); });
    }

    [Fact]
    public void Lifecycle_and_navigation_events_have_a_deterministic_order()
    {
        var log = new List<string>();
        var routes = new RouteTable()
            .Map("home", _ => new AwarePage("home", log))
            .Map("detail", _ => new AwarePage("detail", log));
        var nav = new NavigationStack(routes);
        nav.Navigating += e => log.Add("event:navigating:" + e.Kind);
        nav.NavigatedFrom += e => log.Add("event:from:" + e.Kind);
        nav.Navigated += e => log.Add("event:navigated:" + e.Kind);

        _ = nav.Push("home");
        _ = nav.Push("detail");
        nav.Pop("done");

        Assert.Equal(new[]
        {
            "event:navigating:Push",
            "home:to:Push",
            "event:navigated:Push",
            "event:navigating:Push",
            "home:from:Push",
            "event:from:Push",
            "detail:to:Push",
            "event:navigated:Push",
            "event:navigating:Pop",
            "detail:from:Pop",
            "event:from:Pop",
            "home:back:Pop:done",
            "event:navigated:Pop",
        }, log.ToArray());
    }

    [Fact]
    public async Task Guard_can_asynchronously_veto_go_back_and_then_operation_is_unchanged()
    {
        GuardedPage? guarded = null;
        var routes = new RouteTable()
            .Map("home", _ => new NamedPage("home"))
            .Map("guard", _ => guarded = new GuardedPage());
        var nav = new NavigationStack(routes);
        _ = nav.Push("home");
        _ = nav.Push("guard");

        var back = nav.GoBack();
        Assert.False(back.IsCompleted);
        Assert.NotNull(guarded!.LastArgs);
        Assert.Equal(NavigationKind.Back, guarded.LastArgs!.Kind);

        guarded.Gate.SetResult(false);
        Assert.False(await back);
        Assert.Equal(2, nav.Stack.Count);
        Assert.Equal("guard", nav.CurrentEntry!.Route);
        Assert.Equal(NavigationLifecycleState.Active, nav.CurrentEntry.LifecycleState);

        guarded.Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowedBack = nav.GoBack();
        guarded.Gate.SetResult(true);
        Assert.True(await allowedBack);
        Assert.Single(nav.Stack);
        Assert.Equal("home", nav.CurrentEntry!.Route);
    }

    [Fact]
    public async Task Navigating_event_can_cancel_push_and_back_request_can_be_handled_by_application()
    {
        var nav = new NavigationStack(BasicRoutes());
        _ = nav.Push("home");
        nav.Navigating += e => e.Cancel = e.TargetRoute == "detail";
        var cancelled = nav.Push("detail");

        Assert.True(cancelled.IsCanceled);
        Assert.Single(nav.Stack);

        nav.BackRequested += e => e.Handled = true;
        var handledBack = nav.OnBackRequested();
        Assert.True(handledBack.IsCompletedSuccessfully);
        Assert.True(await handledBack);
        Assert.Single(nav.Stack);
    }

    [Fact]
    public async Task Go_back_returns_false_at_root_and_completes_null_without_a_result()
    {
        var nav = new NavigationStack(BasicRoutes());
        var home = nav.Push("home");
        Assert.False(await nav.GoBack());
        Assert.False(home.IsCompleted);

        var detail = nav.Push("detail");
        Assert.True(await nav.GoBack());
        Assert.Null(await detail);
        Assert.Equal("home", nav.CurrentEntry!.Route);
    }

    [Fact]
    public void Host_mounts_initial_route_in_first_frame_and_integrates_hidden_pages_with_element_tree()
    {
        var host = new NavigationHost { Routes = BasicRoutes(), InitialRoute = "home" };
        var root = new UIRoot();
        root.Mount(host);

        var homeElement = root.RootElement.ById("home");
        Assert.Equal("home", host.Navigator.CurrentEntry!.Route);
        Assert.Null(homeElement.Parent!.GetAttribute("inert"));

        _ = host.Navigator.Push("detail");
        root.RunUntilIdle();
        var detailElement = root.RootElement.ById("detail");
        Assert.Same(homeElement, root.RootElement.ById("home"));
        Assert.NotNull(homeElement.Parent!.GetAttribute("inert"));
        Assert.Null(detailElement.Parent!.GetAttribute("inert"));

        host.Navigator.Pop();
        root.RunUntilIdle();
        Assert.Same(homeElement, root.RootElement.ById("home"));
        Assert.Null(homeElement.Parent!.GetAttribute("inert"));
        Assert.Empty(root.RootElement.FindAll(e => e.Id == "detail"));
    }

    [Fact]
    public void Host_recreates_destroyed_wrapper_and_disposes_page_after_unmount()
    {
        DisposablePage? disposable = null;
        var routes = new RouteTable()
            .Map("home", _ => new NamedPage("home"))
            .Map("disposable", _ => disposable = new DisposablePage());
        var host = new NavigationHost { Routes = routes, InitialRoute = "home" };
        var root = new UIRoot();
        root.Mount(host);

        _ = host.Navigator.Push("disposable");
        root.RunUntilIdle();
        Assert.NotNull(disposable);

        host.Navigator.Pop();
        Assert.False(disposable!.Disposed);
        root.RunUntilIdle();
        Assert.True(disposable.Disposed);
        Assert.Empty(root.RootElement.FindAll(e => e.Id == "disposable"));
    }

    [Fact]
    public void Pages_receive_the_host_navigator_through_context()
    {
        NavigatorConsumerPage? consumer = null;
        var routes = new RouteTable().Map("consumer", _ => consumer = new NavigatorConsumerPage());
        var host = new NavigationHost { Routes = routes, InitialRoute = "consumer" };
        var root = new UIRoot();
        root.Mount(host);

        Assert.NotNull(consumer);
        Assert.Same(host.Navigator, consumer!.Navigator);
    }

    [Fact]
    public void Platform_back_button_service_is_forwarded_to_the_navigation_stack()
    {
        var service = new TestBackButtonService();
        var host = new NavigationHost { Routes = BasicRoutes(), InitialRoute = "home", BackButtonService = service };
        var root = new UIRoot();
        root.Mount(host);
        _ = host.Navigator.Push("detail");
        root.RunUntilIdle();

        service.Raise();
        root.RunUntilIdle();

        Assert.Equal("home", host.Navigator.CurrentEntry!.Route);
    }

    [Fact]
    public void Reentrant_navigation_is_rejected()
    {
        var nav = new NavigationStack(BasicRoutes());
        _ = nav.Push("home");
        nav.Navigating += e =>
        {
            if (e.TargetRoute == "detail") _ = nav.Push("settings");
        };

        Assert.Throws<NavigationException>(() => { _ = nav.Push("detail"); });
    }
}
