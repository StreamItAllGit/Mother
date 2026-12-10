# @module: mother.scripts.http_name_router
# @purpose: Lightweight stdlib-only Python HTTP Host-header reverse proxy routing `<appId>.localhost` to Mother sister apps.
# @depends-on: argparse, html, http.server, json, pathlib, sys, threading, time, urllib.error, urllib.request
# @exports: RouteRegistry, extract_subdomain, build_directory_html, main
from __future__ import annotations

import argparse
import html
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import threading
import time
import urllib.error
import urllib.request

HOP_BY_HOP_HEADERS = frozenset({
    "connection", "keep-alive", "proxy-authenticate", "proxy-authorization",
    "te", "trailers", "transfer-encoding", "upgrade", "host", "content-length",
})


def extract_subdomain(host_header: str | None) -> str:
    host = (host_header or "").split(":", 1)[0].strip().lower()
    if host.endswith(".localhost") and len(host) > len(".localhost"):
        return host[: -len(".localhost")].strip(".")
    return ""


class RouteRegistry:
    """Caches `<appId> -> (port, name, uiUrl)` from Mother API and/or static JSON fallback."""

    def __init__(self, mother_port: int, routes_file: Path | None = None) -> None:
        self.mother_port = int(mother_port)
        self.routes_file = routes_file
        self._lock = threading.Lock()
        self._routes: dict[str, dict[str, object]] = {}
        self._last_refresh = 0.0

    def _load_static_routes(self) -> dict[str, dict[str, object]]:
        if self.routes_file is None or not self.routes_file.is_file():
            return {}
        try:
            raw = json.loads(self.routes_file.read_text(encoding="utf-8"))
            apps = raw.get("apps") if isinstance(raw, dict) else []
            out: dict[str, dict[str, object]] = {}
            for item in apps or []:
                app_id = str(item.get("appId") or "").strip().lower()
                port = int(item.get("port") or 0)
                if app_id and 0 < port <= 65535:
                    out[app_id] = {"appId": app_id, "name": str(item.get("name") or app_id), "port": port, "isOnline": None}
            return out
        except (OSError, ValueError, json.JSONDecodeError):
            return {}

    def refresh(self, *, force: bool = False) -> dict[str, dict[str, object]]:
        now = time.monotonic()
        with self._lock:
            if not force and self._routes and (now - self._last_refresh) < 2.0:
                return dict(self._routes)
        merged = self._load_static_routes()
        merged["mother"] = {"appId": "mother", "name": "Mother", "port": self.mother_port, "isOnline": True}
        try:
            req = urllib.request.Request(f"http://127.0.0.1:{self.mother_port}/api/v1/suite/apps", method="GET")
            with urllib.request.urlopen(req, timeout=1.5) as resp:
                data = json.loads(resp.read().decode("utf-8"))
            for item in data.get("apps") or []:
                app_id = str(item.get("appId") or "").strip().lower()
                port = int(item.get("effectivePort") or item.get("internalPort") or 0)
                if app_id and 0 < port <= 65535:
                    merged[app_id] = {
                        "appId": app_id,
                        "name": str(item.get("name") or app_id),
                        "port": port,
                        "isOnline": bool(item.get("isOnline")),
                    }
        except (OSError, ValueError, json.JSONDecodeError, urllib.error.URLError) as exc:
            # Fall back to static routes_file cache when Mother API is unavailable.
            _ = exc
        with self._lock:
            self._routes = merged
            self._last_refresh = time.monotonic()
            return dict(self._routes)

    def resolve(self, sub: str) -> dict[str, object] | None:
        routes = self.refresh()
        return routes.get(sub) or self.refresh(force=True).get(sub)

    def wake_app(self, app_id: str) -> None:
        if not app_id or app_id == "mother":
            return
        try:
            req = urllib.request.Request(
                f"http://127.0.0.1:{self.mother_port}/api/v1/suite/apps/{app_id}/wake",
                data=b"{}",
                method="POST",
            )
            req.add_header("Content-Type", "application/json")
            with urllib.request.urlopen(req, timeout=9.0):
                pass
        except (OSError, urllib.error.URLError) as exc:
            # Upstream request attempt loop handles 503 reporting if app stays offline.
            _ = exc


