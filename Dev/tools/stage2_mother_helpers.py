# @module: Mother.Tools.stage2_mother_helpers
# @purpose: Reusable sandbox, HTTP, PNG inspection, SpawnDock wait, mock server, and E2E ledger helpers for Stage 2 Mother verification.
# @depends-on: ctypes, datetime, http.server, json, os, pathlib, shutil, socket, struct, subprocess, sys, threading, time, urllib.error, urllib.parse, urllib.request, zlib
# @exports: DEV_ROOT, OUTER_ROOT, APP_VERSION, pick_free_port, pick_free_drive_letters, build_sandbox_env, run_bounded, http_json, wait_http_ok, wait_spawn_exit, find_node, capture_snapshot_when_ready, start_echo_server, sample_host_load_band, update_e2e_ledgers, kill_spawndock_spawn, spawn_visible_via_spawndock, diff_host_snapshots, init_sandbox, resolve_sandbox_config, take_host_snapshot, utc_now_iso

from __future__ import annotations

import ctypes
from datetime import datetime, timezone
import http.server
import json
import os
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import sys
import threading
import time
from typing import Any
import urllib.error
import urllib.parse
import urllib.request
import zlib

DEV_ROOT = Path(__file__).resolve().parents[1]
OUTER_ROOT = DEV_ROOT.parent
APP_VERSION = (DEV_ROOT / "version.txt").read_text(encoding="utf-8").strip()
FOUNDATION_TOOLS = DEV_ROOT.parents[1] / "Foundation" / "Dev" / "tools"
if str(FOUNDATION_TOOLS) not in sys.path:
    sys.path.insert(0, str(FOUNDATION_TOOLS))

from run_sandbox_e2e import kill_spawndock_spawn, spawn_visible_via_spawndock  # noqa: E402
from sandbox_ctl import (  # noqa: E402
    diff_host_snapshots,
    init_sandbox,
    resolve_sandbox_config,
    take_host_snapshot,
    utc_now_iso,
)

SAFE_SYSTEM_ENV_KEYS = (
    "SYSTEMROOT", "WINDIR", "COMSPEC", "PATH", "PATHEXT",
    "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "OS",
    "DOTNET_ROOT", "DOTNET_CLI_TELEMETRY_OPTOUT",
    "SystemDrive", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
    "CommonProgramFiles", "CommonProgramFiles(x86)", "ALLUSERSPROFILE", "PUBLIC",
)


def wait_spawn_exit(handle: dict[str, Any], timeout_s: float = 30.0) -> int:
    if handle.get("mode") == "spawndock":
        req = urllib.request.Request(
            f"http://127.0.0.1:{handle['port']}/api/wait?id={urllib.parse.quote(handle['spawnId'])}&timeout={max(1.0, timeout_s)}",
            headers={"Authorization": f"Bearer {handle['token']}"},
            method="GET",
        )
        with urllib.request.urlopen(req, timeout=timeout_s + 5.0) as resp:
            res = json.loads(resp.read().decode("utf-8"))
        if not res.get("finished"):
            raise TimeoutError(f"SpawnDock process {handle['spawnId']} timed out after {timeout_s}s")
        return int(res.get("exitCode", 0))
    return int(handle["proc"].wait(timeout=timeout_s))


def pick_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def pick_free_drive_letters(count: int = 4) -> list[str]:
    mask = ctypes.windll.kernel32.GetLogicalDrives() if os.name == "nt" else 0
    free: list[str] = []
    for idx in range(25, 2, -1):  # Z..D (skip A, B, C)
        if idx in (2, 3):  # Skip C:, D:
            continue
        if (mask & (1 << idx)) == 0:
            free.append(f"{chr(65 + idx)}:")
            if len(free) == count:
                break
    if len(free) < count:
        raise RuntimeError(f"Unable to find {count} free drive letters for Stage 2 sandbox (found {free}).")
    free.reverse()
    return free


