// @module: Mother.Core.Features.Discovery.ManifestWatcherService
// @purpose: Debounced FileSystemWatcher for data/manifests and ProgramsRoot so newly installed or removed sister apps trigger live reloads without restart.
// @depends-on: System, System.Collections.Generic, System.IO, System.Security, System.Threading, Mother.Core.Configuration, Mother.Core.Diagnostics
// @exports: ManifestWatcherService

using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Threading;
using Mother.Core.Configuration;
using Mother.Core.Diagnostics;

namespace Mother.Core.Features.Discovery;

public sealed class ManifestWatcherService : IDisposable
{
    private const int DefaultDebounceMs = 500;

    private readonly object _sync = new();
    private readonly PathResolver _paths;
    private readonly MotherDiagnostics _diag;
    private readonly Action<string> _onChanged;
    private readonly int _debounceMs;
    private readonly List<FileSystemWatcher> _watchers = new();
    private Timer? _debounceTimer;
    private string _pendingReason = "filesystem_change";
    private bool _started;
    private bool _disposed;

    public ManifestWatcherService(
        PathResolver paths,
        MotherDiagnostics diag,
        Action<string> onChanged,
        int debounceMs = DefaultDebounceMs)
    {
        _paths = paths;
        _diag = diag;
        _onChanged = onChanged;
        _debounceMs = Math.Clamp(debounceMs, 50, 5000);
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _started) return;
            _started = true;
            _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);

            TryAttachWatcher(
                _paths.ManifestsDirectory,
                filter: "*.json",
                includeSubdirectories: false,
                reasonPrefix: "manifests_dir");

            TryAttachWatcher(
                _paths.ProgramsRoot,
                filter: "*",
                includeSubdirectories: true,
                reasonPrefix: "programs_root",
                filterEventPath: IsRelevantProgramsRootPath);
        }
    }

    private void TryAttachWatcher(
        string directory,
        string filter,
        bool includeSubdirectories,
        string reasonPrefix,
        Func<string?, bool>? filterEventPath = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(directory, filter)
            {
                IncludeSubdirectories = includeSubdirectories,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };

            void HandleChange(string? fullPath, string op)
            {
                if (filterEventPath is not null && !filterEventPath(fullPath))
                {
                    return;
                }
                ScheduleReload($"{reasonPrefix}:{op}");
            }

            watcher.Created += (_, e) => HandleChange(e.FullPath, "created");
            watcher.Changed += (_, e) => HandleChange(e.FullPath, "changed");
            watcher.Deleted += (_, e) => HandleChange(e.FullPath, "deleted");
            watcher.Renamed += (_, e) =>
            {
                if (filterEventPath is null || filterEventPath(e.FullPath) || filterEventPath(e.OldFullPath))
                {
                    ScheduleReload($"{reasonPrefix}:renamed");
                }
            };
            watcher.Error += (_, e) =>
            {
                _diag.Log("WARN", "mother", "Discovery", $"Manifest watcher error on '{directory}': {e.GetException()?.Message ?? "unknown"}");
                ScheduleReload($"{reasonPrefix}:buffer_overflow");
            };

            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            _diag.Log("WARN", "mother", "Discovery", $"Could not attach FileSystemWatcher to '{directory}': {ex.Message}");
        }
    }

    private bool IsRelevantProgramsRootPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string name = Path.GetFileName(fullPath);
        if (string.Equals(name, "suite.manifest.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "mother.manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(fullPath));
            string normPrograms = Path.GetFullPath(_paths.ProgramsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parent is not null && string.Equals(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), normPrograms, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        return false;
    }

    private void ScheduleReload(string reason)
    {
        lock (_sync)
        {
            if (_disposed || _debounceTimer is null) return;
            _pendingReason = reason;
            _debounceTimer.Change(_debounceMs, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed(object? _)
    {
        string reason;
        lock (_sync)
        {
            if (_disposed) return;
            reason = _pendingReason;
        }

        try
        {
            _onChanged(reason);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _diag.Log("WARN", "mother", "Discovery", $"Manifest watcher callback failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;

            foreach (FileSystemWatcher watcher in _watchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // Ignore watcher teardown races so directory handles are released promptly.
                }
            }
            _watchers.Clear();
        }
    }
}
