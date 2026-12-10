# @module: Mother.Tools.stage2_mother_e2e
# @purpose: Two-Build Stage 2 4-Drive Sandbox E2E suite (Pillar 3 pointer/keyboard, WebView2 UI, SpawnDock :5299, Release Setup lifecycle, live auto-discovery, hostDiffCount==0).
# @depends-on: argparse, json, os, pathlib, secrets, shutil, subprocess, sys, time, typing, uuid, stage2_mother_helpers
# @exports: run_stage2_e2e, main

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import time
from typing import Any
import uuid

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from stage2_mother_helpers import (  # noqa: E402
    APP_VERSION,
    DEV_ROOT,
    OUTER_ROOT,
    build_sandbox_env,
    capture_snapshot_when_ready,
    diff_host_snapshots,
    find_node,
    http_json,
    init_sandbox,
    kill_spawndock_spawn,
    pick_free_drive_letters,
    pick_free_port,
    resolve_sandbox_config,
    run_bounded,
    sample_host_load_band,
    spawn_visible_via_spawndock,
    start_echo_server,
    take_host_snapshot,
    update_e2e_ledgers,
    utc_now_iso,
    wait_http_ok,
    wait_spawn_exit,
)


def _verify_release_build_and_lifecycle(
    env: dict[str, str],
    logs_dir: Path,
    setup_data: Path,
    rel_inst: Path,
    auto_setup: Path,
) -> tuple[int, int]:
    rel_launcher = OUTER_ROOT / "Builds" / f"v{APP_VERSION}" / "Mother.exe"
    rel_setup = OUTER_ROOT / "Releases" / f"v{APP_VERSION}" / f"Mother-Setup-v{APP_VERSION}-win-x64.exe"
    assert rel_launcher.is_file() and rel_setup.is_file() and auto_setup.is_file(), (
        f"Missing expected build artifacts: launcher={rel_launcher.is_file()}, setup={rel_setup.is_file()}, auto={auto_setup.is_file()}"
    )
    assert not (OUTER_ROOT / "Builds" / f"v{APP_VERSION}" / "AGENTS.md").exists()
    assert not (OUTER_ROOT / "Builds" / f"v{APP_VERSION}" / "LICENSE").exists()
    assert not any((OUTER_ROOT / "Builds" / f"v{APP_VERSION}").rglob("Foundation.Automation.*"))

    rc_app_rel, _, _ = run_bounded([str(rel_launcher), "--automation-port", "51991", "--automation-token", "rel"], env, logs_dir, "rel_app_fail")
    rc_setup_rel, _, _ = run_bounded([str(rel_setup), "--automation-port", "51992", "--automation-token", "rel"], env, logs_dir, "rel_setup_fail")
    assert rc_app_rel == 2 and rc_setup_rel == 2

    rc_ri, _, err_ri = run_bounded([str(rel_setup), "--silent", "--no-shortcuts", "--no-launch", "--install-dir", str(rel_inst),
                                    "--data-dir", str(setup_data), "--log-dir", str(logs_dir)], env, logs_dir, "rel_install", 240)
    rc_rv, _, _ = run_bounded([str(rel_setup), "--verify", "--silent", "--install-dir", str(rel_inst), "--data-dir", str(setup_data), "--log-dir", str(logs_dir)], env, logs_dir, "rel_verify", 90)
    rc_ru, _, _ = run_bounded([str(rel_setup), "--uninstall", "--silent", "--purge-data", "--install-dir", str(rel_inst), "--data-dir", str(setup_data), "--log-dir", str(logs_dir)], env, logs_dir, "rel_uninstall", 180)
    assert rc_ri == 0 and rc_rv == 0 and rc_ru == 0 and not (rel_inst / "Mother.exe").exists(), f"Release setup lifecycle failed: {err_ri}"
    return rc_app_rel, rc_setup_rel


