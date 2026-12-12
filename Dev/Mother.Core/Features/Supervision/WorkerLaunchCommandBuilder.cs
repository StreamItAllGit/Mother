// @module: Mother.Core.Features.Supervision.WorkerLaunchCommandBuilder
// @purpose: Resolves supervised child executables, WorkerArgs/commands.startDaemon arguments ({port} placeholders), isolated/sandbox-contained WorkingDirectory, and Mother gateway env vars after ManifestValidator launch checks.
// @depends-on: System, System.Collections.Generic, System.Diagnostics, System.IO, System.Linq, System.Text, Foundation.Core, Mother.Core.Configuration, Mother.Core.Contracts, Mother.Core.Features.Discovery
// @exports: WorkerLaunchCommandBuilder

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Foundation.Core;
using Mother.Core.Configuration;
using Mother.Core.Contracts;
using Mother.Core.Features.Discovery;

namespace Mother.Core.Features.Supervision;

public static class WorkerLaunchCommandBuilder
{
    public static ProcessStartInfo? BuildStartInfo(
        SisterAppEntry manifest,
        PathResolver paths,
        int effectivePort,
        int motherPort,
        out string resolvedExecutable,
        out string unavailableReason)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(paths);

        IReadOnlyList<string> launchErrors = ManifestValidator.ValidateLaunch(manifest);
        if (launchErrors.Count > 0)
        {
            resolvedExecutable = string.Empty;
            unavailableReason = "Launch blocked by manifest validation: " + string.Join("; ", launchErrors);
            return null;
        }

        var argList = new List<string>();
        resolvedExecutable = ResolveExecutableAndArgs(manifest, paths, argList);
        if (string.IsNullOrWhiteSpace(resolvedExecutable))
        {
            unavailableReason = "Executable not staged on disk (external or mock probe mode).";
            return null;
        }

        string? exeDir = Path.GetDirectoryName(resolvedExecutable);
        string? rawWorkDir = !string.IsNullOrWhiteSpace(manifest.InstallDir)
            ? manifest.InstallDir
            : (!string.IsNullOrWhiteSpace(exeDir) ? exeDir : null);

        string workingDir = !string.IsNullOrWhiteSpace(rawWorkDir)
            ? paths.AssertContainedIfIsolatedOrSandboxed(rawWorkDir)
            : paths.DataDirectory;

        if (!Directory.Exists(workingDir))
        {
            workingDir = !string.IsNullOrWhiteSpace(exeDir)
                ? paths.AssertContainedIfIsolatedOrSandboxed(exeDir)
                : paths.DataDirectory;
        }

        string fileName = resolvedExecutable;
        var finalArgs = new List<string>();
        if (ManifestValidator.IsBatchFile(resolvedExecutable))
        {
            // Legacy batch workers: absolute System32 cmd.exe (no PATH/cwd hijack) and /d to skip AutoRun.
            // ManifestValidator already rejected every cmd.exe metacharacter in the path and arguments.
            fileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            finalArgs.Add("/d");
            finalArgs.Add("/c");
            finalArgs.Add(resolvedExecutable);
        }

        finalArgs.AddRange(argList.Select(a => ExpandPlaceholders(a, effectivePort, motherPort)));

