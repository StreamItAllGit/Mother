// @module: Mother.Core.MotherRuntime
// @purpose: Central runtime facade composing Core services and vertical feature slices with coordinated shutdown and background loop.
// @depends-on: System, System.Collections.Generic, System.Linq, System.Threading, System.Threading.Tasks, Mother.Core.Configuration, Mother.Core.Contracts, Mother.Core.Diagnostics, Mother.Core.Features.Coexistence, Mother.Core.Features.Discovery, Mother.Core.Features.Doctor, Mother.Core.Features.Notifications, Mother.Core.Features.Power, Mother.Core.Features.Supervision, Mother.Core.Features.TrafficCop, Mother.Core.Ipc, Mother.Core.Persistence
// @exports: SuiteHealthDto, MotherRuntime

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Mother.Core.Configuration;
using Mother.Core.Contracts;
using Mother.Core.Diagnostics;
using Mother.Core.Features.Coexistence;
using Mother.Core.Features.Discovery;
using Mother.Core.Features.Doctor;
using Mother.Core.Features.Notifications;
using Mother.Core.Features.Power;
using Mother.Core.Features.Supervision;
using Mother.Core.Features.TrafficCop;
using Mother.Core.Ipc;
using Mother.Core.Persistence;

namespace Mother.Core;

public sealed record SuiteHealthDto(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("suiteId")] string SuiteId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("sdkVersion")] string SdkVersion,
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("uptimeSeconds")] long UptimeSeconds,
    [property: JsonPropertyName("isolatedMode")] bool IsolatedMode,
    [property: JsonPropertyName("sqliteUserVersion")] int SqliteUserVersion,
    [property: JsonPropertyName("registeredApps")] int RegisteredApps,
    [property: JsonPropertyName("warmApps")] int WarmApps,
    [property: JsonPropertyName("coldApps")] int ColdApps,
    [property: JsonPropertyName("disabledApps")] int DisabledApps
);

public sealed class MotherRuntime : IDisposable
{
    private static readonly TimeSpan PeriodicManifestScanInterval = TimeSpan.FromSeconds(30);

    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly CancellationTokenSource _bgCts = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private Task? _bgTask;
    private bool _disposed;

    public string Version { get; }
    public PathResolver Paths { get; }
    public SettingsStore Settings { get; }
    public MotherDb Db { get; }
    public MotherDiagnostics Diagnostics { get; }
    public SupervisorIpc Ipc { get; }
    public ManifestRegistryService Manifests { get; }
    public ManifestWatcherService ManifestWatcher { get; }
    public ProcessSupervisor Supervisor { get; }
    public ColdWakeCoordinator ColdWake { get; }
    public FleetScheduleEvaluator Scheduler { get; }
    public HealthPollerService Poller { get; }
    public WatchdogSchedulerService Watchdog { get; }
    public ResourceTrafficCopService TrafficCop { get; }
    public FleetCoexistenceArbitrator Coexistence { get; }
    public SecretVaultInspector Vaults { get; }
    public PowerSleepInhibitor SleepInhibitor { get; }
    public FleetPowerCoordinator Power { get; }
    public NotificationDispatcher Notifications { get; }
    public FleetDoctorService Doctor { get; }
    public LocalHttpNameRouterService HttpNameRouter { get; }

    public event Action<CoexistenceStatusDto>? ConflictsUpdated;
    public event Action<FleetChangedEventDto>? FleetChanged;

    public MotherRuntime(IReadOnlyList<string>? args = null, string? baseDirectoryOverride = null, bool skipIpcMutex = false)
    {
        Paths = new PathResolver(args, baseDirectoryOverride);
        Version = PathResolver.ReadAppVersion(Paths.BaseDirectory);
        Settings = new SettingsStore(Paths);
        Diagnostics = new MotherDiagnostics(Paths, Version);
        Diagnostics.RegisterGlobalCrashHandlers(() => Supervisor?.GetSnapshots());
        Db = new MotherDb(Paths);
        Ipc = skipIpcMutex ? null! : new SupervisorIpc(Paths);
        Manifests = new ManifestRegistryService(Paths, Settings, Diagnostics);
        ManifestWatcher = new ManifestWatcherService(Paths, Diagnostics, reason => _ = TriggerBackgroundReloadAsync(reason));
        Supervisor = new ProcessSupervisor(Paths, Settings, Diagnostics);
        Supervisor.SyncManifests(Manifests.GetAll());
        ColdWake = new ColdWakeCoordinator(Supervisor, Diagnostics);
        Poller = new HealthPollerService(Settings, Supervisor, Db, Diagnostics);
        Watchdog = new WatchdogSchedulerService(Paths, Diagnostics);
        TrafficCop = new ResourceTrafficCopService(Paths, Db, Diagnostics);
        Coexistence = new FleetCoexistenceArbitrator(Paths, Settings, Diagnostics);
        Scheduler = new FleetScheduleEvaluator(Paths, Supervisor, ColdWake, Coexistence, TrafficCop, Diagnostics);
        Vaults = new SecretVaultInspector(Paths);
        SleepInhibitor = new PowerSleepInhibitor(Paths, Diagnostics);
        Power = new FleetPowerCoordinator(Paths, Settings, SleepInhibitor, Diagnostics);
        Notifications = new NotificationDispatcher(Paths, Db, Diagnostics, Settings);
        Doctor = new FleetDoctorService(Paths, Db, Diagnostics, Version);
        HttpNameRouter = new LocalHttpNameRouterService(Paths, Settings, Manifests, Diagnostics);
    }

    public int ResolveListenPort() =>
        Paths.Options.PortOverride ?? Settings.GetCurrent().Port;

