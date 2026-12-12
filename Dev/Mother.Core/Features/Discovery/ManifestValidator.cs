// @module: Mother.Core.Features.Discovery.ManifestValidator
// @purpose: Fail-closed security gate for parsed sister-app manifests: appId slug, port safety, install-dir containment, and launch-command allowlisting.
// @depends-on: System, System.Collections.Generic, System.IO, System.Linq, System.Text.RegularExpressions, Mother.Core.Contracts, Mother.Core.Features.Supervision
// @exports: ManifestValidationResult, ManifestValidator

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mother.Core.Contracts;
using Mother.Core.Features.Supervision;

namespace Mother.Core.Features.Discovery;

public sealed record ManifestValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static readonly ManifestValidationResult Valid = new(true, Array.Empty<string>());

    public string Summary => IsValid ? "ok" : string.Join("; ", Errors);
}

/// <summary>
/// ManifestParser stays read-tolerant (v1 + v2 aliases); this validator decides whether a parsed
/// entry is safe to register and launch. Every rule rejects rather than "fixes" bad input.
/// </summary>
public static class ManifestValidator
{
    public const int MinUnprivilegedPort = 1024;

    private static readonly Regex AppIdPattern = new("^[a-z0-9](?:[a-z0-9-]{0,46}[a-z0-9])?$", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedRuntimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "python3", "py", "node", "dotnet"
    };