        AppendFlagIfMissing(finalArgs, "--managed-by-mother");
        AppendFlagWithValueIfMissing(finalArgs, "--bind", "127.0.0.1");
        AppendFlagWithValueIfMissing(finalArgs, "--port", effectivePort.ToString());

        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string a in finalArgs)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["MANAGED_BY_SUITE"] = "1";
        psi.Environment["MOTHER_SUPERVISED"] = "1";
        psi.Environment["MOTHER_GATEWAY_URL"] = $"http://127.0.0.1:{motherPort}";
        if (paths.IsSandboxActive && !string.IsNullOrWhiteSpace(paths.Sandbox.SandboxRoot))
        {
            psi.Environment[SandboxEnvironmentSeam.EnvSandboxRoot] = paths.Sandbox.SandboxRoot;
        }

        unavailableReason = string.Empty;
        return psi;
    }

    private static string ResolveExecutableAndArgs(
        SisterAppEntry manifest,
        PathResolver paths,
        List<string> args)
    {
        if (!string.IsNullOrWhiteSpace(manifest.Executable))
        {
            string fullExe = CombineAndAssertIfRootedOrRelative(manifest.Executable, manifest.InstallDir, paths);
            if (!File.Exists(fullExe))
            {
                return string.Empty;
            }

            if (manifest.WorkerArgs.Count > 0)
            {
                args.AddRange(manifest.WorkerArgs);
            }
            else
            {
                string? cmd = manifest.Commands?.StartDaemon ?? manifest.Commands?.Start;
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    IReadOnlyList<string> tokens = SplitCommandLineTokens(cmd);
                    if (tokens.Count > 0 && tokens[0].StartsWith("-", StringComparison.Ordinal))
                    {
                        args.AddRange(tokens);
                    }
                    else if (tokens.Count > 1)
                    {
                        args.AddRange(tokens.Skip(1));
                    }
                }
            }
            return fullExe;
        }

        string? startCmd = manifest.Commands?.StartDaemon ?? manifest.Commands?.Start;
        if (string.IsNullOrWhiteSpace(startCmd))
        {
            return string.Empty;
        }

        IReadOnlyList<string> cmdTokens = SplitCommandLineTokens(startCmd);
        if (cmdTokens.Count == 0)
        {
            return string.Empty;
        }

        string head = cmdTokens[0];
        string resolvedHead;
        if (string.IsNullOrWhiteSpace(manifest.InstallDir) && IsBareCommandToken(head))
        {
            string inDataDir = paths.AssertContainedIfIsolatedOrSandboxed(Path.Combine(paths.DataDirectory, head));
            resolvedHead = File.Exists(inDataDir) ? inDataDir : head;
        }
        else
        {
            string candidate = CombineAndAssertIfRootedOrRelative(head, manifest.InstallDir, paths);
            resolvedHead = File.Exists(candidate)
                ? candidate
                : (IsBareCommandToken(head) ? head : string.Empty);
        }

        if (string.IsNullOrWhiteSpace(resolvedHead))
        {
            return string.Empty;
        }

        args.AddRange(cmdTokens.Skip(1));
        if (manifest.WorkerArgs.Count > 0)
        {
            args.AddRange(manifest.WorkerArgs);
        }
        return resolvedHead;
    }

    private static string CombineAndAssertIfRootedOrRelative(string target, string installDir, PathResolver paths)
    {
        string trimmed = target.Trim().Trim('"');
        string combined = Path.IsPathRooted(trimmed) || string.IsNullOrWhiteSpace(installDir)
            ? trimmed
            : Path.Combine(installDir, trimmed);
        return paths.AssertContainedIfIsolatedOrSandboxed(combined);
    }

    private static bool IsBareCommandToken(string token) =>
        !token.Contains('\\') && !token.Contains('/') && !Path.IsPathRooted(token);

    public static IReadOnlyList<string> SplitCommandLineTokens(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char ch in commandLine)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(ch);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        return tokens;
    }

    /// <summary>Expands manifest argument placeholders (<c>{port}</c>, <c>{motherPort}</c>) to live values.</summary>
    public static string ExpandPlaceholders(string arg, int effectivePort, int motherPort) =>
        arg.Replace("{port}", effectivePort.ToString(), StringComparison.OrdinalIgnoreCase)
           .Replace("{motherPort}", motherPort.ToString(), StringComparison.OrdinalIgnoreCase);

    private static void AppendFlagIfMissing(List<string> args, string flag)
    {
        if (!args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase)))
        {
            args.Add(flag);
        }
    }

    private static void AppendFlagWithValueIfMissing(List<string> args, string flag, string value)
    {
        bool exists = args.Any(a =>
            a.Equals(flag, StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            args.Add(flag);
            args.Add(value);
        }
    }
}
