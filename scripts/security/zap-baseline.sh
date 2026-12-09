#!/usr/bin/env bash
# Varredura DAST passiva (OWASP ZAP baseline, sem ataque) contra a API em containers descartáveis (#474).
#
# Sobe SQL Server (com Full-Text Search) e a API numa rede Docker própria, com senhas, chave JWT e chaves de CPF
# geradas a cada execução, entra com um usuário do seed e roda o plano passivo do ZAP (Automation Framework): spider + regras passivas sobre as
# rotas públicas e autenticadas (importadas do OpenAPI). Nada é enviado a homologação ou produção.
# A importação do OpenAPI faz uma requisição de exemplo por operação (inclusive POST/PUT/DELETE) no banco descartável.
#
#   scripts/security/zap-baseline.sh               # relatórios em artifacts/zap/
#   scripts/security/zap-baseline.sh --sem-build   # reaproveita a imagem hemodinks-api:zap
#   ZAP_OUT=/outra/pasta scripts/security/zap-baseline.sh
#
# Plano e falsos positivos: scripts/security/zap-plan.yaml (job alertFilter, com o motivo de cada um).
# Usado também pelo workflow manual .github/workflows/zap-baseline.yml. Precisa de docker, curl e openssl.
set -euo pipefail

cd "$(dirname "$0")/../.."

# Imagem stable de 08/12/2026, fixada por digest. Para atualizar: docker buildx imagetools inspect ghcr.io/zaproxy/zaproxy:stable
ZAP_IMAGE="${ZAP_IMAGE:-ghcr.io/zaproxy/zaproxy@sha256:d0fa70b1d435b883ed66ab97f8b50a5406dc75e9fbaeef80a8884293c8f9437c}"
SQL_IMAGE="${SQL_IMAGE:-hemodinks-sqlserver:2022-fts}"
API_IMAGE="${API_IMAGE:-hemodinks-api:zap}"
API_PORT="${ZAP_API_PORT:-18080}"
OUT="${ZAP_OUT:-artifacts/zap}"
SEED_EMAIL="maria.silva@email.com"   # médico do seed (UserSeeder); a senha é gerada abaixo
CLINIC_SLUG="hemodinks"
BUILD=1

for arg in "$@"; do
  case "$arg" in
    --sem-build) BUILD=0 ;;
    *) echo "uso: $0 [--sem-build]" >&2; exit 2 ;;
  esac
done

fail() { echo "ERRO: $*" >&2; exit 1; }
step() { echo "==> $*"; }
for tool in docker curl openssl; do command -v "$tool" >/dev/null || fail "$tool não encontrado"; done

