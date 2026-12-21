#!/usr/bin/env python3
"""Checklist do proximo release: o que esta na developer e ainda nao chegou a main.

Gera um relatorio em Markdown com, para a API (git local) e o front (API publica do GitHub):
- PRs mergeados na developer e ausentes da main, e as issues que eles fecham ("Closes #N");
- migrations novas, com alerta para operacoes destrutivas (Drop/Rename/AlterColumn) a revisar;
- arquivos sensiveis ao deploy que mudaram (workflows, Dockerfile, appsettings, infra);
- se a ultima migration ja esta nos marcadores de schema exigidos pelo AGENTS.md.

So le: nao cria tag, nao abre PR, nao publica nada.

    python3 -B scripts/release_checklist.py                       # origin/main..origin/developer
    python3 -B scripts/release_checklist.py --no-github          # sem chamadas ao GitHub (so a API local)

GH_TOKEN ou GITHUB_TOKEN, se definido, e usado nas leituras do GitHub (limite maior); nunca e impresso.
"""
import argparse
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
API_REPO = "Hemodinks/hemodinks-api"
FRONT_REPO = "Hemodinks/hemodinks-front"
MIGRATIONS_DIR = "HemodinksAPI.Infrastructure/Data/Migrations/"
MIGRATION_FILE = re.compile(r"^HemodinksAPI\.Infrastructure/Data/Migrations/(\d{14}_[A-Za-z0-9_]+)\.cs$")
MERGE_SUBJECT = re.compile(r"^Merge pull request #(\d+) from ")
CLOSES = re.compile(r"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?)\s+(?:([\w.-]+/[\w.-]+))?#(\d+)", re.IGNORECASE)
DESTRUCTIVE = re.compile(r"\b(DropTable|DropColumn|DropIndex|DropForeignKey|RenameColumn|RenameTable|AlterColumn|Sql\()")
# Marcadores que precisam citar a ultima migration (AGENTS.md, secao Documentacao).
SCHEMA_MARKERS = (
    "scripts/ValidateRestoredDatabase.sql",
    "HemodinksAPI.Tests/RestoreDatabaseIntegrityTests.cs",
    "docs/issue-184-backup-recovery.md",
)
DEPLOY_SENSITIVE = (
    re.compile(r"^\.github/workflows/"),
    re.compile(r"(^|/)Dockerfile$"),
    re.compile(r"(^|/)appsettings[^/]*\.json$"),
    re.compile(r"^infra/"),
    re.compile(r"^docker-compose[^/]*\.ya?ml$"),
)


REF = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._/-]*$")


def valid_ref(value):
    """Nome de branch aceito: vai para o git e para a URL do GitHub, entao nada de '-' inicial, '..', '?' ou '#'."""
    if not REF.match(value) or ".." in value or value.endswith((".", "/", ".lock")):
        raise argparse.ArgumentTypeError(f"branch invalida: {value!r}")
    return value


def git(*args):
    return subprocess.run(["git", *args], cwd=ROOT, check=True, capture_output=True, text=True, encoding="utf-8").stdout


def parse_merges(log_text):
    """Commits de `git log --format=%H%x1f%s%x1f%b%x1e`: devolve [(pr, titulo, corpo)] dos merges de PR."""
    merges = []
    for record in log_text.split("\x1e"):
        parts = record.strip("\n").split("\x1f")
        if len(parts) < 3:
            continue
        _, subject, body = parts[0], parts[1], parts[2]
        match = MERGE_SUBJECT.match(subject)
        if match:
            title = next((line.strip() for line in body.splitlines() if line.strip()), "")
            merges.append((int(match.group(1)), title, body))
    return merges


def closed_issues(text, repository):
    """Issues fechadas por "Closes #N" (ou owner/repo#N) num corpo de PR, no repositorio indicado."""
    found = set()
    for match in CLOSES.finditer(text or ""):
        target = match.group(1) or repository
        if target.lower() == repository.lower():
            found.add(int(match.group(2)))
    return found


def new_migrations(changed_files):
    """Nomes das migrations adicionadas (sem Designer nem ModelSnapshot), em ordem cronologica."""
    names = [m.group(1) for path in changed_files if (m := MIGRATION_FILE.match(path))]
    return sorted(name for name in names if not name.endswith(".Designer"))


def destructive_operations(source):
    """Operacoes a revisar so no Up (o Down desfaz a migration e sempre tem Drop)."""
    up = source.split("void Down(", 1)[0]
    return sorted(set(DESTRUCTIVE.findall(up)))


def deploy_sensitive(changed_files):
    return sorted(path for path in changed_files if any(pattern.search(path) for pattern in DEPLOY_SENSITIVE))


def markers_missing(migration, read_text):
    """Marcadores de schema que ainda nao citam a migration (read_text(path) -> conteudo ou None)."""
    timestamp = migration.split("_", 1)[0]
    missing = []
    for path in SCHEMA_MARKERS:
        content = read_text(path)
        if content is None or (migration not in content and timestamp not in content):
            missing.append(path)
    return missing