def build_sandbox_env(cfg: dict[str, Any]) -> dict[str, str]:
    env = {k: os.environ[k] for k in SAFE_SYSTEM_ENV_KEYS if os.environ.get(k)}
    prof = Path(cfg["sandboxProfileDir"])
    local_app = prof / "AppData" / "Local"
    temp_dir = local_app / "Temp"
    bundle_dir = temp_dir / "dotnet_bundle"
    for d in (prof, local_app, prof / "AppData" / "Roaming", temp_dir, bundle_dir):
        d.mkdir(parents=True, exist_ok=True)
    env.update({
        "FOUNDATION_SANDBOX_ROOT": str(cfg["sandboxRoot"]),
        "FOUNDATION_SANDBOX_PROFILE_DIR": str(prof),
        "USERPROFILE": str(prof),
        "HOME": str(prof),
        "LOCALAPPDATA": str(local_app),
        "APPDATA": str(prof / "AppData" / "Roaming"),
        "TEMP": str(temp_dir),
        "TMP": str(temp_dir),
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR": str(bundle_dir),
        "FOUNDATION_SUPPRESS_MODALS": "1",
    })
    for role in ("SANDBOX_C_DRIVE", "SANDBOX_D_DRIVE", "SANDBOX_REMOVABLE_DRIVE", "SANDBOX_DISC_DRIVE"):
        if cfg["drives"].get(role):
            env[role] = cfg["drives"][role]
    env.pop("APP_ISOLATED_TEST", None)
    return env


def run_bounded(cmd: list[str], env: dict[str, str], log_dir: Path, tag: str, timeout_s: int = 30) -> tuple[int, str, str]:
    out_p, err_p = log_dir / f"{tag}.stdout.log", log_dir / f"{tag}.stderr.log"
    with out_p.open("w", encoding="utf-8") as fo, err_p.open("w", encoding="utf-8") as fe:
        proc = subprocess.Popen(cmd, env=env, stdout=fo, stderr=fe, text=True)
        try:
            rc = proc.wait(timeout=timeout_s)
        except subprocess.TimeoutExpired:
            proc.terminate()
            proc.wait(timeout=5)
            raise TimeoutError(f"Command '{tag}' timed out after {timeout_s}s")
    return rc, out_p.read_text(encoding="utf-8", errors="replace"), err_p.read_text(encoding="utf-8", errors="replace")


def http_json(url: str, method: str = "GET", body: Any = None, token: str | None = None, timeout_s: float = 5.0) -> tuple[int, dict[str, Any]]:
    data = json.dumps(body).encode("utf-8") if body is not None else None
    headers = {"Accept": "application/json"}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout_s) as resp:
            raw = resp.read().decode("utf-8", errors="replace")
            return resp.status, json.loads(raw) if raw.strip() else {}
    except urllib.error.HTTPError as err:
        raw = err.read().decode("utf-8", errors="replace")
        return err.code, json.loads(raw) if raw.strip().startswith("{") else {"raw": raw}


def wait_http_ok(url: str, token: str | None = None, timeout_s: float = 20.0) -> dict[str, Any]:
    deadline = time.monotonic() + timeout_s
    last_err = ""
    while time.monotonic() < deadline:
        try:
            code, payload = http_json(url, token=token, timeout_s=2.0)
            if 200 <= code < 300:
                return payload
            last_err = f"HTTP {code}: {payload}"
        except (OSError, urllib.error.URLError, json.JSONDecodeError) as ex:
            last_err = str(ex)
        time.sleep(0.25)
    raise RuntimeError(f"Timed out waiting for {url}: {last_err}")


def find_node(node: dict[str, Any] | None, ctype: str, text_sub: str = "", visible_only: bool = False, exact: bool = False) -> dict[str, Any] | None:
    if not node:
        return None
    vis_ok = not visible_only or bool(node.get("isVisible"))
    txt = node.get("text", "")
    txt_ok = (txt.lower() == text_sub.lower()) if exact else (text_sub.lower() in txt.lower())
    if vis_ok and node.get("controlType", "").lower() == ctype.lower() and txt_ok:
        return node
    for ch in node.get("children", []):
        if (m := find_node(ch, ctype, text_sub, visible_only, exact)) is not None:
            return m
    return None


def _png_is_nonblank(png_path: Path) -> tuple[bool, int, int, int]:
    raw = png_path.read_bytes()
    if not raw.startswith(b"\x89PNG\r\n\x1a\n") or len(raw) < 2048:
        return False, 0, 0, len(raw)
    w, h = struct.unpack(">II", raw[16:24])
    idat = bytearray()
    pos = 8
    while pos + 8 <= len(raw):
        clen, ctype = struct.unpack(">I4s", raw[pos:pos + 8])
        if ctype == b"IDAT":
            idat.extend(raw[pos + 8:pos + 8 + clen])
        pos += 12 + clen
    decomp = zlib.decompress(bytes(idat))
    unique = len(set(decomp[i] for i in range(1, min(len(decomp), 240000), 17)))
    return (w >= 400 and h >= 300 and unique >= 12), w, h, len(raw)