def _run_interactive_setup_wizard(
    auto_setup: Path,
    base_inst: Path,
    wiz_typed_inst: Path,
    setup_data: Path,
    logs_dir: Path,
    s_shots: Path,
    shots_dir: Path,
    cfg: dict[str, Any],
    env: dict[str, str],
    active_handles: list[dict[str, Any]],
) -> dict[str, Any]:
    p1, t1 = pick_free_port(), uuid.uuid4().hex
    wh = spawn_visible_via_spawndock(
        auto_setup,
        ["--install-dir", str(base_inst), "--data-dir", str(setup_data), "--log-dir", str(logs_dir),
         "--automation-port", str(p1), "--automation-token", t1],
        auto_setup.parent,
        "Mother Setup Wizard",
        env,
    )
    active_handles.append(wh)
    try:
        wait_http_ok(f"http://127.0.0.1:{p1}/v1/health", token=t1, timeout_s=45.0)
        tree = http_json(f"http://127.0.0.1:{p1}/v1/tree", token=t1)[1]["data"]
        tb_node = find_node(tree, "TextBox", str(base_inst), visible_only=True, exact=True)
        chk_launch = find_node(tree, "CheckBox", "Launch")
        chk_desk = find_node(tree, "CheckBox", "Desktop")
        btn_det = find_node(tree, "Button", "Details")
        btn_inst = find_node(tree, "Button", "Install Now")
        assert tb_node and chk_launch and chk_desk and btn_inst
        assert http_json(f"http://127.0.0.1:{p1}/v1/pointer", "POST", {"action": "click", "targetId": chk_launch["id"], "x": 2000, "y": 2000}, t1)[0] == 200
        assert http_json(f"http://127.0.0.1:{p1}/v1/pointer", "POST", {"action": "click", "targetId": chk_desk["id"], "x": 2000, "y": 2000}, t1)[0] == 200
        if btn_det:
            http_json(f"http://127.0.0.1:{p1}/v1/pointer", "POST", {"action": "click", "targetId": btn_det["id"], "x": 2000, "y": 2000}, t1)
        assert http_json(f"http://127.0.0.1:{p1}/v1/keyboard", "POST", {"action": "type", "targetId": tb_node["id"], "text": "Wiz"}, t1)[0] == 200
        tree_after = http_json(f"http://127.0.0.1:{p1}/v1/tree", token=t1)[1]["data"]
        assert find_node(tree_after, "TextBox", str(wiz_typed_inst), visible_only=True, exact=True) is not None
        shot = {"stage": "Setup Wizard (v2 Manifest + Pointer/Keyboard)", **capture_snapshot_when_ready(p1, t1, s_shots / "stage2_01_setup_wizard.png", shots_dir / "stage2_01_setup_wizard.png", 0.8)}
        assert http_json(f"http://127.0.0.1:{p1}/v1/pointer", "POST", {"action": "click", "targetId": btn_inst["id"]}, t1)[0] == 200
        dl, btn_fin = time.monotonic() + 300.0, None
        while time.monotonic() < dl:
            cur_tree = http_json(f"http://127.0.0.1:{p1}/v1/tree", token=t1)[1].get("data")
            btn_fin = find_node(cur_tree, "Button", "Finish")
            if btn_fin and btn_fin.get("isEnabled"):
                break
            time.sleep(1.5)
        assert btn_fin and btn_fin.get("isEnabled"), "Setup Wizard did not reach enabled Finish button within 300s"
        assert http_json(f"http://127.0.0.1:{p1}/v1/pointer", "POST", {"action": "click", "targetId": btn_fin["id"]}, t1)[0] == 200
        w_rc = wait_spawn_exit(wh, timeout_s=15.0)
        assert w_rc == 0, f"Setup Wizard exited with code {w_rc}"
        assert (wiz_typed_inst / "Mother.exe").is_file() and (wiz_typed_inst / "app" / "Mother.App.exe").is_file()
        hive_txt = Path(cfg["hivePath"]).read_text(encoding="utf-8")
        assert "LastInstallBaseDir" in hive_txt and "MotherWiz" in hive_txt and "StreamItAll\\\\Mother" in hive_txt
        return shot
    finally:
        kill_spawndock_spawn(wh)
        if wh in active_handles:
            active_handles.remove(wh)


