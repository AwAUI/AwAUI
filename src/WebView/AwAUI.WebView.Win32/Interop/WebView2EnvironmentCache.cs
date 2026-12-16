using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.WebView.Win32.Interop;

internal sealed class WebView2EnvironmentCache
{
    readonly object _gate = new();
    readonly Dictionary<EnvironmentKey, Entry> _entries = new();
    readonly Action<IntPtr> _addRef;
    readonly Action<IntPtr> _release;

    internal WebView2EnvironmentCache(Action<IntPtr> addRef, Action<IntPtr> release)
    {
        _addRef = addRef ?? throw new ArgumentNullException(nameof(addRef));
        _release = release ?? throw new ArgumentNullException(nameof(release));
    }

    internal async Task<Lease> AcquireAsync(
        string? userDataFolder,
        Func<Task<IntPtr>> createEnvironment,
        CancellationToken cancellationToken,
        string? optionsKey = null)
    {
        if (createEnvironment is null) throw new ArgumentNullException(nameof(createEnvironment));
        cancellationToken.ThrowIfCancellationRequested();

        string folder = NormalizeUserDataFolder(userDataFolder) ?? string.Empty;
        // Environments sharing a folder must be created with identical options (e.g. custom schemes),
        // so the options are part of the key instead of silently reusing a mismatched environment.
        var key = new EnvironmentKey(Thread.CurrentThread, folder, optionsKey ?? string.Empty);
        Entry entry;
        bool startCreation;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out entry!))
            {
                startCreation = false;
            }
            else
            {
                entry = new Entry(key);
                _entries.Add(key, entry);
                startCreation = true;
            }
            entry.LeaseCount++;
        }

        if (startCreation)
            _ = CompleteCreationAsync(entry, createEnvironment);

        try
        {
            IntPtr environment = await entry.Completion.Task.WaitAsync(cancellationToken);
            _addRef(environment);
            return new Lease(this, entry, environment);
        }
        catch
        {
            ReleaseReservation(entry);
            throw;
        }
    }

    async Task CompleteCreationAsync(Entry entry, Func<Task<IntPtr>> createEnvironment)
    {
        IntPtr environment;
        try
        {
            environment = await createEnvironment();
            if (environment == IntPtr.Zero)
                throw new InvalidOperationException("WebView2 environment creation returned a null COM pointer.");
        }

        catch (Exception exception)
        {
            lock (_gate)
            {
                entry.IsCompleted = true;
                if (_entries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
                    _entries.Remove(entry.Key);
            }
            entry.Completion.TrySetException(exception);
            return;
        }

        bool releaseEnvironment;
        lock (_gate)
        {
            entry.Environment = environment;
            entry.IsCompleted = true;
            releaseEnvironment = entry.LeaseCount == 0;
            if (releaseEnvironment)
            {
                _entries.Remove(entry.Key);
                entry.Environment = IntPtr.Zero;
            }
        }

        entry.Completion.TrySetResult(environment);
        if (releaseEnvironment)
            _release(environment);
    }

    internal static string? NormalizeUserDataFolder(string? userDataFolder) =>
        string.IsNullOrWhiteSpace(userDataFolder)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));

    void ReleaseReservation(Entry entry)
    {
        IntPtr cachedEnvironment = IntPtr.Zero;
        lock (_gate)
        {
            entry.LeaseCount--;
            if (entry.LeaseCount == 0 && entry.IsCompleted)
            {
                if (_entries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
                    _entries.Remove(entry.Key);
                cachedEnvironment = entry.Environment;
                entry.Environment = IntPtr.Zero;
            }
        }

        if (cachedEnvironment != IntPtr.Zero)
            _release(cachedEnvironment);
    }

    void ReleaseLease(Entry entry, IntPtr environment)
    {
        _release(environment);
        ReleaseReservation(entry);
    }

    internal sealed class Entry
    {
        internal Entry(EnvironmentKey key)
        {
            Key = key;
            _ = Completion.Task.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        internal EnvironmentKey Key { get; }
        internal TaskCompletionSource<IntPtr> Completion { get; } = new();
        internal int LeaseCount { get; set; }
        internal IntPtr Environment { get; set; }
        internal bool IsCompleted { get; set; }
    }

    internal readonly struct EnvironmentKey : IEquatable<EnvironmentKey>
    {
        readonly Thread _thread;
        readonly string _userDataFolder;
        readonly string _optionsKey;

        internal EnvironmentKey(Thread thread, string userDataFolder, string optionsKey)
        {
            _thread = thread;
            _userDataFolder = userDataFolder;
            _optionsKey = optionsKey;
        }

        public bool Equals(EnvironmentKey other) =>
            ReferenceEquals(_thread, other._thread)
            && StringComparer.OrdinalIgnoreCase.Equals(_userDataFolder, other._userDataFolder)
            && StringComparer.Ordinal.Equals(_optionsKey, other._optionsKey);

        public override bool Equals(object? obj) => obj is EnvironmentKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(
                RuntimeHelpers.GetHashCode(_thread),
                StringComparer.OrdinalIgnoreCase.GetHashCode(_userDataFolder),
                StringComparer.Ordinal.GetHashCode(_optionsKey));
    }

    internal sealed class Lease : IDisposable
    {
        readonly WebView2EnvironmentCache _owner;
        readonly Entry _entry;
        IntPtr _environment;

        internal Lease(WebView2EnvironmentCache owner, Entry entry, IntPtr environment)
        {
            _owner = owner;
            _entry = entry;
            _environment = environment;
        }

        internal IntPtr Environment => _environment;

        public void Dispose()
        {
            IntPtr environment = Interlocked.Exchange(ref _environment, IntPtr.Zero);
            if (environment != IntPtr.Zero)
                _owner.ReleaseLease(_entry, environment);
        }
    }
}