class GitHub:
    def __init__(self, token):
        self.token = token

    def get(self, path):
        request = urllib.request.Request(f"https://api.github.com/{path}", headers={
            "Accept": "application/vnd.github+json", "User-Agent": "hemodinks-release-checklist"})
        if self.token:
            request.add_header("Authorization", f"Bearer {self.token}")
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)


def front_merges(github, base, head):
    comparison = github.get(f"repos/{FRONT_REPO}/compare/{base}...{head}")
    commits = comparison.get("commits", [])
    log = "".join(f"{c['sha']}\x1f{c['commit']['message'].split(chr(10), 1)[0]}\x1f"
                  f"{c['commit']['message'].split(chr(10), 1)[1] if chr(10) in c['commit']['message'] else ''}\x1e"
                  for c in commits)
    return comparison.get("total_commits", len(commits)), len(commits), parse_merges(log)


def pr_closes(github, repository, number):
    try:
        return closed_issues(github.get(f"repos/{repository}/pulls/{number}").get("body") or "", repository)
    except urllib.error.URLError:
        return set()


def render(sections):
    return "\n".join(sections).rstrip() + "\n"


def pr_lines(merges, closes_by_pr):
    lines = []
    for number, title, _ in sorted(merges):
        closes = closes_by_pr.get(number) or set()
        suffix = f" — fecha {', '.join(f'#{n}' for n in sorted(closes))}" if closes else ""
        lines.append(f"- #{number} {title}{suffix}")
    return lines or ["- (nenhum)"]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--base", default="main", type=valid_ref)
    parser.add_argument("--head", default="developer", type=valid_ref)
    parser.add_argument("--remote", default="origin", type=valid_ref)
    parser.add_argument("--no-github", action="store_true", help="nao consulta o GitHub (front e issues ficam de fora)")
    args = parser.parse_args(argv)

    base, head = f"{args.remote}/{args.base}", f"{args.remote}/{args.head}"
    api_log = git("log", "--first-parent", "--format=%H%x1f%s%x1f%b%x1e", f"{base}..{head}")
    api_merges = parse_merges(api_log)
    api_commits = int(git("rev-list", "--count", f"{base}..{head}").strip())
    changed = git("diff", "--name-only", "--diff-filter=AM", f"{base}...{head}").splitlines()
    added = git("diff", "--name-only", "--diff-filter=A", f"{base}...{head}").splitlines()
    migrations = new_migrations(added)

    github = None if args.no_github else GitHub(os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN"))
    sections = [f"# Checklist do release ({args.base} ← {args.head})", ""]

    closes = {}
    if github:
        for number, _, _ in api_merges:
            closes[number] = pr_closes(github, API_REPO, number)
    sections += [f"## API — {api_commits} commits, {len(api_merges)} PRs", "", *pr_lines(api_merges, closes), ""]

    sections += [f"## Migrations novas ({len(migrations)})", ""]
    if migrations:
        def show(path):
            try:
                return git("show", f"{head}:{path}")
            except subprocess.CalledProcessError:
                return None
        for name in migrations:
            operations = destructive_operations(show(f"{MIGRATIONS_DIR}{name}.cs") or "")
            flag = f" — **revisar:** {', '.join(operations)}" if operations else ""
            sections.append(f"- `{name}`{flag}")
        missing = markers_missing(migrations[-1], show)
        sections += ["", "Marcadores de schema com a última migration: "
                     + ("ok" if not missing else "**faltando em** " + ", ".join(f"`{p}`" for p in missing))]
    else:
        sections.append("- (nenhuma)")
    sections.append("")

    sensitive = deploy_sensitive(changed)
    sections += [f"## Arquivos sensíveis ao deploy ({len(sensitive)})", "",
                 *([f"- `{path}`" for path in sensitive] or ["- (nenhum)"]), ""]

    if github:
        try:
            total, listed, merges = front_merges(github, args.base, args.head)
            front_closes = {number: pr_closes(github, FRONT_REPO, number) for number, _, _ in merges}
            note = f" (lista parcial: {listed} de {total} commits)" if listed < total else ""
            sections += [f"## Front — {total} commits, {len(merges)} PRs{note}", "", *pr_lines(merges, front_closes), ""]
            closes.update({f"front#{n}": v for n, v in front_closes.items()})
        except urllib.error.URLError as error:
            sections += ["## Front", "", f"- não foi possível consultar o GitHub ({type(error).__name__})", ""]
        issues = sorted({f"api#{i}" for k, v in closes.items() if not str(k).startswith("front#") for i in v}
                        | {f"front#{i}" for k, v in closes.items() if str(k).startswith("front#") for i in v})
        sections += ["## Issues que fecham com o merge na main", "", *([f"- {i}" for i in issues] or ["- (nenhuma)"]), ""]

    sys.stdout.buffer.write(render(sections).encode("utf-8"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
