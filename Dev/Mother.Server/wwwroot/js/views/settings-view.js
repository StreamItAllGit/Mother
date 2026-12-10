// @module: Mother.Server.Web.Views.SettingsView
// @purpose: Implements SIS-03 Settings route with visual pickers, useGlobalFormatRules, Discord webhook URL, Theme & Accent controls, Ctrl+S persistence, JSON export, and 20-snapshot rollback.
// @depends-on: /js/api/client.js, /js/components/sortable-table.js, /js/app.js
// @exports: renderSettingsView, saveCurrentSettings, isSettingsDirty

import { announceStatus, apiPost, apiPut, escapeHtml, exportRowsAsFile } from '../api/client.js';
import { applyActiveAccent, applyThemeMode } from '../app.js';
import { renderSortableTable } from '../components/sortable-table.js';

const ACCENT_PRESETS = ['#38bdf8', '#6366f1', '#10b981', '#f59e0b', '#ec4899', '#a855f7'];

let draftSettings = null;
let dirty = false;

export function isSettingsDirty() {
  return dirty;
}

export async function saveCurrentSettings(refreshAll) {
  if (!draftSettings) return;
  const saveBtn = document.getElementById('btn-save-settings');
  if (saveBtn) saveBtn.disabled = true;
  try {
    await apiPut('/api/v1/suite/settings', draftSettings);
    dirty = false;
    applyThemeMode(draftSettings.themeMode);
    applyActiveAccent(draftSettings.brandAccent);
    announceStatus('Saved Mother settings and created snapshot.');
    await refreshAll();
  } catch (err) {
    announceStatus(`Failed to save settings: ${err.message}`);
  } finally {
    if (saveBtn) saveBtn.disabled = false;
  }
}

