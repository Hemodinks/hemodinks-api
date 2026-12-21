import contextlib
import http.server
import importlib.util
import io
from pathlib import Path
import threading
import unittest
from unittest import mock

ROOT = Path(__file__).parents[2]
spec = importlib.util.spec_from_file_location("smoke", ROOT / "scripts" / "smoke_pos_deploy.py")
smoke = importlib.util.module_from_spec(spec)
spec.loader.exec_module(smoke)

FRONT_HTML = b'<!doctype html><div id="root"></div><script type="module" src="/assets/index-abc.js"></script>'


class Stub(http.server.BaseHTTPRequestHandler):
    """API e front falsos no mesmo servidor; `cfg` liga cada defeito que o smoke precisa pegar."""
    cfg = {}

    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", headers=None):
        self.send_response(status)
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def api_headers(self):
        if self.cfg.get("no_headers"):
            return {}
        return {"X-Content-Type-Options": "nosniff", "X-Frame-Options": "DENY", "Referrer-Policy": "no-referrer"}

    def do_GET(self):
        cfg = self.cfg
        if self.path == "/livez":
            return self.reply(200, b'{"status":"Healthy"}', self.api_headers())
        if self.path == "/healthz":
            cfg["health_calls"] = cfg.get("health_calls", 0) + 1
            ok = cfg["health_calls"] > cfg.get("health_503", 0)
            return self.reply(200 if ok else 503, b'{"status":"Healthy"}' if ok else b"{}", self.api_headers())
        if self.path.startswith("/api/pacientes"):
            return self.reply(200 if cfg.get("open_api") else 401)
        if self.path == "/assets/index-abc.js":
            return self.reply(200, b"//", {"Cache-Control": "public, max-age=31536000, immutable"})
        if self.path in ("/", "/pacientes"):
            api = cfg.get("csp_api", cfg["base"])
            return self.reply(200, FRONT_HTML, {"Content-Security-Policy": f"default-src 'self'; connect-src 'self' {api}"})
        return self.reply(404)

    def do_OPTIONS(self):
        origin = self.headers.get("Origin")
        allow = origin if (origin == self.cfg["base"] or self.cfg.get("cors_any")) else None
        self.reply(204, headers={"Access-Control-Allow-Origin": allow} if allow else {})

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        self.rfile.read(length)
        self.reply(200 if self.cfg.get("login_ok") else 401)


class SmokeTests(unittest.TestCase):
    def setUp(self):
        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stub)
        self.base = f"http://127.0.0.1:{self.server.server_port}"
        Stub.cfg = {"base": self.base}
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()

    def run_smoke(self, *extra):
        out = io.StringIO()
        with contextlib.redirect_stdout(out), mock.patch.object(smoke.time, "sleep"):
            code = smoke.main(["--api", self.base, "--front", self.base, "--esperar", "1", *extra])
        return code, out.getvalue()

    def test_healthy_deploy_passes(self):
        code, out = self.run_smoke()
        self.assertEqual(0, code, out)
        self.assertNotIn("FALHOU", out)

    def test_waits_for_the_database_to_wake_up(self):
        Stub.cfg["health_503"] = 2
        code, out = self.run_smoke("--esperar", "60")
        self.assertEqual(0, code, out)
        self.assertIn("/healthz responde 200 - HTTP 200 em 3 tentativa(s)", out)

    def test_each_defect_fails_the_smoke(self):
        defects = {
            "open_api": "API recusa rota protegida sem login",
            "cors_any": "CORS nao libera outra origem",
            "login_ok": "Login com e-mail ficticio recusado com 401",
            "no_headers": "API envia X-Frame-Options",
            "csp_api": "CSP do front libera a API em connect-src",
        }
        for defect, check in defects.items():
            with self.subTest(defect=defect):
                Stub.cfg = {"base": self.base, defect: "https://outra-api.example" if defect == "csp_api" else True}
                code, out = self.run_smoke()
                self.assertEqual(1, code, out)
                self.assertIn(f"[FALHOU] {check}", out)

    def test_unreachable_api_fails_without_waiting_forever(self):
        code, out = self.run_smoke("--api", "http://127.0.0.1:9", "--esperar", "0")
        self.assertEqual(1, code)
        self.assertIn("[FALHOU] API /livez responde 200 - HTTP 0", out)

    def test_only_https_or_localhost_urls_are_accepted(self):
        for bad in ("http://hemodinks.example", "https://h.example/api", "ftp://h.example", "https://u@h.example", "https://:senha@h.example",
                    "https://h.example?x=1"):
            with self.subTest(url=bad), self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
                smoke.main(["--api", bad])
        self.assertEqual("https://h.example", smoke.base_url("https://h.example/"))
        self.assertEqual("http://localhost:5000", smoke.base_url("http://localhost:5000"))


if __name__ == "__main__":
    unittest.main()
