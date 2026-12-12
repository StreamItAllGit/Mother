// @module: Mother.Tests.V040SecurityAndValidationTests
// @purpose: Verifies v0.4.0-alpha.2 ManifestValidator rules, fail-closed registry/launch enforcement, {port} placeholder expansion, and the loopback CSRF guard.
// @depends-on: System, System.IO, System.Linq, System.Net, System.Net.Http, System.Net.Sockets, System.Text, System.Threading.Tasks, Microsoft.AspNetCore.Builder, Microsoft.AspNetCore.Http, Xunit, Mother.Core, Mother.Core.Configuration, Mother.Core.Contracts, Mother.Core.Features.Discovery, Mother.Core.Features.Supervision, Mother.Server, Mother.Server.Middleware
// @exports: V040SecurityAndValidationTests

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Mother.Core.Configuration;
using Mother.Core.Contracts;
using Mother.Core.Features.Discovery;
using Mother.Core.Features.Supervision;
using Mother.Server;
using Mother.Server.Middleware;
using Xunit;

namespace Mother.Tests;

public sealed class V040SecurityAndValidationTests
{
    private const int MotherPort = 5100;

    [Theory]
    [InlineData("greenroom", true)]
    [InlineData("demo-worker", true)]
    [InlineData("a", true)]
    [InlineData("Greenroom", false)]
    [InlineData("-leading", false)]
    [InlineData("trailing-", false)]
    [InlineData("dot.name", false)]
    [InlineData("../escape", false)]
    [InlineData("under_score", false)]
    public void AppId_MustBeLowercaseSlug(string appId, bool expected)
    {
        Assert.Equal(expected, ManifestValidator.IsValidAppId(appId));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(8420, true)]
    [InlineData(80, false)]
    [InlineData(1023, false)]
    [InlineData(MotherPort, false)]
    public void InternalPort_RejectsPrivilegedAndProxyLoop(int port, bool expected)
    {
        var entry = new SisterAppEntry { AppId = "demo-worker", Name = "Demo", InternalPort = port };
        Assert.Equal(expected, ManifestValidator.Validate(entry, MotherPort).IsValid);
    }

    [Theory]
    [InlineData("app\\Worker.exe", null, true)]
    [InlineData("scripts/run_worker.bat", "serve --no-tray", true)]
    [InlineData("..\\..\\Windows\\System32\\calc.exe", null, false)]
    [InlineData("C:\\Windows\\System32\\cmd.exe", null, false)]
    [InlineData("powershell.exe", null, false)]
    [InlineData("tools\\setup.ps1", null, false)]
    [InlineData("scripts/run_worker.bat", "serve & calc", false)]
    [InlineData("scripts/run_worker.bat", "serve (x)", false)]
    [InlineData("app\\Worker.exe", "--name a|b", false)]
    public void Executable_MustBeContainedAndShellFree(string executable, string? startArgs, bool expected)
    {
        string installDir = Path.Combine(Path.GetTempPath(), "mother-validator", "demo-worker");
        var entry = new SisterAppEntry
        {
            AppId = "demo-worker",
            Name = "Demo",
            InstallDir = installDir,
            Executable = executable,
            Commands = startArgs is null ? null : new SisterCommandsEntry($"{executable} {startArgs}", null, null, null, null)
        };

        ManifestValidationResult verdict = ManifestValidator.Validate(entry, MotherPort);
        Assert.True(expected == verdict.IsValid, verdict.Summary);
    }

    [Theory]
    [InlineData("python server.py --serve", true)]
    [InlineData("node dist\\main.js", true)]
    [InlineData("dotnet Worker.dll", true)]
    [InlineData("cmd /c server.bat", false)]
    [InlineData("perl server.pl", false)]
    [InlineData("python", false)]
    [InlineData("python ..\\..\\elsewhere\\evil.py", false)]
    [InlineData("python server.py > out.txt", false)]
    public void StartCommand_AllowsOnlyRuntimeAllowlistWithContainedScript(string startDaemon, bool expected)
    {
        string installDir = Path.Combine(Path.GetTempPath(), "mother-validator", "py-worker");
        var entry = new SisterAppEntry
        {
            AppId = "py-worker",
            Name = "Py",
            InstallDir = installDir,
            Commands = new SisterCommandsEntry(startDaemon, null, null, null, null)
        };

        ManifestValidationResult verdict = ManifestValidator.Validate(entry, MotherPort);
        Assert.True(expected == verdict.IsValid, verdict.Summary);
    }

    [Fact]
    public void Registry_RejectsUnsafeManifests_AndKeepsSafeOnes()
    {
        using var scope = new TempWorkspaceScope();
        int port = GetFreeTcpPort();
        string manifests = Path.Combine(scope.DataDir, "manifests");
        Directory.CreateDirectory(manifests);
        WriteManifest(manifests, "safe.json", """{ "schemaVersion": 2, "appId": "safe-app", "internalPort": 8420 }""");
        WriteManifest(manifests, "loop.json", $$"""{ "schemaVersion": 2, "appId": "loop-app", "internalPort": {{port}} }""");
        WriteManifest(manifests, "priv.json", """{ "schemaVersion": 2, "appId": "priv-app", "internalPort": 80 }""");
        WriteManifest(manifests, "badid.json", """{ "schemaVersion": 2, "appId": "bad.id", "internalPort": 8421 }""");
        WriteManifest(manifests, "shell.json", """{ "schemaVersion": 2, "appId": "shell-app", "internalPort": 8422, "executable": "C:\\Windows\\System32\\cmd.exe" }""");

        using var runtime = scope.CreateRuntime("--port", port.ToString());
        string[] ids = runtime.Manifests.GetAll().Select(a => a.AppId).ToArray();

        Assert.Contains("safe-app", ids);
        Assert.DoesNotContain("loop-app", ids);
        Assert.DoesNotContain("priv-app", ids);
        Assert.DoesNotContain("bad.id", ids);
        Assert.DoesNotContain("shell-app", ids);
    }

