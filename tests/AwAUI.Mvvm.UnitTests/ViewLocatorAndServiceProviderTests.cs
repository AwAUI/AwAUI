using System;
using System.Collections.Generic;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Mvvm.UnitTests;

public sealed class ViewLocatorAndServiceProviderTests
{
    sealed class DictionaryServiceProvider : IServiceProvider
    {
        readonly Dictionary<Type, object> _services = new();

        public DictionaryServiceProvider Add<T>(T instance) where T : class
        {
            _services[typeof(T)] = instance;
            return this;
        }

        public object? GetService(Type serviceType)
            => _services.TryGetValue(serviceType, out var value) ? value : null;
    }

    sealed class GreetingService
    {
        public string Prefix => "Hello";
    }

    sealed class GreetingViewModel : ObservableObject
    {
        public GreetingViewModel(GreetingService service, string name = "World")
        {
            Message = $"{service.Prefix}, {name}!";
        }

        public string Message { get; }
    }

    sealed class DetailViewModel
    {
        public string Title { get; init; } = "Detail";
    }

    sealed class CustomGreetingView : Component
    {
        public CustomGreetingView(GreetingService service) => Service = service;
        public GreetingService Service { get; }
        protected override Node Build() => new AwAUI.UI.Text(Service.Prefix);
    }

    sealed class CustomTemplateLocator : DataTemplateViewLocator
    {
        public override bool Match(object? data) => data is string;
        public override Node? Build(object? data) => data is string s ? new Div { Children = { s } } : null;
    }

    [Fact]
    public void ServiceProviderExtensions_ResolvesAndActivatesViewModel()
    {
        var services = new DictionaryServiceProvider().Add(new GreetingService());

        var vm = services.ResolveViewModel<GreetingViewModel>();
        Assert.Equal("Hello, World!", vm.Message);

        var customVm = services.Activate<GreetingViewModel>("AwAUI");
        Assert.Equal("Hello, AwAUI!", customVm.Message);

        Assert.Same(services.GetRequiredService<GreetingService>(), services.GetService<GreetingService>());
        Assert.Throws<InvalidOperationException>(() => services.GetRequiredService<DetailViewModel>());
    }

    [Fact]
    public void ServiceProviderExtensions_ScopePropagatesResolvedViewModel()
    {
        var services = new DictionaryServiceProvider().Add(new GreetingService());

        var scope = services.Scope<GreetingViewModel>(vm => new AwAUI.UI.Text(vm.Message));
        scope.Apply();

        Assert.IsType<GreetingViewModel>(scope.Value);
        Assert.Same(scope.Value, DataContext.Get<GreetingViewModel>(scope.Child!));
    }

    [Fact]
    public void ViewLocator_BuildsRegisteredViewAndPropagatesDataContext()
    {
        var services = new DictionaryServiceProvider().Add(new GreetingService());
        var locator = new ViewLocator(services)
            .Register<GreetingViewModel>(vm => new AwAUI.UI.Text(vm.Message))
            .Register<DetailViewModel, Div>();

        var greetingVm = services.ResolveViewModel<GreetingViewModel>();
        var detailVm = new DetailViewModel();

        Assert.True(locator.Match(greetingVm));
        Assert.True(locator.Match(detailVm));
        Assert.False(locator.Match(42));

        var greetingNode = Assert.IsType<AwAUI.UI.Text>(locator.Build(greetingVm));
        Assert.Equal("Hello, World!", greetingNode.Content);
        Assert.Same(greetingVm, DataContext.Get<GreetingViewModel>(greetingNode));

        var detailNode = Assert.IsType<Div>(locator.Build(detailVm));
        Assert.Same(detailVm, DataContext.Get<DetailViewModel>(detailNode));

        var fallback = Assert.IsType<AwAUI.UI.Text>(locator.BuildOrFallback(123));
        Assert.Equal("123", fallback.Content);
    }

    [Fact]
    public void ViewLocator_ActivatesViewWithServiceProviderAndDelegatesToNestedLocator()
    {
        var services = new DictionaryServiceProvider().Add(new GreetingService());
        var locator = new ViewLocator(services)
            .Register<DetailViewModel, CustomGreetingView>()
            .Register(new CustomTemplateLocator());

        var vm = new DetailViewModel();
        var view = Assert.IsType<CustomGreetingView>(locator.Build(vm));
        Assert.Same(services.GetRequiredService<GreetingService>(), view.Service);
        Assert.Same(vm, DataContext.Get<DetailViewModel>(view));

        Assert.True(locator.Match("hello"));
        var div = Assert.IsType<Div>(locator.Build("hello"));
        Assert.Equal("hello", DataContext.Get<string>(div));
    }
}
