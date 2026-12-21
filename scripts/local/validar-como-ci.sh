#!/usr/bin/env bash
# #473: roda localmente a mesma validação do job "Build and test" do CI, para diagnóstico quando o GitHub Actions
# está fora do ar (docs/contingencia-github-actions.md).
#
#   scripts/local/validar-como-ci.sh [--sem-cobertura]
#
# Não substitui os checks obrigatórios do PR: o merge continua dependendo do CI verde (nunca --admin) e o deploy
# só sai pelos workflows. O script não faz commit, push, merge nem deploy.
#
# Passos (iguais ao ci.yml): os mesmos test_*.py de scripts que o ci.yml roda (lidos dele), dotnet tool restore, restore --locked-mode,
# auditoria de vulnerabilidades NuGet, build Release, Test-Migrations.ps1 -NoBuild, testes em todas as partes
# (scripts/ci_test_shards.py, mesmo filtro e TRX), cobertura (scripts/check_coverage.py) e o portão
# scripts/check-test-results.py --suite api (zero falhas, zero ignorados, testes SQL obrigatórios).
#
# Exige HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING apontando para um SQL Server com Full-Text Search
# (PRIMEIRA_EXECUCAO.md, "Testes com SQL Server"): sem ele os testes SQL são ignorados e o portão reprova, como no CI.
# O valor nunca é impresso.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
OUT="$ROOT/TestResults/local-ci"
COVERAGE=1
for arg in "$@"; do
  case "$arg" in
    --sem-cobertura) COVERAGE=0 ;;
    -h|--help) sed -n '2,17p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Opção desconhecida: $arg" >&2; exit 2 ;;
  esac
done

fail() { echo "ERRO: $*" >&2; exit 1; }
step() { echo; echo "==> $*"; }

# No Windows, "python3" pode ser o atalho da Microsoft Store; o lançador "py -3" é o Python instalado.
if command -v py >/dev/null 2>&1 && py -3 --version >/dev/null 2>&1; then PY=(py -3)
elif python3 --version >/dev/null 2>&1; then PY=(python3)
else fail "Python 3 não encontrado."; fi
command -v pwsh >/dev/null 2>&1 || fail "PowerShell 7 (pwsh) não encontrado; o CI valida migrations com ele."
[ -n "${HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING:-}" ] \
  || fail "Defina HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING (SQL com Full-Text Search). Veja PRIMEIRA_EXECUCAO.md."

cd "$ROOT"
started=$(date +%s)
rm -rf "$OUT"
mkdir -p "$OUT"

NOT_REPRODUCED=()

# Mesma lista de testes de scripts que o ci.yml roda, lida do próprio workflow para não divergir.
step "Regras dos scripts (os mesmos test_*.py do ci.yml)"
mapfile -t script_tests < <(grep -oE -- '-p test_[a-z0-9_]+\.py' .github/workflows/ci.yml | awk '{print $2}' | sort -u)
[ "${#script_tests[@]}" -gt 0 ] || fail "Nenhum teste de script encontrado no ci.yml."
for t in "${script_tests[@]}"; do
  # Os testes dos scripts de deploy executam os scripts reais e precisam de jq (o runner do CI tem).
  if [ "$t" = test_production_deployment_gates.py ] && ! command -v jq >/dev/null 2>&1; then
    NOT_REPRODUCED+=("$t (precisa de jq)"); continue
  fi
  # jq do Windows grava CRLF e os scripts de deploy comparam a saida dele: falharia sem defeito real.
  if [ "$t" = test_production_deployment_gates.py ] && jq -rn '"a"' | od -c | grep -q '\\r'; then
    NOT_REPRODUCED+=("$t (jq com CRLF: use um jq que rode com -b)"); continue
  fi
  echo "-- $t"
  "${PY[@]}" -B -m unittest discover -s scripts/tests -p "$t"
done
pwsh -NoProfile -File ./scripts/tests/test_bootstrap_proxy.ps1
"${PY[@]}" -B scripts/newrelic_observability.py validate
if command -v shellcheck >/dev/null 2>&1; then
  shellcheck scripts/deploy/*.sh scripts/Enforce-ProductionRevisionPolicy.sh
else
  NOT_REPRODUCED+=("shellcheck dos scripts de deploy (shellcheck ausente)")
fi

step "Restore"
dotnet tool restore
dotnet restore ./HemodinksAPI.slnx --locked-mode

step "Auditoria de vulnerabilidades NuGet"
dotnet list ./HemodinksAPI.slnx package --vulnerable --include-transitive --format json > "$OUT/nuget-vulnerabilities.json"
"${PY[@]}" -B scripts/check_nuget_vulnerabilities.py "$OUT/nuget-vulnerabilities.json"

step "Build Release"
dotnet build ./HemodinksAPI.slnx --configuration Release --no-restore

step "Migrations (Test-Migrations.ps1)"
pwsh -NoProfile -File ./scripts/Test-Migrations.ps1 -NoBuild -Configuration Release

PARTS="$("${PY[@]}" -B scripts/ci_test_shards.py --parts | tr -d '\r')"
for part in $(seq 1 "$PARTS"); do
  step "Testes, parte $part/$PARTS"
  filter="$("${PY[@]}" -B scripts/ci_test_shards.py "$part")"
  coverage_args=()
  [ "$COVERAGE" = 1 ] && coverage_args=(--coverlet --coverlet-output-format cobertura --coverlet-exclude-by-file "**/Migrations/*.cs")
  # Sem "|| true": falha de teste já reprova aqui, mas o TRX fica salvo para o portão e para a análise.
  dotnet test ./HemodinksAPI.slnx --configuration Release --no-build --filter "$filter" --timeout 20m \
    --report-xunit-trx --report-xunit-trx-filename "test-results-$part.trx" --results-directory "$OUT" \
    "${coverage_args[@]}"
  for report in "$OUT"/coverage.cobertura.*.xml; do
    case "$report" in *.part?.xml) continue ;; esac
    [ -e "$report" ] && mv "$report" "${report%.xml}.part$part.xml"
  done
done

if [ "$COVERAGE" = 1 ]; then
  step "Cobertura (pisos de alto risco)"
  "${PY[@]}" -B scripts/check_coverage.py "$OUT"/coverage.cobertura.*.xml
fi

step "Portão de resultados (check-test-results.py)"
trx=(); for part in $(seq 1 "$PARTS"); do trx+=("$OUT/test-results-$part.trx"); done
"${PY[@]}" -B scripts/check-test-results.py --suite api "${trx[@]}"

echo
echo "OK: validação equivalente ao CI passou em $(( ($(date +%s) - started) / 60 )) min. Resultados em TestResults/local-ci."
if [ "${#NOT_REPRODUCED[@]}" -gt 0 ]; then
  echo "AVISO: não reproduzido localmente (fica só no CI):"
  printf '  - %s\n' "${NOT_REPRODUCED[@]}"
fi
echo "Isto é diagnóstico: o PR só mergeia com os checks do GitHub verdes."