# Git Bash no Windows: o docker.exe precisa do caminho do Windows para montar volumes.
host_path() { if command -v cygpath >/dev/null; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
export MSYS_NO_PATHCONV=1

RUN_ID="$(openssl rand -hex 4)"
NET="hemodinks-zap-$RUN_ID"
SQL="hemodinks-zap-sql-$RUN_ID"
API="hemodinks-zap-api-$RUN_ID"
WORK="$(mktemp -d)"
# Git Bash: com a conversão de caminhos desligada, os executáveis do Windows (openssl, docker) precisam de C:/...
if command -v cygpath >/dev/null; then WORK="$(cygpath -m "$WORK")"; fi
cleanup() {
  docker rm -f "$API" "$SQL" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
  rm -rf "$WORK"
}
trap cleanup EXIT

# Segredos descartáveis desta execução: só existem nos containers e em $WORK (apagado no fim). Nunca são impressos.
umask 077
SA_PASSWORD="Zap-$(openssl rand -hex 16)-Aa1"
SEED_PASSWORD="Zap-$(openssl rand -hex 16)-Bb2"
PFX_PASSWORD="$(openssl rand -hex 16)"
openssl req -x509 -newkey rsa:2048 -nodes -keyout "$WORK/cpf.key" -out "$WORK/cpf.crt" -days 2 -subj "/CN=hemodinks-zap" >/dev/null 2>&1
openssl pkcs12 -export -out "$WORK/cpf.pfx" -inkey "$WORK/cpf.key" -in "$WORK/cpf.crt" -passout "pass:$PFX_PASSWORD" >/dev/null 2>&1
{
  echo "ASPNETCORE_ENVIRONMENT=Staging"
  echo "ConnectionStrings__DefaultConnection=Server=$SQL;Database=HemodinksZap;User Id=sa;Password=$SA_PASSWORD;TrustServerCertificate=true;Encrypt=false"
  echo "JwtSettings__SecretKey=$(openssl rand -hex 32)"
  echo "JwtSettings__Issuer=HemodinksAPI"
  echo "JwtSettings__Audience=HemodinksAPI"
  echo "CpfProtection__CertificateBase64=$(openssl base64 -A -in "$WORK/cpf.pfx")"
  echo "CpfProtection__CertificatePassword=$PFX_PASSWORD"
  echo "CpfProtection__LookupHashKey=$(openssl rand -base64 32)"
  echo "Cors__AllowedOrigins__0=https://hemodinks.example"
  echo "Database__RunMigrationsOnStartup=true"
  echo "Database__RunMaintenanceOnStartup=true"
  echo "Seed__UsersOnStartup=true"
  echo "Seed__CbhpmOnStartup=false"
  echo "Seed__InitialPassword=$SEED_PASSWORD"
  echo "EventReminders__RunHostedProcessor=false"
  echo "AsyncQueues__Enabled=false"
} > "$WORK/api.env"
umask 022

step "Rede e SQL Server ($SQL_IMAGE)"
docker network create "$NET" >/dev/null
if ! docker image inspect "$SQL_IMAGE" >/dev/null 2>&1; then
  docker build -q -t "$SQL_IMAGE" -f sqlserver/Dockerfile.fts sqlserver >/dev/null
fi
printf 'ACCEPT_EULA=Y\nMSSQL_PID=Developer\nMSSQL_SA_PASSWORD=%s\n' "$SA_PASSWORD" > "$WORK/sql.env"
docker run -d --name "$SQL" --network "$NET" --env-file "$(host_path "$WORK/sql.env")" "$SQL_IMAGE" >/dev/null
for i in $(seq 1 60); do
  if docker exec "$SQL" sh -c '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -Q "SELECT 1"' >/dev/null 2>&1; then break; fi
  [ "$i" = 60 ] && fail "SQL Server não respondeu"
  sleep 3
done

if [ "$BUILD" = 1 ] || ! docker image inspect "$API_IMAGE" >/dev/null 2>&1; then
  step "Build da API ($API_IMAGE)"
  docker build -q -t "$API_IMAGE" . >/dev/null
fi

start_api() {  # $1: ApiDocumentation__Enabled
  docker rm -f "$API" >/dev/null 2>&1 || true
  docker run -d --name "$API" --network "$NET" -p "127.0.0.1:$API_PORT:8080" \
    --env-file "$(host_path "$WORK/api.env")" -e "ApiDocumentation__Enabled=$1" "$API_IMAGE" >/dev/null
  for i in $(seq 1 90); do
    [ "$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:$API_PORT/healthz" || true)" = 200 ] && return 0
    sleep 2
  done
  docker logs --tail 40 "$API" 2>&1 | grep -viE "password|secret|token|connection" >&2 || true
  fail "API não ficou saudável"
}

mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"   # absoluto: ZAP_OUT pode ser relativo à raiz do repositório ou absoluto
if command -v cygpath >/dev/null; then OUT="$(cygpath -m "$OUT")"; fi
rm -f "$OUT"/zap-report.* "$OUT"/zap-plan.yaml "$OUT"/openapi.json "$OUT"/api-errors.log
chmod a+rwx "$OUT"   # o ZAP roda no container como usuário zap

step "OpenAPI (API com documentação ligada só para exportar as rotas)"
start_api true
curl -sf "http://127.0.0.1:$API_PORT/swagger/v1/swagger.json" -o "$OUT/openapi.json" || fail "OpenAPI indisponível"

step "API como em produção (sem documentação) e login do usuário do seed"
start_api false
login="$(curl -s -H "Content-Type: application/json" -H "X-Clinica-Slug: $CLINIC_SLUG" \
  -d "{\"email\":\"$SEED_EMAIL\",\"senha\":\"$SEED_PASSWORD\"}" "http://127.0.0.1:$API_PORT/api/users/authenticate")"
TOKEN="$(printf '%s' "$login" | sed -n 's/.*"token":"\([^"]*\)".*/\1/p')"
[ -n "$TOKEN" ] || fail "login do usuário do seed falhou"
[ -n "${GITHUB_ACTIONS:-}" ] && echo "::add-mask::$TOKEN"

step "ZAP Automation Framework (passivo) contra http://$API:8080"
cp scripts/security/zap-plan.yaml "$OUT/zap-plan.yaml"
# O token vai por variável de ambiente (ZAP_AUTH_HEADER*, suporte nativo do ZAP), fora da linha de comando.
export ZAP_TARGET="http://$API:8080" ZAP_AUTH_HEADER=Authorization ZAP_AUTH_HEADER_VALUE="Bearer $TOKEN" ZAP_AUTH_HEADER_SITE="$API"
set +e
docker run --rm --network "$NET" -v "$(host_path "$OUT"):/zap/wrk:rw"   -e ZAP_TARGET -e ZAP_AUTH_HEADER -e ZAP_AUTH_HEADER_VALUE -e ZAP_AUTH_HEADER_SITE   "$ZAP_IMAGE" zap.sh -cmd -autorun /zap/wrk/zap-plan.yaml
status=$?
set -e
rm -f "$OUT/openapi.json"
# Erros da API durante a varredura (para triar respostas 500), sem linhas que citem segredo, token ou conexão.
docker logs "$API" 2>&1 | grep -iE -A12 "fail|error|exception" | grep -viE "password|senha|secret|token|connection|bearer" > "$OUT/api-errors.log" || true

# 0 = plano concluído; diferente de 0 = erro em algum job do ZAP (os alertas não mudam o código: a triagem é manual).
[ -f "$OUT/zap-report.html" ] || fail "o ZAP não gerou o relatório (código $status)"
echo "Relatórios em $OUT/: zap-report.html, zap-report.md, zap-report.json, api-errors.log (código do ZAP: $status)"
exit "$status"