def _launch_and_capture(
    installed_exe: Path,
    mother_data: Path,
    logs_dir: Path,
    mother_programs: Path,
    s_shots: Path,
    shots_dir: Path,
    env: dict[str, str],
    active_handles: list[dict[str, Any]],
    tab_arg: list[str],
    out_name: str,
    label: str,
    extra_check: Any = None,
) -> tuple[dict[str, Any], int]:
    t_start = time.monotonic()
    hp, ap, tok = pick_free_port(), pick_free_port(), uuid.uuid4().hex
    handle = spawn_visible_via_spawndock(
        installed_exe,
        ["--port", str(hp), "--data-dir", str(mother_data), "--log-dir", str(logs_dir),
         "--programs-dir", str(mother_programs), "--automation-port", str(ap), "--automation-token", tok, *tab_arg],
        installed_exe.parent,
        label,
        env,
    )
    active_handles.append(handle)
    try:
        wait_http_ok(f"http://127.0.0.1:{hp}/api/v1/suite/health", timeout_s=25.0)
        wait_http_ok(f"http://127.0.0.1:{ap}/v1/health", token=tok, timeout_s=25.0)
        if extra_check:
            extra_check(hp, ap, tok)
        shot = {"stage": label, **capture_snapshot_when_ready(ap, tok, s_shots / out_name, shots_dir / out_name, 2.5, 25.0)}
        return shot, int((time.monotonic() - t_start) * 1000)
    finally:
        kill_spawndock_spawn(handle)
        if handle in active_handles:
            active_handles.remove(handle)


def _check_echo_live_discovery_and_settings(mother_data: Path, p: int, ap: int, tok: str) -> None:
    assert any(a.get("appId") == "echo-app" for a in http_json(f"http://127.0.0.1:{p}/api/v1/suite/apps")[1].get("apps", []))
    hot_path = mother_data / "manifests" / "hot-drop-probe.json"
    hot_path.write_text(json.dumps({
        "schemaVersion": 2, "appId": "hot-drop-probe", "name": "Hot Drop Probe",
        "version": "1.0.0", "internalPort": 0, "residencyMode": "cold"
    }, indent=2), encoding="utf-8")

    dl_add = time.monotonic() + 8.0
    found_live = False
    while time.monotonic() < dl_add:
        if any(a.get("appId") == "hot-drop-probe" for a in http_json(f"http://127.0.0.1:{p}/api/v1/suite/apps")[1].get("apps", [])):
            found_live = True
            break
        time.sleep(0.25)
    assert found_live, "Live FileSystemWatcher did not discover hot-drop-probe.json without manual reload"

    hot_path.unlink(missing_ok=True)
    dl_rem = time.monotonic() + 8.0
    removed_live = False
    while time.monotonic() < dl_rem:
        if not any(a.get("appId") == "hot-drop-probe" for a in http_json(f"http://127.0.0.1:{p}/api/v1/suite/apps")[1].get("apps", [])):
            removed_live = True
            break
        time.sleep(0.25)
    assert removed_live, "Live FileSystemWatcher did not remove deleted hot-drop-probe.json cleanly"

    assert http_json(f"http://127.0.0.1:{p}/api/v1/suite/settings", "PUT", {
        "schemaVersion": 2, "idleTimeoutMinutes": 35, "shouldAutoAlignSisterApps": True,
        "shouldAllowTailscaleBind": False, "shouldInhibitSleepDuringActiveLock": True,
        "shouldShowDesktopToasts": True, "shouldSendDiscordWebhooks": True, "stage2Tag": "persisted"
    })[0] == 200


def _check_empty_state(p: int, ap: int, tok: str) -> None:
    assert http_json(f"http://127.0.0.1:{p}/api/v1/suite/apps")[1].get("apps") == []
    assert http_json(f"http://127.0.0.1:{p}/api/v1/suite/doctor/run", "POST", {})[1].get("overall") == "pass"
    t_app = http_json(f"http://127.0.0.1:{ap}/v1/tree", token=tok)[1]["data"]
    assert t_app and http_json(f"http://127.0.0.1:{ap}/v1/pointer", "POST", {"action": "click", "targetId": t_app["id"]}, tok)[0] == 200


def _check_settings_reloaded(p: int, ap: int, tok: str) -> None:
    st_res = http_json(f"http://127.0.0.1:{p}/api/v1/suite/settings")[1].get("settings", {})
    assert st_res.get("schemaVersion") == 2 and st_res.get("idleTimeoutMinutes") == 35 and st_res.get("shouldSendDiscordWebhooks") is True


