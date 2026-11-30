using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AwAUI.UI;

namespace AwAUI.Mvvm;

/// <summary>
/// Helpers for resolving ViewModels, services, and components from an <see cref="IServiceProvider"/>
/// without taking a dependency on any external DI container package.
/// </summary>
public static class ServiceProviderExtensions
{
    /// <summary>Gets a service of type <typeparamref name="T"/>, or <c>null</c> when not registered.</summary>
    public static T? GetService<T>(this IServiceProvider provider) where T : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        return provider.GetService(typeof(T)) as T;
    }

    /// <summary>Gets a required service of type <paramref name="serviceType"/>, throwing when missing.</summary>
    public static object GetRequiredService(this IServiceProvider provider, Type serviceType)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (serviceType is null) throw new ArgumentNullException(nameof(serviceType));
        return provider.GetService(serviceType)
            ?? throw new InvalidOperationException($"No service for type '{serviceType.FullName}' has been registered.");
    }

    /// <summary>Gets a required service of type <typeparamref name="T"/>, throwing when missing.</summary>
    public static T GetRequiredService<T>(this IServiceProvider provider) where T : class
        => (T)GetRequiredService(provider, typeof(T));

    /// <summary>
    /// Activates <typeparamref name="T"/> by resolving constructor parameters from <paramref name="provider"/>
    /// and any explicit <paramref name="parameters"/>.
    /// </summary>
    public static T Activate<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(
        this IServiceProvider provider, params object?[] parameters) where T : class
        => (T)Activate(provider, typeof(T), parameters);

    /// <summary>
    /// Activates <paramref name="instanceType"/> by selecting the greediest public constructor whose parameters
    /// can be satisfied from <paramref name="parameters"/>, <paramref name="provider"/>, or default values.
    /// </summary>
    public static object Activate(
        this IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type instanceType,
        params object?[] parameters)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (instanceType is null) throw new ArgumentNullException(nameof(instanceType));
        parameters ??= Array.Empty<object?>();

        var constructors = instanceType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        if (constructors.Length == 0)
            throw new InvalidOperationException($"Type '{instanceType.FullName}' has no public constructors.");

        Array.Sort(constructors, static (a, b) => b.GetParameters().Length.CompareTo(a.GetParameters().Length));

        foreach (var ctor in constructors)
        {
            if (TryResolveArguments(provider, ctor.GetParameters(), parameters, out object?[] args))
                return ctor.Invoke(args);
        }

        throw new InvalidOperationException(
            $"Unable to activate type '{instanceType.FullName}': no public constructor could be satisfied from the service provider.");
    }

    /// <summary>
    /// Resolves a ViewModel of type <typeparamref name="T"/> from <paramref name="provider"/>, falling back to
    /// constructor activation via <see cref="Activate{T}"/> when the ViewModel is not directly registered.
    /// </summary>
    public static T ResolveViewModel<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(
        this IServiceProvider provider, params object?[] parameters) where T : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (parameters is { Length: 0 } && provider.GetService(typeof(T)) is T registered)
            return registered;
        return Activate<T>(provider, parameters);
    }

    /// <summary>
    /// Resolves a ViewModel of type <paramref name="viewModelType"/> from <paramref name="provider"/>, falling back
    /// to constructor activation when the ViewModel is not directly registered.
    /// </summary>
    public static object ResolveViewModel(
        this IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type viewModelType,
        params object?[] parameters)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (viewModelType is null) throw new ArgumentNullException(nameof(viewModelType));
        if (parameters is { Length: 0 } && provider.GetService(viewModelType) is { } registered)
            return registered;
        return Activate(provider, viewModelType, parameters);
    }

    /// <summary>
    /// Resolves <typeparamref name="TViewModel"/> and wraps the node produced by <paramref name="build"/> in a
    /// <see cref="DataContextScope"/>.
    /// </summary>
    public static DataContextScope Scope<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TViewModel>(
        this IServiceProvider provider, Func<TViewModel, Node> build) where TViewModel : class
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (build is null) throw new ArgumentNullException(nameof(build));
        var vm = ResolveViewModel<TViewModel>(provider);
        return new DataContextScope { Value = vm, Child = build(vm) };
    }

    static bool TryResolveArguments(
        IServiceProvider provider,
        ParameterInfo[] paramInfos,
        object?[] explicitArgs,
        out object?[] resolved)
    {
        resolved = new object?[paramInfos.Length];
        var used = new bool[explicitArgs.Length];

        for (int i = 0; i < paramInfos.Length; i++)
        {
            var p = paramInfos[i];
            Type pType = p.ParameterType;

            int match = FindExplicitMatch(pType, explicitArgs, used);
            if (match >= 0)
            {
                used[match] = true;
                resolved[i] = explicitArgs[match];
                continue;
            }

            object? service = provider.GetService(pType);
            if (service is not null)
            {
                resolved[i] = service;
                continue;
            }

            if (p.HasDefaultValue)
            {
                resolved[i] = p.DefaultValue;
                continue;
            }

            return false;
        }

        // Reject constructors that leave explicit arguments unused so callers get predictable overload selection.
        for (int j = 0; j < used.Length; j++)
        {
            if (!used[j]) return false;
        }

        return true;
    }

    static int FindExplicitMatch(Type parameterType, object?[] explicitArgs, bool[] used)
    {
        for (int i = 0; i < explicitArgs.Length; i++)
        {
            if (used[i]) continue;
            var arg = explicitArgs[i];
            if (arg is null)
            {
                if (!parameterType.IsValueType || Nullable.GetUnderlyingType(parameterType) is not null)
                    return i;
            }
            else if (parameterType.IsInstanceOfType(arg))
            {
                return i;
            }
        }
        return -1;
    }
}
