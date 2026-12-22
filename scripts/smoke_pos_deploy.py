#!/usr/bin/env python3
"""Conferencia depois de publicar: so leitura, pela internet, como um navegador veria API e front.

    python3 -I scripts/smoke_pos_deploy.py                      # producao
    python3 -I scripts/smoke_pos_deploy.py --api http://localhost:5000 --front http://localhost:8080

Confere: /livez e /healthz (espera o banco sair da pausa), cabecalhos de seguranca da API, rota protegida
recusada sem login, CORS so para o front, login com e-mail ficticio recusado com 401 e o front servindo a pagina,
o bundle e a CSP que aponta para a API. Nao cria nada, nao usa conta real e nao imprime corpo de resposta.
O commit publicado e conferido pelo smoke do proprio pipeline (Publish Production), nao aqui.
Custo: /healthz acorda o Azure SQL serverless. Rode logo depois de publicar (o banco ja esta acordado), nao avulso.
O login ficticio conta uma tentativa no limite de autenticacao do IP de quem roda; nao rode em laco.
Codigo de saida: 0 se tudo passou, 1 se alguma checagem falhou, 2 para uso invalido.
"""
import argparse
import http.client
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

API = "https://hemodinks-api-prod.politepond-d8524c51.brazilsouth.azurecontainerapps.io"
FRONT = "https://hemodinks.gestao-saude.tec.br"
FAKE_EMAIL = "smoke.pos.deploy@exemplo.invalid"
FOREIGN_ORIGIN = "https://origem-nao-autorizada.example"
LOCAL_HOSTS = {"localhost", "127.0.0.1", "::1"}


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


OPENER = urllib.request.build_opener(NoRedirect)


def base_url(value):
    parts = urllib.parse.urlsplit(value)
    local = parts.hostname in LOCAL_HOSTS
    if parts.scheme not in ("https", "http") or (parts.scheme == "http" and not local) or not parts.hostname \
            or parts.path not in ("", "/") or parts.query or parts.fragment or "@" in parts.netloc:
        raise argparse.ArgumentTypeError(f"use https://host (http so em localhost): {value}")
    return f"{parts.scheme}://{parts.netloc}"


def request(method, url, headers=None, body=None, timeout=20):
    """Retorna (status, cabecalhos, corpo); status 0 quando nao houve resposta."""
    req = urllib.request.Request(url, data=body, method=method, headers=headers or {})
    try:
        with OPENER.open(req, timeout=timeout) as resp:
            return resp.status, resp.headers, resp.read(512 * 1024)
    except urllib.error.HTTPError as err:
        with err:
            return err.code, err.headers, err.read(64 * 1024)
    except (urllib.error.URLError, http.client.HTTPException, TimeoutError, OSError):
        return 0, {}, b""


class Report:
    def __init__(self):
        self.failed = 0
        self.total = 0

    def check(self, name, ok, detail=""):
        self.total += 1
        self.failed += 0 if ok else 1
        print(f"[{'OK' if ok else 'FALHOU'}] {name}" + (f" - {detail}" if detail else ""), flush=True)
        return ok

    def finish(self):
        print(f"\nResumo: {self.total - self.failed}/{self.total} OK")
        return 1 if self.failed else 0


def wait_healthy(api, path, deadline, sleep=None):
    sleep = sleep or time.sleep
    status, attempts = 0, 0
    while True:
        attempts += 1
        status, _, body = request("GET", api + path)
        if status == 200 and (path != "/healthz" or b"Healthy" in body):
            return status, attempts
        if time.monotonic() >= deadline:
            return status, attempts
        sleep(min(5 * attempts, 20))


def check_api(api, front, report, wait_seconds):
    deadline = time.monotonic() + wait_seconds
    for path in ("/livez", "/healthz"):
        status, attempts = wait_healthy(api, path, deadline)
        report.check(f"API {path} responde 200", status == 200, f"HTTP {status} em {attempts} tentativa(s)")

    status, headers, _ = request("GET", api + "/livez")
    for name, expected in (("X-Content-Type-Options", "nosniff"), ("X-Frame-Options", "DENY"),
                           ("Referrer-Policy", "no-referrer")):
        value = headers.get(name) if headers else None
        report.check(f"API envia {name}", value == expected, value or "ausente")

    status, _, _ = request("GET", api + "/api/pacientes/?page=1&pageSize=1")
    report.check("API recusa rota protegida sem login", status == 401, f"HTTP {status}")

    preflight = {"Access-Control-Request-Method": "POST", "Access-Control-Request-Headers": "content-type"}
    status, headers, _ = request("OPTIONS", api + "/api/users/login-context", {"Origin": front, **preflight})
    allowed = headers.get("Access-Control-Allow-Origin") if headers else None
    report.check("CORS libera o front", allowed == front, allowed or f"HTTP {status}, sem cabecalho")
    status, headers, _ = request("OPTIONS", api + "/api/users/login-context", {"Origin": FOREIGN_ORIGIN, **preflight})
    allowed = headers.get("Access-Control-Allow-Origin") if headers else None
    report.check("CORS nao libera outra origem", allowed is None, allowed or f"HTTP {status}")

    body = b'{"email":"' + FAKE_EMAIL.encode() + b'","senha":"SmokeFicticio#2027"}'
    status, _, _ = request("POST", api + "/api/users/login-context", {
        "Content-Type": "application/json", "Origin": front, "X-Session-Refresh": "1"}, body)
    report.check("Login com e-mail ficticio recusado com 401", status == 401, f"HTTP {status}")


def check_front(api, front, report):
    status, headers, body = request("GET", front + "/")
    html = body.decode("utf-8", "replace")
    report.check("Front / responde 200", status == 200, f"HTTP {status}")
    report.check("Front entrega a aplicacao", 'id="root"' in html)

    csp = (headers.get("Content-Security-Policy") if headers else None) or ""
    connect = re.search(r"connect-src([^;]*)", csp)
    report.check("CSP do front libera a API em connect-src", bool(connect) and api in connect.group(1).split(),
                 "connect-src ausente" if not connect else "")
    if front.startswith("https://"):
        hsts = headers.get("Strict-Transport-Security") if headers else None
        report.check("Front envia HSTS", bool(hsts), hsts or "ausente")

    script = re.search(r'<script[^>]+src="(/assets/[^"]+\.js)"', html)
    if report.check("Front referencia o bundle em /assets", bool(script)):
        status, headers, _ = request("GET", front + script.group(1))
        cache = (headers.get("Cache-Control") if headers else None) or ""
        report.check("Bundle do front responde 200", status == 200, f"HTTP {status}")
        if front.startswith("https://"):
            report.check("Bundle com cache imutavel", "immutable" in cache, cache or "sem Cache-Control")

    status, _, body = request("GET", front + "/pacientes")
    report.check("Rota interna do front abre a aplicacao", status == 200 and b'id="root"' in body, f"HTTP {status}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--api", type=base_url, default=API)
    parser.add_argument("--front", type=base_url, default=FRONT)
    parser.add_argument("--esperar", type=int, default=180, help="segundos para o banco sair da pausa (padrao 180)")
    args = parser.parse_args(argv)
    if not 0 <= args.esperar <= 900:
        parser.error("--esperar deve ficar entre 0 e 900")
    report = Report()
    print(f"API:   {args.api}\nFront: {args.front}\n")
    check_api(args.api, args.front, report, args.esperar)
    check_front(args.api, args.front, report)
    return report.finish()


if __name__ == "__main__":
    sys.exit(main())