export function renderSettingsView(container, state, refreshAll) {
  container.innerHTML = '';
  const current = state.settingsBundle?.settings || {};
  dirty = false;
  draftSettings = {
    ...structuredClone(current),
    schemaVersion: Math.max(2, Number(current.schemaVersion) || 2),
    useGlobalFormatRules: current.useGlobalFormatRules ?? true,
    shouldAllowTailscaleBind: Boolean(current.shouldAllowTailscaleBind),
    shouldEnableLocalHttpNames: Boolean(current.shouldEnableLocalHttpNames),
    localHttpNamesPort: current.localHttpNamesPort ?? 80,
    idleTimeoutMinutes: current.idleTimeoutMinutes ?? 15,
    healthPollIntervalMs: current.healthPollIntervalMs ?? 5000,
    shouldInhibitSleepDuringActiveLock: current.shouldInhibitSleepDuringActiveLock ?? true,
    postRunPowerPolicy: current.postRunPowerPolicy || 'StayAwake',
    shouldAutoAlignSisterApps: Boolean(current.shouldAutoAlignSisterApps),
    shouldShowDesktopToasts: current.shouldShowDesktopToasts ?? true,
    shouldSendDiscordWebhooks: Boolean(current.shouldSendDiscordWebhooks),
    discordWebhookUrl: current.discordWebhookUrl || '',
    themeMode: current.themeMode || 'dark',
    brandAccent: current.brandAccent || '#38bdf8',
  };
  const snapshots = state.settingsBundle?.snapshots || [];

  const header = document.createElement('div');
  header.className = 'table-toolbar';
  header.innerHTML = `
    <div>
      <h1 style="margin:0;font-size:20px">Suite Settings &amp; Snapshot Rollback</h1>
      <span class="kpi-label">Schema v${escapeHtml(draftSettings.schemaVersion)} · Press Ctrl+S to save</span>
    </div>
    <div class="row-gap">
      <button type="button" id="btn-export-settings" class="btn-secondary">Export Settings JSON</button>
      <button type="button" id="btn-save-settings" class="btn-primary">Save Settings (Ctrl+S)</button>
    </div>
  `;
  container.appendChild(header);

  const grid = document.createElement('div');
  grid.className = 'settings-grid';
  grid.innerHTML = `
    <div class="panel-card">
      <label class="row-gap"><input type="checkbox" id="set-global-format" ${draftSettings.useGlobalFormatRules ? 'checked' : ''} /><strong>Use global format rules</strong></label>
      <p class="kpi-label">Enforce suite-wide ISO-8601 UTC millisecond and tabular numeric standards.</p>
      <label class="row-gap"><input type="checkbox" id="set-tailscale" ${draftSettings.shouldAllowTailscaleBind ? 'checked' : ''} /><strong>Allow Tailscale bind (100.64.0.0/10)</strong></label>
      <label class="row-gap" style="margin-top:8px"><input type="checkbox" id="set-http-names" ${draftSettings.shouldEnableLocalHttpNames ? 'checked' : ''} /><strong>Enable lightweight Python HTTP names (<code>http://&lt;app&gt;.localhost</code>)</strong></label>
      <p class="kpi-label">When enabled, Mother launches its stdlib Python port-80 router automatically unless another proxy (like Caddy) owns the port.</p>
      <label class="row-gap" style="margin-top:8px"><input type="checkbox" id="set-auto-align" ${draftSettings.shouldAutoAlignSisterApps ? 'checked' : ''} /><strong>Auto-align sister app schedules</strong></label>
      <label class="row-gap" style="margin-top:8px"><input type="checkbox" id="set-inhibit-sleep" ${draftSettings.shouldInhibitSleepDuringActiveLock ? 'checked' : ''} /><strong>Inhibit sleep during active lock</strong></label>
      <label class="row-gap" style="margin-top:8px"><input type="checkbox" id="set-desktop-toasts" ${draftSettings.shouldShowDesktopToasts ? 'checked' : ''} /><strong>Show desktop toast notifications</strong></label>
      <label class="row-gap" style="margin-top:8px"><input type="checkbox" id="set-discord-webhooks" ${draftSettings.shouldSendDiscordWebhooks ? 'checked' : ''} /><strong>Send Discord webhook alerts</strong></label>
      <label style="display:block;margin-top:8px">
        <span class="kpi-label">Discord Webhook URL</span>
        <input type="url" id="set-discord-webhook-url" class="mother-input" placeholder="https://discord.com/api/webhooks/..." value="${escapeHtml(draftSettings.discordWebhookUrl || '')}" />
      </label>
    </div>
    <div class="panel-card">
      <div class="kpi-label">Post-Run Power Policy</div>
      <div class="segmented-picker" id="settings-power-picker">
        ${['StayAwake', 'Sleep', 'Shutdown'].map((p) => `<button type="button" class="segment-btn" data-policy="${p}" aria-pressed="${draftSettings.postRunPowerPolicy === p}">${p}</button>`).join('')}
      </div>
      <div class="row-gap" style="margin-top:12px">
        <label style="flex:1">Idle Timeout (min)<input type="number" id="set-idle-min" class="mother-input" min="1" max="1440" value="${escapeHtml(draftSettings.idleTimeoutMinutes)}" /></label>
        <label style="flex:1">Poll Interval (ms)<input type="number" id="set-poll-ms" class="mother-input" min="1000" max="60000" step="500" value="${escapeHtml(draftSettings.healthPollIntervalMs)}" /></label>
      </div>
      <div class="kpi-label" style="margin-top:14px">Appearance Theme</div>
      <div class="segmented-picker" id="settings-theme-picker">
        ${[
          { id: 'dark', label: 'Dark' },
          { id: 'light', label: 'Light' },
          { id: 'system', label: 'System' },
        ].map((t) => `<button type="button" class="segment-btn" data-theme="${t.id}" aria-pressed="${draftSettings.themeMode === t.id}">${t.label}</button>`).join('')}
      </div>
      <div class="kpi-label" style="margin-top:12px">Mother Brand Accent</div>
      <div class="row-gap" style="margin-top:6px">
        ${ACCENT_PRESETS.map((hex) => `<button type="button" class="accent-preset-btn" data-accent="${hex}" style="background:${hex}" aria-label="Use accent ${hex}" aria-pressed="${String(draftSettings.brandAccent).toLowerCase() === hex}"></button>`).join('')}
        <input type="color" id="set-brand-accent" value="${escapeHtml(draftSettings.brandAccent || '#38bdf8')}" aria-label="Custom Mother accent color" style="width:34px;height:28px;border:1px solid var(--border-strong);border-radius:6px;background:transparent;cursor:pointer" />
      </div>
    </div>
  `;
  container.appendChild(grid);

  const markDirty = () => { dirty = true; };

  grid.querySelector('#set-global-format')?.addEventListener('change', (e) => { draftSettings.useGlobalFormatRules = e.target.checked; markDirty(); });
  grid.querySelector('#set-tailscale')?.addEventListener('change', (e) => { draftSettings.shouldAllowTailscaleBind = e.target.checked; markDirty(); });
  grid.querySelector('#set-http-names')?.addEventListener('change', (e) => { draftSettings.shouldEnableLocalHttpNames = e.target.checked; markDirty(); });
  grid.querySelector('#set-auto-align')?.addEventListener('change', (e) => { draftSettings.shouldAutoAlignSisterApps = e.target.checked; markDirty(); });
  grid.querySelector('#set-inhibit-sleep')?.addEventListener('change', (e) => { draftSettings.shouldInhibitSleepDuringActiveLock = e.target.checked; markDirty(); });
  grid.querySelector('#set-desktop-toasts')?.addEventListener('change', (e) => { draftSettings.shouldShowDesktopToasts = e.target.checked; markDirty(); });
  grid.querySelector('#set-discord-webhooks')?.addEventListener('change', (e) => { draftSettings.shouldSendDiscordWebhooks = e.target.checked; markDirty(); });
  const syncWebhookUrl = (e) => {
    const val = String(e.target.value || '').trim();
    draftSettings.discordWebhookUrl = val || null;
    markDirty();
  };
  grid.querySelector('#set-discord-webhook-url')?.addEventListener('input', syncWebhookUrl);
  grid.querySelector('#set-discord-webhook-url')?.addEventListener('change', syncWebhookUrl);

  const syncIdle = (e) => {
    const n = Number(e.target.value);
    draftSettings.idleTimeoutMinutes = Number.isFinite(n) && n >= 1 ? Math.min(1440, Math.round(n)) : 15;
    markDirty();
  };
  const syncPoll = (e) => {
    const n = Number(e.target.value);
    draftSettings.healthPollIntervalMs = Number.isFinite(n) && n >= 1000 ? Math.min(60000, Math.round(n)) : 5000;
    markDirty();
  };
  grid.querySelector('#set-idle-min')?.addEventListener('input', syncIdle);
  grid.querySelector('#set-idle-min')?.addEventListener('change', syncIdle);
  grid.querySelector('#set-poll-ms')?.addEventListener('input', syncPoll);
  grid.querySelector('#set-poll-ms')?.addEventListener('change', syncPoll);

  grid.querySelectorAll('[data-policy]').forEach((btn) => {
    btn.addEventListener('click', () => {
      draftSettings.postRunPowerPolicy = btn.dataset.policy;
      grid.querySelectorAll('[data-policy]').forEach((x) => x.setAttribute('aria-pressed', String(x === btn)));
      markDirty();
    });
  });

  grid.querySelectorAll('[data-theme]').forEach((btn) => {
    btn.addEventListener('click', () => {
      draftSettings.themeMode = btn.dataset.theme;
      grid.querySelectorAll('[data-theme]').forEach((x) => x.setAttribute('aria-pressed', String(x === btn)));
      applyThemeMode(draftSettings.themeMode);
      markDirty();
    });
  });

  const colorInput = grid.querySelector('#set-brand-accent');
  const setAccent = (hex) => {
    draftSettings.brandAccent = hex;
    if (colorInput) colorInput.value = hex;
    grid.querySelectorAll('[data-accent]').forEach((x) => x.setAttribute('aria-pressed', String(x.dataset.accent === hex.toLowerCase())));
    applyActiveAccent(hex);
    markDirty();
  };
  grid.querySelectorAll('[data-accent]').forEach((btn) => {
    btn.addEventListener('click', () => setAccent(btn.dataset.accent));
  });
  colorInput?.addEventListener('input', (e) => setAccent(e.target.value));
  colorInput?.addEventListener('change', (e) => setAccent(e.target.value));

  header.querySelector('#btn-save-settings')?.addEventListener('click', () => saveCurrentSettings(refreshAll));
  header.querySelector('#btn-export-settings')?.addEventListener('click', () => {
    exportRowsAsFile([draftSettings], 'mother-settings-export', 'json');
  });

  renderSortableTable(container, {
    tableId: 'settings-snapshots-table',
    caption: 'Settings Snapshots (Up to 20 Retained)',
    rows: snapshots,
    rowKey: (r) => r.snapshotId,
    defaultSortKey: 'createdAtUtc',
    exportPrefix: 'mother-settings-snapshots',
    columns: [
      { key: 'snapshotId', label: 'Snapshot ID', numeric: true },
      { key: 'createdAtUtc', label: 'Created (UTC)', numeric: true },
      { key: 'fileSizeBytes', label: 'File Size', numeric: true },
    ],
    actions: (box, row) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'btn-secondary';
      btn.textContent = 'Rollback';
      btn.addEventListener('click', async () => {
        await apiPost('/api/v1/suite/settings/rollback', { snapshotId: row.snapshotId });
        dirty = false;
        announceStatus(`Rolled back settings to ${row.snapshotId}.`);
        await refreshAll();
      });
      box.appendChild(btn);
    },
  });
}
