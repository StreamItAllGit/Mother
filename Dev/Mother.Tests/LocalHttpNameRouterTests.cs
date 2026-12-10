// @module: Mother.Tests.LocalHttpNameRouterTests
// @purpose: Verifies opt-in LocalHttpNameRouterService manifest generation, settings persistence, isolation guard, and router script discovery.
// @depends-on: System.IO, System.Text.Json, Xunit, Mother.Core
// @exports: LocalHttpNameRouterTests

using System.IO;
using System.Text.Json;
using Mother.Core;
using Xunit;

namespace Mother.Tests;

public sealed class LocalHttpNameRouterTests
{
    [Fact]
    public void HttpNameRouter_WritesRoutesManifestAndRespectsIsolatedGuard()
    {
        using var scope = new TempWorkspaceScope();
        string scriptsDir = Path.Combine(scope.RootDir, "scripts");
        Directory.CreateDirectory(scriptsDir);
        string srcScript = Path.Combine(TempWorkspaceScope.ResolveDevRoot(), "scripts", "http_name_router.py");
        File.Copy(srcScript, Path.Combine(scriptsDir, "http_name_router.py"), overwrite: true);

        string manifestsDir = Path.Combine(scope.DataDir, "manifests");
        Directory.CreateDirectory(manifestsDir);
        File.WriteAllText(
            Path.Combine(manifestsDir, "demo-web.manifest.json"),
            """
            {
              "schemaVersion": 2,
              "appId": "demoweb",
              "name": "Demo Web",
              "internalPort": 5399,
              "residencyMode": "warm"
            }
            """);

        using var runtime = scope.CreateRuntime();
        var next = runtime.Settings.GetCurrent();
        next.ShouldEnableLocalHttpNames = true;
        next.LocalHttpNamesPort = 8080;
        runtime.Settings.Save(next);

        runtime.HttpNameRouter.SyncWithSettings(runtime.ResolveListenPort());

        var status = runtime.HttpNameRouter.GetStatus(runtime.ResolveListenPort());
        Assert.True(status.Enabled);
        Assert.False(status.Running);
        Assert.True(status.ScriptFound);
        Assert.Equal(8080, status.Port);
        Assert.Contains("http://mother.localhost:8080/", status.Urls);
        Assert.Contains("http://demoweb.localhost:8080/", status.Urls);

        string routesJson = Path.Combine(scope.DataDir, "http_names_routes.json");
        Assert.True(File.Exists(routesJson));
        using var doc = JsonDocument.Parse(File.ReadAllText(routesJson));
        Assert.Equal(5100, doc.RootElement.GetProperty("motherPort").GetInt32());
        Assert.Equal("demoweb", doc.RootElement.GetProperty("apps")[0].GetProperty("appId").GetString());
    }
}
