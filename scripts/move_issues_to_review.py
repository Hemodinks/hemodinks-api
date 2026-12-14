#!/usr/bin/env python3
"""Move issues entregues na branch developer para a fase "Review" dos GitHub Projects.

Uma issue conta como entregue na developer quando um PR mergeado nessa branch a referencia:
- nome da branch com `issue-<N>` (ex.: feat/issue-262-newrelic);
- `#<N>` no título do PR (ex.: "fix(api): ... (#227)");
- palavra-chave no corpo: closes/fixes/resolves/refs #<N> ou owner/repo#<N>.

Para cada projeto em que a issue está, o campo "Status" passa para a opção cujo nome começa
com "Review". Issues em "Done" ou já em Review não são alteradas; issues fechadas também não.

Uso:
  python scripts/move_issues_to_review.py --pr 123            # um PR (evento de merge)
  python scripts/move_issues_to_review.py --scan 30           # últimos 30 PRs mergeados na developer
  python scripts/move_issues_to_review.py --scan 30 --dry-run # só mostra o que faria

Token em PROJECTS_TOKEN (PAT com acesso de leitura ao repositório e escrita em Projects).
Só usa a biblioteca padrão.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.request

API_URL = "https://api.github.com/graphql"
BASE_BRANCH = "developer"
STATUS_FIELD = "Status"
TARGET_PREFIX = "review"
PROTECTED_STATUSES = {"done"}

BRANCH_RE = re.compile(r"(?:^|[/_-])issue-(\d+)(?:\D|$)", re.IGNORECASE)
TITLE_RE = re.compile(r"(?<![\w/])#(\d+)\b")
BODY_RE = re.compile(
    r"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?|refs?|issue)\b[:\s]+"
    r"(?:([\w.-]+)/([\w.-]+))?#(\d+)\b",
    re.IGNORECASE,
)


def graphql(token: str, query: str, variables: dict) -> dict:
    payload = json.dumps({"query": query, "variables": variables}).encode()
    request = urllib.request.Request(
        API_URL,
        data=payload,
        headers={
            "Authorization": f"Bearer {token}",
            "Content-Type": "application/json",
            "User-Agent": "issue-review-status",
        },
    )
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            body = json.load(response)
    except urllib.error.HTTPError as error:
        raise SystemExit(f"GitHub GraphQL respondeu HTTP {error.code}.") from None
    if body.get("errors"):
        messages = "; ".join(e.get("message", "?") for e in body["errors"])
        raise RuntimeError(messages)
    return body["data"]


PR_FIELDS = "number merged baseRefName headRefName title body url"

PR_QUERY = f"""
query($owner: String!, $repo: String!, $number: Int!) {{
  repository(owner: $owner, name: $repo) {{ pullRequest(number: $number) {{ {PR_FIELDS} }} }}
}}"""

SCAN_QUERY = f"""
query($owner: String!, $repo: String!, $limit: Int!, $base: String!) {{
  repository(owner: $owner, name: $repo) {{
    pullRequests(baseRefName: $base, states: MERGED, first: $limit,
                 orderBy: {{field: UPDATED_AT, direction: DESC}}) {{ nodes {{ {PR_FIELDS} }} }}
  }}
}}"""

ISSUE_QUERY = """
query($owner: String!, $repo: String!, $number: Int!, $field: String!) {
  repository(owner: $owner, name: $repo) {
    issueOrPullRequest(number: $number) {
      __typename
      ... on Issue {
        number state title
        projectItems(first: 20) {
          nodes {
            id
            project {
              id title
              field(name: $field) {
                ... on ProjectV2SingleSelectField { id options { id name } }
              }
            }
            fieldValueByName(name: $field) {
              ... on ProjectV2ItemFieldSingleSelectValue { name }
            }
          }
        }
      }
    }
  }
}"""

UPDATE_MUTATION = """
mutation($project: ID!, $item: ID!, $field: ID!, $option: String!) {
  updateProjectV2ItemFieldValue(input: {
    projectId: $project, itemId: $item, fieldId: $field,
    value: { singleSelectOptionId: $option }
  }) { projectV2Item { id } }
}"""


def issue_refs(pr: dict, owner: str, repo: str) -> set[tuple[str, str, int]]:
    refs: set[tuple[str, str, int]] = set()
    for match in BRANCH_RE.finditer(pr.get("headRefName") or ""):
        refs.add((owner, repo, int(match.group(1))))
    for match in TITLE_RE.finditer(pr.get("title") or ""):
        refs.add((owner, repo, int(match.group(1))))
    for match in BODY_RE.finditer(pr.get("body") or ""):
        ref_owner, ref_repo, number = match.groups()
        refs.add((ref_owner or owner, ref_repo or repo, int(number)))
    refs.discard((owner, repo, pr["number"]))
    return refs


def move_issue(token: str, owner: str, repo: str, number: int, dry_run: bool) -> int:
    label = f"{owner}/{repo}#{number}"
    try:
        data = graphql(token, ISSUE_QUERY, {"owner": owner, "repo": repo, "number": number, "field": STATUS_FIELD})
    except RuntimeError as error:
        print(f"  {label}: ignorada ({error})")
        return 0
    issue = (data.get("repository") or {}).get("issueOrPullRequest")
    if not issue or issue.get("__typename") != "Issue":
        print(f"  {label}: não é issue, ignorada")
        return 0
    if issue["state"] != "OPEN":
        print(f"  {label}: issue fechada, mantida")
        return 0

    moved = 0
    items = issue["projectItems"]["nodes"]
    if not items:
        print(f"  {label}: fora de projetos")
    for item in items:
        project = item["project"]
        field = project.get("field") or {}
        current = (item.get("fieldValueByName") or {}).get("name") or "(vazio)"
        target = next((o for o in field.get("options", []) if o["name"].lower().startswith(TARGET_PREFIX)), None)
        where = f"  {label} em '{project['title']}'"
        if not target:
            print(f"{where}: sem opção Review no campo {STATUS_FIELD}")
            continue
        if current.lower().startswith(TARGET_PREFIX) or current.lower() in PROTECTED_STATUSES:
            print(f"{where}: já em '{current}', mantida")
            continue
        if dry_run:
            print(f"{where}: '{current}' -> '{target['name']}' (dry-run)")
        else:
            graphql(token, UPDATE_MUTATION, {
                "project": project["id"], "item": item["id"],
                "field": field["id"], "option": target["id"],
            })
            print(f"{where}: '{current}' -> '{target['name']}'")
        moved += 1
    return moved


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--pr", type=int, help="número do PR mergeado")
    mode.add_argument("--scan", type=int, help="quantos PRs mergeados recentes da developer verificar (máx. 100)")
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY"), help="owner/repo")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    token = os.environ.get("PROJECTS_TOKEN")
    if not token:
        print("::error::Defina o secret PROJECTS_TOKEN (PAT com escrita em Projects).")
        return 1
    if not args.repo or "/" not in args.repo:
        print("::error::Informe --repo owner/repo.")
        return 1
    owner, repo = args.repo.split("/", 1)

    if args.pr:
        pr = graphql(token, PR_QUERY, {"owner": owner, "repo": repo, "number": args.pr})["repository"]["pullRequest"]
        prs = [pr] if pr else []
    else:
        limit = max(1, min(args.scan, 100))
        prs = graphql(token, SCAN_QUERY, {"owner": owner, "repo": repo, "limit": limit, "base": BASE_BRANCH})[
            "repository"]["pullRequests"]["nodes"]

    total = 0
    seen: set[tuple[str, str, int]] = set()
    for pr in prs:
        if not pr["merged"] or pr["baseRefName"] != BASE_BRANCH:
            print(f"PR #{pr['number']}: não mergeado na {BASE_BRANCH}, ignorado")
            continue
        if pr["headRefName"] in ("main", "master"):
            continue  # sincronização main -> developer não entrega issue nova
        refs = issue_refs(pr, owner, repo) - seen
        if not refs:
            continue
        print(f"PR #{pr['number']} ({pr['headRefName']}):")
        for ref in sorted(refs):
            seen.add(ref)
            total += move_issue(token, *ref, dry_run=args.dry_run)

    print(f"Itens {'a mover' if args.dry_run else 'movidos'} para Review: {total}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
