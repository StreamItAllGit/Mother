// @module: Mother.Core.Features.Notifications.NotificationDispatcher
// @purpose: Persists notifications to SQLite notification_history and raises live SSE alert events.
// @depends-on: System, System.Collections.Generic, System.Text.Json, System.Threading, System.Threading.Tasks, Mother.Core.Configuration, Mother.Core.Diagnostics, Mother.Core.Persistence
// @exports: NotificationDispatcher

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mother.Core.Configuration;
using Mother.Core.Diagnostics;
using Mother.Core.Persistence;

namespace Mother.Core.Features.Notifications;

public sealed class NotificationDispatcher
{
    private readonly PathResolver _paths;
    private readonly MotherDb _db;
    private readonly MotherDiagnostics _diag;
    private readonly SettingsStore? _settings;
    private readonly HttpClient _http;

    public event Action<NotificationHistoryRecord>? AlertRaised;

    public NotificationDispatcher(
        PathResolver paths,
        MotherDb db,
        MotherDiagnostics diag,
        SettingsStore? settings = null,
        HttpClient? httpClient = null)
    {
        _paths = paths;
        _db = db;
        _diag = diag;
        _settings = settings;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    }

    public async Task<NotificationHistoryRecord> DispatchAsync(
        string appId,
        string slug,
        string title,
        string? description = null,
        object? metadata = null,
        CancellationToken ct = default)
    {
        string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        string metaJson = metadata is null ? "{}" : JsonSerializer.Serialize(metadata);
        bool suppressLive = _paths.ShouldSuppressLiveHostMutations || _paths.Options.DryRun;
        var rec = new NotificationHistoryRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            SuiteId = "mother",
            AppId = string.IsNullOrWhiteSpace(appId) ? "mother" : appId.Trim(),
            Slug = string.IsNullOrWhiteSpace(slug) ? "suite-alert" : slug.Trim(),
            Title = title,
            Description = description,
            Status = suppressLive ? "simulated" : "sent",
            IsDryRun = _paths.Options.DryRun ? 1 : 0,
            MetadataJson = metaJson,
            CreatedAtUtc = nowUtc,
            CompletedAtUtc = nowUtc
        };

        await _db.InsertNotificationAsync(rec, ct).ConfigureAwait(false);
        _diag.Log("INFO", rec.AppId, "Notifications", $"Notification [{rec.Slug}]: {rec.Title}");
        AlertRaised?.Invoke(rec);

        await TrySendDiscordWebhookAsync(rec, suppressLive, ct).ConfigureAwait(false);
        return rec;
    }

    private async Task TrySendDiscordWebhookAsync(NotificationHistoryRecord rec, bool suppressLive, CancellationToken ct)
    {
        MotherSettings? cfg = _settings?.GetCurrent();
        if (cfg is null || !cfg.ShouldSendDiscordWebhooks || string.IsNullOrWhiteSpace(cfg.DiscordWebhookUrl))
        {
            return;
        }

        if (!Uri.TryCreate(cfg.DiscordWebhookUrl, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            (!uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) &&
             !uri.Host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase) &&
             !uri.Host.EndsWith(".discord.com", StringComparison.OrdinalIgnoreCase)))
        {
            _diag.Log("WARN", "mother", "Notifications", "Skipped Discord webhook: URL must be an https://discord.com/api/webhooks/... endpoint.");
            return;
        }

        if (suppressLive)
        {
            _diag.Log("INFO", rec.AppId, "Notifications", $"[DRY-RUN] Simulated Discord webhook for [{rec.Slug}]: {rec.Title}");
            return;
        }

        try
        {
            var payload = new
            {
                username = "Mother Suite",
                content = $"**[{rec.AppId}] {rec.Title}**\n{rec.Description ?? string.Empty}".Trim()
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await _http.PostAsync(uri, content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _diag.Log("WARN", rec.AppId, "Notifications", $"Discord webhook returned HTTP {(int)resp.StatusCode}.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _diag.Log("WARN", rec.AppId, "Notifications", $"Discord webhook delivery failed: {ex.Message}");
        }
    }

    public Task<IReadOnlyList<NotificationHistoryRecord>> GetHistoryAsync(int limit = 100, CancellationToken ct = default) =>
        _db.GetNotificationsAsync(limit, ct);
}