    [Fact]
    public void LaunchBuilder_FailsClosedOnUnsafeManifest_AndHardensBatchWrapper()
    {
        using var scope = new TempWorkspaceScope();
        var resolver = new PathResolver(new[] { "--data-dir", scope.DataDir }, scope.BaseDir);
        string installDir = Path.Combine(scope.ProgramsDir, "redroom");
        Directory.CreateDirectory(installDir);
        File.WriteAllText(Path.Combine(installDir, "start.bat"), "@echo off\r\n");

        var safe = new SisterAppEntry
        {
            AppId = "redroom",
            Name = "Redroom",
            InstallDir = installDir,
            Executable = "start.bat",
            WorkerArgs = new[] { "--managed-by-suite", "--port", "{port}" },
            InternalPort = 5180
        };
        var psi = WorkerLaunchCommandBuilder.BuildStartInfo(safe, resolver, 5180, MotherPort, out _, out string reason);
        Assert.True(psi is not null, reason);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), psi!.FileName);
        Assert.Equal(new[] { "/d", "/c" }, psi.ArgumentList.Take(2));
        Assert.Contains("5180", psi.ArgumentList);
        Assert.DoesNotContain("{port}", psi.ArgumentList);
        Assert.Single(psi.ArgumentList, a => a == "--port");

        var injected = safe with { WorkerArgs = new[] { "--name", "x&calc" } };
        Assert.Null(WorkerLaunchCommandBuilder.BuildStartInfo(injected, resolver, 5180, MotherPort, out _, out string blocked));
        Assert.StartsWith("Launch blocked by manifest validation", blocked);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5100", true)]
    [InlineData("http://localhost:5100", true)]
    [InlineData("http://greenroom.localhost", true)]
    [InlineData("http://100.101.102.103:5100", true)]
    [InlineData("https://mother-node.example.ts.net:5100", true)]
    [InlineData("http://mother-node:5100", true)]
    [InlineData("https://evil.example.com", false)]
    [InlineData("http://192.168.1.50:5100", false)]
    [InlineData("null", false)]
    [InlineData("file://", false)]
    public void CsrfGuard_TrustsOnlyLocalOrigins(string origin, bool expected)
    {
        var headers = new HeaderDictionary { ["Origin"] = origin };
        Assert.Equal(expected, LoopbackCsrfGuardMiddleware.IsTrustedRequest(headers, out _));
    }

    [Fact]
    public void CsrfGuard_RejectsCrossSiteFetchWithoutOrigin_AndAllowsHeaderlessClients()
    {
        Assert.False(LoopbackCsrfGuardMiddleware.IsTrustedRequest(new HeaderDictionary { ["Sec-Fetch-Site"] = "cross-site" }, out _));
        Assert.True(LoopbackCsrfGuardMiddleware.IsTrustedRequest(new HeaderDictionary { ["Sec-Fetch-Site"] = "same-origin" }, out _));
        Assert.True(LoopbackCsrfGuardMiddleware.IsTrustedRequest(new HeaderDictionary(), out _));
    }

    [Fact]
    public async Task CsrfGuard_BlocksCrossOriginSettingsWrite_OnLiveHost()
    {
        using var scope = new TempWorkspaceScope();
        int port = GetFreeTcpPort();
        using var runtime = scope.CreateRuntime("--port", port.ToString());
        WebApplication app = MotherWebHost.BuildWebApplication(runtime);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            int before = runtime.Settings.GetCurrent().IdleTimeoutMinutes;

            using var evil = new HttpRequestMessage(HttpMethod.Put, "/api/v1/suite/settings")
            {
                Content = new StringContent("""{ "idleTimeoutMinutes": 42 }""", Encoding.UTF8, "application/json")
            };
            evil.Headers.Add("Origin", "https://evil.example.com");
            HttpResponseMessage evilResp = await http.SendAsync(evil);
            Assert.Equal(HttpStatusCode.Forbidden, evilResp.StatusCode);
            Assert.Contains(LoopbackCsrfGuardMiddleware.ErrorCode, await evilResp.Content.ReadAsStringAsync());
            Assert.Equal(before, runtime.Settings.GetCurrent().IdleTimeoutMinutes);

            using var local = new HttpRequestMessage(HttpMethod.Put, "/api/v1/suite/settings")
            {
                Content = new StringContent("""{ "idleTimeoutMinutes": 42 }""", Encoding.UTF8, "application/json")
            };
            local.Headers.Add("Origin", $"http://127.0.0.1:{port}");
            HttpResponseMessage localResp = await http.SendAsync(local);
            Assert.Equal(HttpStatusCode.OK, localResp.StatusCode);
            Assert.Equal(42, runtime.Settings.GetCurrent().IdleTimeoutMinutes);

            HttpResponseMessage readResp = await http.GetAsync("/api/v1/suite/health");
            Assert.Equal(HttpStatusCode.OK, readResp.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static void WriteManifest(string dir, string name, string json) =>
        File.WriteAllText(Path.Combine(dir, name), json);

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