    public SuiteHealthDto GetSuiteHealth()
    {
        var apps = Manifests.GetAll();
        return new SuiteHealthDto(
            Status: "ok",
            SuiteId: "mother",
            Version: Version,
            SdkVersion: MotherBuildConstants.SdkVersion,
            Pid: Environment.ProcessId,
            UptimeSeconds: Math.Max(0, (long)(DateTime.UtcNow - _startedUtc).TotalSeconds),
            IsolatedMode: Paths.IsIsolatedOverride,
            SqliteUserVersion: Db.GetUserVersion(),
            RegisteredApps: apps.Count,
            WarmApps: apps.Count(a => a.ResidencyMode == "warm"),
            ColdApps: apps.Count(a => a.ResidencyMode == "cold"),
            DisabledApps: apps.Count(a => a.ResidencyMode == "disabled"));
    }

    public void StartBackgroundSupervision()
    {
        if (_bgTask is not null) return;
        Ipc?.StartCommandListener();
        HttpNameRouter.SyncWithSettings(ResolveListenPort());
        ManifestWatcher.Start();
        _bgTask = Task.Run(() => BackgroundLoopAsync(_bgCts.Token), _bgCts.Token);
    }

    public async Task<ManifestReloadDiff> ReloadManifestsAndSyncAsync(
        string reason,
        bool forceEmit = false,
        CancellationToken ct = default)
    {
        if (_disposed)
        {
            var current = Manifests.GetAll();
            return new ManifestReloadDiff(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), current, false);
        }

        await _reloadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ManifestReloadDiff diff = Manifests.ReloadWithDiff(logWhenUnchanged: forceEmit);
            if (diff.HasChanges || forceEmit)
            {
                await Supervisor.SyncManifestsAsync(diff.CurrentApps, ct).ConfigureAwait(false);
                HttpNameRouter.WriteRoutesManifest(ResolveListenPort());
                FleetChanged?.Invoke(new FleetChangedEventDto(
                    Reason: reason,
                    RegisteredCount: diff.CurrentApps.Count,
                    AddedAppIds: diff.AddedAppIds,
                    RemovedAppIds: diff.RemovedAppIds,
                    UpdatedAppIds: diff.UpdatedAppIds,
                    DetectedAtUtc: DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")));
            }
            return diff;
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private async Task TriggerBackgroundReloadAsync(string reason)
    {
        if (_disposed || _bgCts.IsCancellationRequested) return;
        try
        {
            await ReloadManifestsAndSyncAsync(reason, forceEmit: false, _bgCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation during shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Expected race when runtime is disposing.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Log("WARN", "mother", "Discovery", $"Live manifest reload error ({reason}): {ex.Message}");
        }
    }

    public DoctorReportDto RunDoctor()
    {
        var manifests = Manifests.GetAll();
        var locks = TrafficCop.GetCurrentLocks(manifests);
        return Doctor.RunChecks(manifests, locks, Watchdog.IsRegistered());
    }

    private async Task BackgroundLoopAsync(CancellationToken ct)
    {
        using var hb = new CancellationTokenSource();
        var heartbeat = Diagnostics.CreateHeartbeat("FleetSupervision");
        long tick = 0;
        DateTime lastManifestScanUtc = DateTime.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                tick++;
                if ((DateTime.UtcNow - lastManifestScanUtc) >= PeriodicManifestScanInterval)
                {
                    lastManifestScanUtc = DateTime.UtcNow;
                    await ReloadManifestsAndSyncAsync("periodic_scan", forceEmit: false, ct).ConfigureAwait(false);
                }

                var manifests = Manifests.GetAll();
                await Poller.PollOnceAsync(manifests, ct).ConfigureAwait(false);
                var apps = Supervisor.GetSnapshots();
                var locks = TrafficCop.GetCurrentLocks(manifests);
                int liveLocks = locks.Count(l => l.Status == "live");
                Power.EvaluateTick(apps, liveLocks, Watchdog.IsRegistered());
                ConflictsUpdated?.Invoke(Coexistence.Evaluate(apps, locks));
                await Scheduler.EvaluateDueSchedulesAsync(manifests, ct).ConfigureAwait(false);
                await ColdWake.EvaluateIdleHibernationAsync(manifests, Supervisor.GetSnapshots(), ct).ConfigureAwait(false);
                heartbeat.ReportProgress(tick, Math.Max(1, manifests.Count), $"{apps.Count(a => a.IsOnline)} online");
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Diagnostics.Log("WARN", "mother", "SupervisionLoop", $"Background tick error: {ex.Message}");
            }

            try
            {
                await Task.Delay(Poller.GetPollIntervalMs(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ManifestWatcher.Dispose();
        _bgCts.Cancel();
        try
        {
            _bgTask?.Wait(1000);
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation when stopping background supervision loop.
        }
        catch (AggregateException ex)
        {
            foreach (Exception inner in ex.Flatten().InnerExceptions)
            {
                if (inner is not OperationCanceledException)
                {
                    Diagnostics.Log("WARN", "mother", "Shutdown", $"Background supervision loop ended with error: {inner.Message}");
                }
            }
        }
        _bgCts.Dispose();
        try
        {
            Supervisor.StopAllAsync().Wait(1500);
        }
        catch (OperationCanceledException)
        {
            // Expected if child shutdown drain was cancelled during runtime dispose.
        }
        catch (AggregateException ex)
        {
            foreach (Exception inner in ex.Flatten().InnerExceptions)
            {
                if (inner is not OperationCanceledException)
                {
                    Diagnostics.Log("WARN", "mother", "Shutdown", $"Child process drain warning during dispose: {inner.Message}");
                }
            }
        }
        Supervisor.Dispose();
        HttpNameRouter.Dispose();
        SleepInhibitor.Dispose();
        Ipc?.Dispose();
        _reloadGate.Dispose();
    }
}