    private static readonly HashSet<string> BlockedLaunchExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".scr", ".msc", ".reg"
    };

    private static readonly HashSet<string> BlockedInterpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "bash", "sh", "wsl", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "conhost"
    };

    private static readonly char[] ShellMetacharacters = { '&', '|', '<', '>', '^', '%', '`', '\r', '\n', '\0' };

    // Legacy .bat/.cmd workers still run through cmd.exe, which re-parses the whole command line,
    // so batch launches additionally forbid quotes, parentheses, and delayed-expansion bangs.
    private static readonly char[] BatchMetacharacters = ShellMetacharacters.Concat(new[] { '"', '(', ')', '!' }).ToArray();

    public static ManifestValidationResult Validate(SisterAppEntry entry, int motherPort)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var errors = new List<string>();

        if (!IsValidAppId(entry.AppId))
        {
            errors.Add($"appId '{entry.AppId}' must be a lowercase slug (a-z, 0-9, '-'; 1-48 chars; no leading/trailing '-').");
        }

        ValidatePort(entry.InternalPort, motherPort, errors);
        errors.AddRange(ValidateLaunch(entry));

        return errors.Count == 0 ? ManifestValidationResult.Valid : new ManifestValidationResult(false, errors);
    }

    public static bool IsValidAppId(string? appId) =>
        !string.IsNullOrEmpty(appId) && AppIdPattern.IsMatch(appId);

    /// <summary>Launch-only rules, re-checked by WorkerLaunchCommandBuilder right before spawning.</summary>
    public static IReadOnlyList<string> ValidateLaunch(SisterAppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var errors = new List<string>();
        string? installRoot = TryNormalizeDirectory(entry.InstallDir);

        if (!string.IsNullOrWhiteSpace(entry.Executable))
        {
            char[] argRules = IsBatchFile(entry.Executable) ? BatchMetacharacters : ShellMetacharacters;
            ValidateExecutablePath(entry.Executable, installRoot, "executable", errors);
            ValidateArguments(entry.WorkerArgs, "workerArgs", argRules, errors);
            if (entry.WorkerArgs.Count == 0)
            {
                ValidateCommandArguments(entry.Commands?.StartDaemon ?? entry.Commands?.Start, argRules, errors);
            }
            return errors;
        }

        string? startCmd = entry.Commands?.StartDaemon ?? entry.Commands?.Start;
        if (string.IsNullOrWhiteSpace(startCmd))
        {
            return errors;
        }

        IReadOnlyList<string> tokens = WorkerLaunchCommandBuilder.SplitCommandLineTokens(startCmd);
        if (tokens.Count == 0)
        {
            return errors;
        }

        string head = tokens[0];
        char[] rules = IsBatchFile(head) ? BatchMetacharacters : ShellMetacharacters;
        ValidateArguments(tokens, "commands.startDaemon", rules, errors);
        ValidateArguments(entry.WorkerArgs, "workerArgs", rules, errors);

        if (IsBareToken(head))
        {
            string runtime = Path.GetFileNameWithoutExtension(head);
            if (!AllowedRuntimes.Contains(runtime) || !IsAllowedRuntimeExtension(head))
            {
                errors.Add($"commands.startDaemon runtime '{head}' is not allowlisted (allowed: {string.Join(", ", AllowedRuntimes.Order())}).");
                return errors;
            }

            string? script = tokens.Skip(1).FirstOrDefault(t => !t.StartsWith('-'));
            if (script is null)
            {
                errors.Add($"commands.startDaemon runtime '{head}' must be followed by a script or assembly inside installDir.");
            }
            else
            {
                ValidateContainedPath(script, installRoot, "commands.startDaemon script", errors);
            }
            return errors;
        }

        ValidateExecutablePath(head, installRoot, "commands.startDaemon", errors);
        return errors;
    }

    private static void ValidatePort(int port, int motherPort, List<string> errors)
    {
        if (port == 0)
        {
            return; // No HTTP endpoint (CLI/background worker); proxy answers 503 NO_HTTP_ENDPOINT.
        }
        if (port < MinUnprivilegedPort)
        {
            errors.Add($"internalPort {port} is privileged; use {MinUnprivilegedPort}-65535 or 0 for no HTTP endpoint.");
        }
        if (motherPort > 0 && port == motherPort)
        {
            errors.Add($"internalPort {port} equals Mother's own port (proxy loop).");
        }
    }

    private static void ValidateExecutablePath(string rawPath, string? installRoot, string field, List<string> errors)
    {
        string trimmed = rawPath.Trim().Trim('"');
        string name = Path.GetFileNameWithoutExtension(trimmed);
        string ext = Path.GetExtension(trimmed);

        if (BlockedInterpreters.Contains(name))
        {
            errors.Add($"{field} '{trimmed}' is a shell interpreter and cannot be launched.");
            return;
        }
        if (BlockedLaunchExtensions.Contains(ext))
        {
            errors.Add($"{field} '{trimmed}' uses blocked script type '{ext}'; ship an .exe or use an allowlisted runtime.");
            return;
        }
        ValidateContainedPath(trimmed, installRoot, field, errors);
    }

    private static void ValidateContainedPath(string rawPath, string? installRoot, string field, List<string> errors)
    {
        string trimmed = rawPath.Trim().Trim('"');
        char[] rules = IsBatchFile(trimmed) ? BatchMetacharacters : ShellMetacharacters;
        if (trimmed.IndexOfAny(rules) >= 0)
        {
            errors.Add($"{field} '{trimmed}' contains shell metacharacters.");
            return;
        }
        if (installRoot is null)
        {
            errors.Add($"{field} '{trimmed}' requires a valid installDir to contain it.");
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(installRoot, trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"{field} '{trimmed}' is not a valid path.");
            return;
        }

        if (!IsUnder(full, installRoot))
        {
            errors.Add($"{field} '{trimmed}' resolves outside installDir.");
        }
    }

    private static void ValidateCommandArguments(string? commandLine, char[] rules, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(commandLine))
        {
            ValidateArguments(WorkerLaunchCommandBuilder.SplitCommandLineTokens(commandLine), "commands.startDaemon", rules, errors);
        }
    }

    private static void ValidateArguments(IEnumerable<string> args, string field, char[] rules, List<string> errors)
    {
        foreach (string arg in args)
        {
            if (arg.IndexOfAny(rules) >= 0)
            {
                errors.Add($"{field} argument '{arg}' contains shell metacharacters.");
            }
        }
    }

    private static string? TryNormalizeDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir))
        {
            return null;
        }
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsUnder(string fullPath, string root) =>
        fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static bool IsBatchFile(string path)
    {
        string trimmed = path.Trim().Trim('"');
        return trimmed.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBareToken(string token) =>
        !token.Contains('\\') && !token.Contains('/') && !Path.IsPathRooted(token);

    private static bool IsAllowedRuntimeExtension(string head)
    {
        string ext = Path.GetExtension(head);
        return ext.Length == 0 || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }
}