def capture_snapshot_when_ready(ap: int, tok: str, s_png: Path, d_png: Path, min_wait_s: float = 2.0, timeout_s: float = 20.0) -> dict[str, Any]:
    time.sleep(min_wait_s)
    deadline = time.monotonic() + timeout_s
    last_meta, last_api = (False, 0, 0, 0), (0, None)
    while time.monotonic() < deadline:
        code, res = http_json(f"http://127.0.0.1:{ap}/v1/snapshot", "POST", {"filePath": str(s_png), "snapshotFormat": "png"}, tok, 10.0)
        last_api = (code, res)
        if code == 200 and s_png.is_file():
            meta = _png_is_nonblank(s_png)
            last_meta = meta
            if meta[0] and meta[3] > 6000:
                shutil.copy2(s_png, d_png)
                return {"filePath": str(d_png), "sandboxPath": str(s_png), "width": meta[1], "height": meta[2], "sizeBytes": meta[3], "api": res}
        time.sleep(0.45)
    raise RuntimeError(f"Snapshot '{d_png.name}' did not stabilize non-blank: {last_meta} last_api={last_api}")


def start_echo_server(port: int) -> http.server.ThreadingHTTPServer:
    html = f"""<!DOCTYPE html><html><body style="margin:0;background:#0b0e14;color:#e2e8f0;font-family:Segoe UI,sans-serif;padding:32px">
    <h1 style="color:#38bdf8;margin:0 0 12px">Echo App v{APP_VERSION} (Stage 2 Mock)</h1>
    <p>Generic pluggable Suite App rendered dynamically via Mother Core without hardcoded tabs.</p></body></html>""".encode("utf-8")

    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self) -> None:
            is_h = self.path.startswith("/api/v1/health")
            self.send_response(200)
            self.send_header("Content-Type", "application/json" if is_h else "text/html; charset=utf-8")
            self.end_headers()
            self.wfile.write(b'{"status":"ok","appId":"echo-app"}' if is_h else html)

        def log_message(self, format: str, *args: Any) -> None:
            return

    srv = http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv


def sample_host_load_band() -> str:
    if os.name != "nt":
        return "UNKNOWN"
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average"],
            text=True,
            timeout=5,
        ).strip()
        cpu = float(out) if out else 0.0
        if cpu >= 75.0:
            return "HIGH"
        if cpu >= 40.0:
            return "MEDIUM"
        return "LOW"
    except (OSError, subprocess.SubprocessError, ValueError):
        return "UNRECORDED"


def update_e2e_ledgers(
    version: str,
    executed_at_utc: str,
    host_load_band: str,
    step_timings_ms: dict[str, int],
    verified_surface_ids: set[str],
) -> None:
    cov_path = DEV_ROOT / "docs" / "tests" / "e2e_coverage.json"
    if cov_path.is_file():
        cov = json.loads(cov_path.read_text(encoding="utf-8"))
        cov["appVersion"] = version
        cov["runCounter"] = int(cov.get("runCounter", 0)) + 1
        cov["lastRunAtUtc"] = executed_at_utc
        for surface in cov.get("surfaces", []):
            sid = surface.get("surfaceId")
            if sid in verified_surface_ids:
                surface["status"] = "VERIFIED"
                surface["lastVerifiedVersion"] = version
                surface["lastVerifiedAtUtc"] = executed_at_utc
                surface["runsSinceLastTest"] = 0
                surface["runsSincePerfCheck"] = 0
                surface["lastPerfCheckAtUtc"] = executed_at_utc
            else:
                surface["runsSinceLastTest"] = int(surface.get("runsSinceLastTest", 0)) + 1
                surface["runsSincePerfCheck"] = int(surface.get("runsSincePerfCheck", 0)) + 1
        cov_path.write_text(json.dumps(cov, indent=2) + "\n", encoding="utf-8")

    perf_path = DEV_ROOT / "docs" / "tests" / "e2e_perf_history.json"
    if perf_path.is_file():
        perf = json.loads(perf_path.read_text(encoding="utf-8"))
        runs = perf.setdefault("runs", [])
        runs.append({
            "runId": f"e2e-{datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')}",
            "timestampUtc": executed_at_utc,
            "version": version,
            "isBase": False,
            "hostLoadBand": host_load_band,
            "verdict": "PASS",
            "metrics": {"totalMs": sum(step_timings_ms.values())},
            "stepTimingsMs": step_timings_ms,
            "notes": f"Per-run isolated Stage 2 Sandbox E2E ({len(verified_surface_ids)} surfaces verified, hostDiffCount=0).",
        })
        perf_path.write_text(json.dumps(perf, indent=2) + "\n", encoding="utf-8")
