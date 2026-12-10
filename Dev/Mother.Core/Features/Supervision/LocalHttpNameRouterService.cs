// @module: Mother.Core.Features.Supervision.LocalHttpNameRouterService
// @purpose: Opt-in lifecycle manager for the bundled stdlib Python HTTP named-subdomain router (`http://<appId>.localhost`).
// @depends-on: System, System.Collections.Generic, System.Diagnostics, System.IO, System.Linq, System.Net.Sockets, System.Text.Json, System.Text.Json.Serialization, Mother.Core.Configuration, Mother.Core.Diagnostics, Mother.Core.Features.Discovery
// @exports: LocalHttpNamesStatusDto, LocalHttpNameRouterService

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mother.Core.Configuration;
using Mother.Core.Diagnostics;
using Mother.Core.Features.Discovery;

namespace Mother.Core.Features.Supervision;

public sealed record LocalHttpNamesStatusDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("running")] bool Running,
    [property: JsonPropertyName("bindHost")] string BindHost,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("scriptFound")] bool ScriptFound,
    [property: JsonPropertyName("pythonFound")] bool PythonFound,
    [property: JsonPropertyName("routesCount")] int RoutesCount,
    [property: JsonPropertyName("urls")] IReadOnlyList<string> Urls,
    [property: JsonPropertyName("message")] string Message
);

public sealed class LocalHttpNameRouterService : IDisposable
{
    private readonly object _sync = new();
    private readonly PathResolver _paths;
    private readonly SettingsStore _settings;
    private readonly ManifestRegistryService _manifests;
    private readonly MotherDiagnostics _diag;
    private Process? _process;
    private string _lastMessage = "Disabled in Mother settings.";

    public LocalHttpNameRouterService(
        PathResolver paths,
        SettingsStore settings,
        ManifestRegistryService manifests,
        MotherDiagnostics diag)
    {
        _paths = paths;
        _settings = settings;
        _manifests = manifests;
        _diag = diag;
    }

    public string WriteRoutesManifest(int motherPort)
    {
        string routesPath = Path.Combine(_paths.DataDirectory, "http_names_routes.json");
        var entries = _manifests.GetAll()
            .Where(m => m.InternalPort > 0)
            .Select(m => new { appId = m.AppId.ToLowerInvariant(), name = m.Name, port = m.InternalPort })
            .ToArray();
        var payload = new { motherPort, apps = entries };
        Directory.CreateDirectory(_paths.DataDirectory);
        File.WriteAllText(routesPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return routesPath;
    }

    public LocalHttpNamesStatusDto GetStatus(int motherPort)
    {
        MotherSettings cfg = _settings.GetCurrent();
        int port = cfg.LocalHttpNamesPort;
        string? scriptPath = ResolveRouterScriptPath();
        string? pythonPath = ResolvePythonExecutable();
        var apps = _manifests.GetAll().Where(m => m.InternalPort > 0).ToList();
        string suffix = port == 80 ? string.Empty : $":{port}";
        var urls = new List<string> { $"http://mother.localhost{suffix}/" };
        urls.AddRange(apps.Select(a => $"http://{a.AppId.ToLowerInvariant()}.localhost{suffix}/"));

        lock (_sync)
        {
            bool running = _process is { HasExited: false };
            return new LocalHttpNamesStatusDto(
                Enabled: cfg.ShouldEnableLocalHttpNames,
                Running: running,
                BindHost: "127.0.0.1",
                Port: port,
                ScriptFound: scriptPath is not null,
                PythonFound: pythonPath is not null,
                RoutesCount: apps.Count + 1,
                Urls: urls,
                Message: _lastMessage);
        }
    }

    public void SyncWithSettings(int motherPort)
    {
        MotherSettings cfg = _settings.GetCurrent();
        string routesFile = WriteRoutesManifest(motherPort);

        lock (_sync)
        {
            if (!cfg.ShouldEnableLocalHttpNames)
            {
                StopLocked("Disabled in Mother settings.");
                return;
            }

            if (_paths.ShouldSuppressLiveHostMutations)
            {
                _lastMessage = "Suppressed live port bind in isolated test mode.";
                return;
            }

            if (_process is { HasExited: false })
            {
                return;
            }

            string? scriptPath = ResolveRouterScriptPath();
            if (scriptPath is null)
            {
                _lastMessage = "Bundled scripts/http_name_router.py not found.";
                return;
            }

            string? pythonExe = ResolvePythonExecutable();
            if (pythonExe is null)
            {
                _lastMessage = "Python executable not found on PATH; HTTP name router skipped.";
                return;
            }

            if (IsPortBound("127.0.0.1", cfg.LocalHttpNamesPort))
            {
                _lastMessage = $"Port {cfg.LocalHttpNamesPort} is already served externally (e.g. Caddy); skipping Python HTTP router.";
                _diag.Log("INFO", "mother", "HttpNames", _lastMessage);
                return;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    Arguments = $"-B \"{scriptPath}\" --bind 127.0.0.1 --port {cfg.LocalHttpNamesPort} --mother-port {motherPort} --routes-file \"{routesFile}\"",
                    WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? _paths.BaseDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                _process = Process.Start(psi);
                _lastMessage = _process is { HasExited: false }
                    ? $"Serving *.localhost HTTP names on 127.0.0.1:{cfg.LocalHttpNamesPort}."
                    : "Failed to start Python HTTP name router.";
                _diag.Log("INFO", "mother", "HttpNames", _lastMessage);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _lastMessage = $"Python HTTP name router error: {ex.Message}";
                _diag.Log("WARN", "mother", "HttpNames", _lastMessage);
            }
        }
    }

    public string? ResolveRouterScriptPath()
    {
        string baseDir = _paths.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "scripts", "http_name_router.py"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "scripts", "http_name_router.py")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "scripts", "http_name_router.py"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? ResolvePythonExecutable()
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (string name in new[] { "pythonw.exe", "python.exe", "python3", "python" })
            {
                string candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static bool IsPortBound(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            return task.Wait(180) && client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException or AggregateException)
        {
            return false;
        }
    }

    private void StopLocked(string reason)
    {
        _lastMessage = reason;
        if (_process is null) return;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(1500);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Ignore shutdown races on exited helper process.
        }
        finally
        {
            _process.Dispose();
            _process = null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            StopLocked("Mother runtime disposed.");
        }
    }
}