def build_directory_html(routes: dict[str, dict[str, object]], http_port: int) -> bytes:
    port_suffix = "" if http_port == 80 else f":{http_port}"
    cards = []
    for app_id in sorted(routes.keys()):
        info = routes[app_id]
        name = html.escape(str(info.get("name") or app_id))
        url = f"http://{html.escape(app_id)}.localhost{port_suffix}/"
        cards.append(f"<li><a href='{url}'><strong>{name}</strong></a> <code>{url}</code> -> 127.0.0.1:{int(info['port'])}</li>")
    body = (
        "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Mother HTTP Names Hub</title>"
        "<style>body{font-family:system-ui,sans-serif;background:#0b0e14;color:#e5e7eb;padding:24px;max-width:760px;margin:0 auto}"
        "a{color:#38bdf8;text-decoration:none}li{margin:10px 0;padding:10px 12px;background:#131823;border:1px solid #263043;border-radius:8px;list-style:none}"
        "code{color:#9ca3af;margin-left:8px}</style></head>"
        f"<body><h1>Mother Local HTTP Names</h1><ul>{''.join(cards)}</ul></body></html>"
    )
    return body.encode("utf-8")


class _ThreadedProxyServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, server_address: tuple[str, int], registry: RouteRegistry, listen_port: int) -> None:
        self.registry = registry
        self.listen_port = listen_port
        super().__init__(server_address, _HostProxyHandler)


class _HostProxyHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, format: str, *args: object) -> None:  # noqa: A002
        return

    def _dispatch(self) -> None:
        srv: _ThreadedProxyServer = self.server  # type: ignore[assignment]
        sub = extract_subdomain(self.headers.get("Host"))
        if not sub or sub == "hub":
            payload = build_directory_html(srv.registry.refresh(), srv.listen_port)
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(payload)
            return

        target = srv.registry.resolve(sub)
        if target is None:
            msg = json.dumps({"errorCode": "UNKNOWN_HTTP_NAME", "errorMessage": f"No app registered for '{sub}.localhost'."}).encode("utf-8")
            self.send_response(404)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(msg)))
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(msg)
            return

        body = None
        if "Content-Length" in self.headers:
            try:
                length = max(0, int(self.headers["Content-Length"]))
                body = self.rfile.read(length) if length > 0 else b""
            except ValueError:
                body = None

        upstream_url = f"http://127.0.0.1:{int(target['port'])}{self.path}"
        headers = {k: v for k, v in self.headers.items() if k.lower() not in HOP_BY_HOP_HEADERS}
        if self.headers.get("Host"):
            headers["X-Forwarded-Host"] = self.headers["Host"]
        headers["X-Forwarded-Proto"] = "http"

        for attempt in range(2):
            req = urllib.request.Request(upstream_url, data=body, headers=headers, method=self.command)
            try:
                with urllib.request.urlopen(req, timeout=30.0) as resp:
                    raw = resp.read()
                    self.send_response(resp.status)
                    for k, v in resp.getheaders():
                        if k.lower() not in HOP_BY_HOP_HEADERS:
                            self.send_header(k, v)
                    self.send_header("Content-Length", str(len(raw)))
                    self.end_headers()
                    if self.command != "HEAD":
                        self.wfile.write(raw)
                    return
            except urllib.error.HTTPError as err:
                raw = err.read()
                self.send_response(err.code)
                for k, v in err.headers.items():
                    if k.lower() not in HOP_BY_HOP_HEADERS:
                        self.send_header(k, v)
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                if self.command != "HEAD":
                    self.wfile.write(raw)
                return
            except (OSError, urllib.error.URLError):
                if attempt == 0:
                    srv.registry.wake_app(sub)
                    continue
                err_payload = json.dumps({"errorCode": "UPSTREAM_UNAVAILABLE", "errorMessage": f"'{sub}' on port {target['port']} is offline."}).encode("utf-8")
                self.send_response(503)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(err_payload)))
                self.end_headers()
                if self.command != "HEAD":
                    self.wfile.write(err_payload)
                return

    do_GET = do_POST = do_PUT = do_PATCH = do_DELETE = do_HEAD = do_OPTIONS = _dispatch


def main() -> int:
    parser = argparse.ArgumentParser(description="Lightweight stdlib HTTP host router for Mother sister apps.")
    parser.add_argument("--bind", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=80)
    parser.add_argument("--mother-port", type=int, default=5100)
    parser.add_argument("--routes-file", default="")
    args = parser.parse_args()
    routes_path = Path(args.routes_file) if args.routes_file else None
    registry = RouteRegistry(args.mother_port, routes_path)
    try:
        server = _ThreadedProxyServer((args.bind, args.port), registry, args.port)
    except OSError as exc:
        print(f"[mother-http-names] Could not bind {args.bind}:{args.port}: {exc}")
        return 0
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("[mother-http-names] Shutdown requested.")
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