def _verify_host_and_write_receipt(
    cfg: dict[str, Any],
    drives: tuple[str, ...],
    wiz_typed_inst: Path,
    screenshots: list[dict[str, Any]],
    step_timings_ms: dict[str, int],
    host_load_band: str,
    rc_app_rel: int,
    rc_setup_rel: int,
    rc_diag: int,
) -> dict[str, Any]:
    diff = diff_host_snapshots(cfg, name=f"mother-{APP_VERSION}-baseline")
    is_drive_tmp = lambda p: ".tmp.driveupload" in str(p).lower()
    drive_noise = {k: [x for x in diff.get(k, []) if is_drive_tmp(x)] for k in ("addedFiles", "removedFiles", "modifiedFiles")}
    mother_files = [x for k in ("addedFiles", "removedFiles", "modifiedFiles") for x in diff.get(k, []) if not is_drive_tmp(x)]
    mother_regs = [x for k in ("addedRegistryEntries", "removedRegistryEntries", "modifiedRegistryEntries") for x in diff.get(k, [])]
    mother_diff_count = len(mother_files) + len(mother_regs)
    assert mother_diff_count == 0, f"Mother host mutation detected! {diff}"

    executed_at_utc = utc_now_iso()
    verified_surfaces = {
        "installer.wizard_v2", "installer.silent_lifecycle", "cli.release_automation_fail_closed",
        "cli.diagnose", "route.fleet_empty_state", "tab.sister_app_proxy", "route.settings_v2",
    }
    update_e2e_ledgers(APP_VERSION, executed_at_utc, host_load_band, step_timings_ms, verified_surfaces)

    receipt = {
        "schemaVersion": 1, "appId": "mother", "version": APP_VERSION, "executedAtUtc": executed_at_utc,
        "spawnDockPort": 5299, "hostLoadBand": host_load_band, "stepTimingsMs": step_timings_ms,
        "liveDiscoveryVerified": True, "isolatedPerRunSandbox": True, "allocatedDrives": list(drives),
        "releaseAppAutomationExitCode": rc_app_rel, "releaseSetupAutomationExitCode": rc_setup_rel,
        "releaseInstallerLifecycleVerified": True, "pillar3PointerKeyboardVerified": True,
        "diagnoseExitCode": rc_diag, "hostDiffCount": mother_diff_count,
        "rawHostDiffCount": diff["hostDiffCount"], "driveSyncNoiseFiltered": drive_noise,
        "sandboxRoot": str(cfg["sandboxRoot"]), "sandboxInstallDir": str(wiz_typed_inst), "screenshots": screenshots,
    }
    r_path = DEV_ROOT / "docs" / "reports" / "archive" / f"{APP_VERSION}.{executed_at_utc[:10]}.-.stage2-sandbox-e2e-receipt.json"
    r_path.parent.mkdir(parents=True, exist_ok=True)
    r_path.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    return receipt


