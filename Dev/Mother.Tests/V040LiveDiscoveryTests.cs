// @module: Mother.Tests.V040LiveDiscoveryTests
// @purpose: Verifies v0.4.0-alpha.1 live manifest auto-discovery (FileSystemWatcher + diff reload), orphan-free worker drain, and SSE fleet_changed push.
// @depends-on: System, System.Diagnostics, System.IO, System.Linq, System.Net, System.Net.Http, System.Net.Sockets, System.Text.Json, System.Threading, System.Threading.Tasks, Microsoft.AspNetCore.Builder, Xunit, Mother.Core, Mother.Core.Contracts, Mother.Server
// @exports: V040LiveDiscoveryTests

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Mother.Core;
using Mother.Core.Contracts;
using Mother.Server;
using Xunit;

namespace Mother.Tests;

public sealed class V040LiveDiscoveryTests
{
    [Fact]
    public async Task LiveDiscovery_DetectsHotDroppedManifest_WithoutManualReload()
    {
        using var scope = new TempWorkspaceScope();
        using var runtime = scope.CreateRuntime("--port", GetFreeTcpPort().ToString());

        var tcs = new TaskCompletionSource<FleetChangedEventDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.FleetChanged += evt =>
        {
            if (evt.AddedAppIds.Contains("greenroom", StringComparer.OrdinalIgnoreCase))
            {
                tcs.TrySetResult(evt);
            }
        };

        runtime.StartBackgroundSupervision();

        string manifestPath = Path.Combine(scope.DataDir, "manifests", "greenroom.json");
        File.WriteAllText(
            manifestPath,
            """
            {
              "schemaVersion": 2,
              "appId": "greenroom",
              "name": "Greenroom",
              "version": "0.1.0",
              "internalPort": 8420,
              "residencyMode": "cold"
            }
            """);

        FleetChangedEventDto evt = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("greenroom", evt.AddedAppIds);
        Assert.NotNull(runtime.Manifests.GetById("greenroom"));
        Assert.NotNull(runtime.Supervisor.GetSnapshot("greenroom"));

        string routesJson = Path.Combine(scope.DataDir, "http_names_routes.json");
        Assert.True(File.Exists(routesJson));
        Assert.Contains("greenroom", File.ReadAllText(routesJson));
    }

    [Fact]
    public async Task ReloadManifestsAndSyncAsync_SuppressesEventsAndLogsWhenUnchanged()
    {
        using var scope = new TempWorkspaceScope();
        using var runtime = scope.CreateRuntime();

        int eventCount = 0;
        runtime.FleetChanged += _ => Interlocked.Increment(ref eventCount);

        var diff = await runtime.ReloadManifestsAndSyncAsync("periodic_scan", forceEmit: false);
        Assert.False(diff.HasChanges);
        Assert.Equal(0, eventCount);
    }

    [Fact]
    public async Task LiveRemoval_DrainsRunningWorkerProcess_BeforeDroppingChild()
    {
        using var scope = new TempWorkspaceScope();
        string appDir = Path.Combine(scope.ProgramsDir, "sleep-worker");
        Directory.CreateDirectory(appDir);
        // Shell interpreters are blocked by ManifestValidator; use an allowlisted runtime with a contained script.
        File.WriteAllText(Path.Combine(appDir, "sleep_worker.py"), "import time\ntime.sleep(30)\n");

        string manifestPath = Path.Combine(scope.DataDir, "manifests", "sleep-worker.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        int workerPort = GetFreeTcpPort();
        File.WriteAllText(
            manifestPath,
            $$"""
            {
              "schemaVersion": 2,
              "appId": "sleep-worker",
              "name": "Sleep Worker",
              "installDir": {{JsonSerializer.Serialize(appDir)}},
              "commands": {
                "startDaemon": "python sleep_worker.py"
              },
              "internalPort": {{workerPort}},
              "residencyMode": "cold"
            }
            """);

        using var runtime = scope.CreateRuntime();
        Assert.NotNull(runtime.Manifests.GetById("sleep-worker"));
        Assert.True(runtime.Supervisor.TryStartProcess("sleep-worker", out string startMsg), startMsg);

        var snap = runtime.Supervisor.GetSnapshot("sleep-worker");
        Assert.NotNull(snap);
        Assert.NotNull(snap!.Pid);
        using Process tracked = Process.GetProcessById(snap.Pid!.Value);
        Assert.False(tracked.HasExited);

        File.Delete(manifestPath);
        var diff = await runtime.ReloadManifestsAndSyncAsync("test_remove", forceEmit: false);

        Assert.Contains("sleep-worker", diff.RemovedAppIds);
        Assert.Null(runtime.Supervisor.GetSnapshot("sleep-worker"));
        tracked.WaitForExit(4000);
        Assert.True(tracked.HasExited);
    }

    [Fact]
    public async Task SseStream_EmitsFleetChangedEvent_OnManualReload()
    {
        using var scope = new TempWorkspaceScope();
        int port = GetFreeTcpPort();
        using var runtime = scope.CreateRuntime("--port", port.ToString());

        WebApplication app = MotherWebHost.BuildWebApplication(runtime);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using HttpResponseMessage sseResp = await http.GetAsync("/api/v1/suite/events", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            Assert.Equal(HttpStatusCode.OK, sseResp.StatusCode);

            await using Stream stream = await sseResp.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);

            string? firstLine = await reader.ReadLineAsync(cts.Token);
            Assert.Equal("event: heartbeat", firstLine);

            using HttpResponseMessage reloadResp = await http.PostAsync("/api/v1/suite/apps/reload", new StringContent("{}"), cts.Token);
            Assert.Equal(HttpStatusCode.OK, reloadResp.StatusCode);

            bool sawFleetChanged = false;
            while (!cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line is null) break;
                if (line == "event: fleet_changed")
                {
                    sawFleetChanged = true;
                    break;
                }
            }
            Assert.True(sawFleetChanged, "Expected SSE stream to emit event: fleet_changed after reload.");
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