def run_stage2_e2e(
    auto_setup: Path,
    shots_dir: Path,
    sandbox_root_override: Path | None = None,
    keep_sandbox: bool = False,
) -> dict[str, Any]:
    run_id = secrets.token_hex(4)
    base_sbx = Path(os.environ.get("FOUNDATION_SANDBOX_ROOT") or r"H:\Sandbox")
    sandbox_root = sandbox_root_override.resolve() if sandbox_root_override else (base_sbx / "runs" / f"Mother_Stage2_{run_id}").resolve()
    drives = tuple(pick_free_drive_letters(4))
    cfg = resolve_sandbox_config(argparse.Namespace(
        env_file=None, c_drive=drives[0], d_drive=drives[1], removable_drive=drives[2], disc_drive=drives[3],
        sandbox_root=str(sandbox_root), profile_dir=None,
    ))
    active_handles: list[dict[str, Any]] = []
    step_timings_ms: dict[str, int] = {}
    host_load_band = sample_host_load_band()

    try:
        init_sandbox(cfg, skip_subst=False, force_hive=True)
        take_host_snapshot(cfg, name=f"mother-{APP_VERSION}-baseline")

        run_root = Path(cfg["sandboxRoot"]) / "runs" / f"mother_{run_id}"
        logs_dir, s_shots = run_root / "logs", run_root / "shots"
        setup_data, mother_data, mother_programs = run_root / "setup_data", run_root / "mother_data", run_root / "mother_programs"
        base_inst = Path(cfg["sandboxProfileDir"]) / "AppData" / "Local" / "Programs" / "StreamItAll" / "Mother" / "Mother"
        wiz_typed_inst, rel_inst = Path(f"{base_inst}Wiz"), run_root / "release_install_verify"
        for d in (shots_dir, s_shots, logs_dir, setup_data, mother_data, mother_programs):
            d.mkdir(parents=True, exist_ok=True)
        for d in (base_inst, wiz_typed_inst, rel_inst):
            if d.exists():
                shutil.rmtree(d, ignore_errors=True)

        env = build_sandbox_env(cfg)
        t0 = time.monotonic()
        rc_app_rel, rc_setup_rel = _verify_release_build_and_lifecycle(env, logs_dir, setup_data, rel_inst, auto_setup)
        step_timings_ms["releaseLifecycle"] = int((time.monotonic() - t0) * 1000)

        t_wiz = time.monotonic()
        screenshots = [_run_interactive_setup_wizard(auto_setup, base_inst, wiz_typed_inst, setup_data, logs_dir, s_shots, shots_dir, cfg, env, active_handles)]
        step_timings_ms["setupWizard"] = int((time.monotonic() - t_wiz) * 1000)

        installed_exe = wiz_typed_inst / "Mother.exe"
        s_empty, step_timings_ms["emptyState"] = _launch_and_capture(
            installed_exe, mother_data, logs_dir, mother_programs, s_shots, shots_dir, env, active_handles,
            ["--window"], "stage2_02_empty_state.png", "Mother 0-App Empty State", _check_empty_state,
        )
        screenshots.append(s_empty)

        echo_port = pick_free_port()
        echo_srv = start_echo_server(echo_port)
        try:
            (mother_data / "manifests").mkdir(parents=True, exist_ok=True)
            (mother_data / "manifests" / "echo-app.suite.manifest.json").write_text(json.dumps({
                "schemaVersion": 2, "appId": "echo-app", "name": "Echo App", "version": "1.0.0",
                "internalPort": echo_port, "residencyMode": "warm", "brandAccent": "#38bdf8"
            }, indent=2), encoding="utf-8")
            s_echo, step_timings_ms["echoAndLiveDiscovery"] = _launch_and_capture(
                installed_exe, mother_data, logs_dir, mother_programs, s_shots, shots_dir, env, active_handles,
                ["--suite-tab", "echo-app"], "stage2_03_echo_app_tab.png", "Generic Mock App (echo-app) Tab",
                lambda p, ap, tok: _check_echo_live_discovery_and_settings(mother_data, p, ap, tok),
            )
            screenshots.append(s_echo)
        finally:
            echo_srv.shutdown()

        cfg_json = json.loads((mother_data / "config" / "settings.json").read_text(encoding="utf-8"))
        assert cfg_json["schemaVersion"] == 2 and cfg_json["idleTimeoutMinutes"] == 35 and cfg_json["shouldAutoAlignSisterApps"] is True

        s_set, step_timings_ms["settingsV2"] = _launch_and_capture(
            installed_exe, mother_data, logs_dir, mother_programs, s_shots, shots_dir, env, active_handles,
            ["--suite-tab", "route:settings"], "stage2_04_settings_v2.png", "Persisted Settings v2", _check_settings_reloaded,
        )
        screenshots.append(s_set)

        t_diag = time.monotonic()
        rc_diag, diag_out, _ = run_bounded([str(installed_exe), "--diagnose", "--data-dir", str(mother_data), "--log-dir", str(logs_dir),
                                            "--programs-dir", str(mother_programs)], env, logs_dir, "diagnose")
        assert rc_diag == 0 and '"overall": "pass"' in diag_out.lower()
        step_timings_ms["diagnose"] = int((time.monotonic() - t_diag) * 1000)

        return _verify_host_and_write_receipt(
            cfg, drives, wiz_typed_inst, screenshots, step_timings_ms, host_load_band, rc_app_rel, rc_setup_rel, rc_diag
        )
    finally:
        for h in list(active_handles):
            kill_spawndock_spawn(h)
        if not keep_sandbox:
            if os.name == "nt":
                for drv in drives[:3]:
                    if Path(f"{drv}\\").exists():
                        subprocess.run(["subst", drv, "/D"], check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if sandbox_root.exists():
                shutil.rmtree(sandbox_root, ignore_errors=True)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=f"Mother v{APP_VERSION} Stage 2 4-Drive Sandbox E2E")
    ap.add_argument("--auto-setup", type=Path, default=Path(rf"H:\Sandbox\runs\Mother-Setup-v{APP_VERSION}-win-x64-automation.exe"))
    ap.add_argument("--shots-dir", type=Path, default=DEV_ROOT / "logs" / "stage2_shots")
    ap.add_argument("--sandbox-root", type=Path, default=None)
    ap.add_argument("--keep-sandbox", action="store_true")
    args = ap.parse_args(argv)
    print(json.dumps(run_stage2_e2e(args.auto_setup, args.shots_dir, args.sandbox_root, args.keep_sandbox), indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
