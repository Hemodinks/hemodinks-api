#!/usr/bin/env bash
# #472: atualiza a API local (container hemodinks-api-local) com o código atual sem perder a configuração.
#
#   scripts/local/recriar-api-local.sh [--gerar-vapid] [--sem-build] [--email-mailhog | --email-gmail]
#
# 1. Garante o SQL local (hemodinks-sqlserver-dev, sqlserver/docker-compose.yml) no ar e aceitando conexões.
# 2. Reconstrói a imagem hemodinks-api:local a partir do repositório.
# 3. Recria o container com as mesmas variáveis do atual (menos as que já vêm da imagem), mesma rede e porta,
#    por um env-file temporário (permissão 600) apagado ao final. O .env do repositório não é lido.
# 4. Espera /healthz responder 200. Em Development as migrations pendentes são aplicadas no startup
#    (Database:RunMigrationsOnStartup); o script confere isso pelo log, sem exibir o log.
#    Se a API nova não subir, volta o container anterior.
#
# --gerar-vapid: só se o container não tiver Push__*, gera um par VAPID local com openssl (sem exibir).
# --email-mailhog: e-mails vão para o MailHog (extensão do Docker Desktop, SMTP 1025 publicado no host, caixa em
#   http://localhost:8025), sem TLS e com credenciais fictícias. Nada sai para fora da máquina.
# --email-gmail: volta ao SMTP real, lendo do .env só as variáveis Email__* (o resto do .env não é lido).
# Sem nenhuma das duas, o e-mail fica como está no container atual.
# Nenhum valor de variável é impresso; só nomes.
set -euo pipefail

API=hemodinks-api-local
SQL=hemodinks-sqlserver-dev
IMAGE=hemodinks-api:local
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
HEALTH_TIMEOUT="${HEALTH_TIMEOUT:-180}"
GERAR_VAPID=0
BUILD=1
EMAIL_MODE=

for arg in "$@"; do
  case "$arg" in
    --gerar-vapid) GERAR_VAPID=1 ;;
    --sem-build) BUILD=0 ;;
    --email-mailhog) EMAIL_MODE=mailhog ;;
    --email-gmail) EMAIL_MODE=gmail ;;
    -h|--help) sed -n '2,20p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Opção desconhecida: $arg" >&2; exit 2 ;;
  esac
done

fail() { echo "ERRO: $*" >&2; exit 1; }
log() { echo "==> $*"; }

docker info >/dev/null 2>&1 || fail "Docker não está respondendo. Abra o Docker Desktop."
docker container inspect "$API" >/dev/null 2>&1 \
  || fail "Container $API não existe. Crie-o uma vez manualmente (ver PRIMEIRA_EXECUCAO.md, 'Atualizar a API local'); o script só o recria."

workdir="$(mktemp -d)"
envfile="$workdir/api.env"
backup="$API-anterior"
cleanup() {
  rm -rf "$workdir"
}
trap cleanup EXIT
umask 077

# --- 1. SQL --------------------------------------------------------------------------------------------------
if [ "$(docker inspect -f '{{.State.Running}}' "$SQL" 2>/dev/null || echo missing)" != "true" ]; then
  if docker container inspect "$SQL" >/dev/null 2>&1; then
    log "Iniciando $SQL"
    docker start "$SQL" >/dev/null
  else
    log "Criando $SQL (sqlserver/docker-compose.yml)"
    docker compose -f "$ROOT/sqlserver/docker-compose.yml" up -d >/dev/null
  fi
fi
log "Aguardando o SQL aceitar conexões"
for i in $(seq 1 60); do
  # A senha é lida dentro do próprio container, nunca passa por este terminal.
  if docker exec "$SQL" bash -c 'p=$(ls /opt/mssql-tools*/bin/sqlcmd 2>/dev/null | head -1); [ -n "$p" ] && "$p" -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -l 5 -h -1 -Q "SET NOCOUNT ON; SELECT 1" >/dev/null 2>&1'; then
    break
  fi
  [ "$i" = 60 ] && fail "$SQL não respondeu em 120 s."
  sleep 2
done

# --- 2. Configuração do container atual -----------------------------------------------------------------------
old_image_id="$(docker inspect -f '{{.Image}}' "$API")"
docker image inspect "$old_image_id" --format '{{range .Config.Env}}{{println .}}{{end}}' | sed '/^$/d' > "$workdir/image.env"
docker inspect "$API" --format '{{range .Config.Env}}{{println .}}{{end}}' | sed '/^$/d' \
  | { grep -vxFf "$workdir/image.env" || true; } > "$envfile"
[ -s "$envfile" ] || fail "O container $API não tem variáveis próprias; nada a preservar."
grep -q '^ConnectionStrings__DefaultConnection=' "$envfile" \
  || fail "O container $API não tem ConnectionStrings__DefaultConnection."
if ! grep -qx 'ASPNETCORE_ENVIRONMENT=Development' "$envfile"; then
  echo "AVISO: o container não está em Development; as migrations não rodam no startup." >&2
fi

network="$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{println $k}}{{end}}' "$API" | sed '/^$/d' | head -1)"
ports="$(docker inspect -f '{{range $p, $b := .HostConfig.PortBindings}}{{range $b}}{{printf "%s:%s:%s\n" .HostIp .HostPort $p}}{{end}}{{end}}' "$API" | sed '/^$/d')"
restart="$(docker inspect -f '{{.HostConfig.RestartPolicy.Name}}' "$API")"
run_args=(--name "$API" --env-file "$envfile")
[ -n "$network" ] && run_args+=(--network "$network")
while IFS= read -r p; do
  [ -z "$p" ] && continue
  host_ip="${p%%:*}"; rest="${p#*:}"
  if [ -n "$host_ip" ]; then run_args+=(-p "$host_ip:${rest%/tcp}"); else run_args+=(-p "${rest%/tcp}"); fi
done <<< "$ports"
[ -n "$restart" ] && [ "$restart" != "no" ] && run_args+=(--restart "$restart")
health_port="$(printf '%s\n' "$ports" | head -1 | cut -d: -f2)"
[ -n "$health_port" ] || fail "O container $API não publica porta no host."

# --- VAPID opcional -------------------------------------------------------------------------------------------
if [ "$GERAR_VAPID" = 1 ]; then
  if grep -q '^Push__' "$envfile"; then
    log "Push__* já configurado; --gerar-vapid ignorado (gerar outro par invalidaria as inscrições)."
  else
    command -v openssl >/dev/null || fail "openssl não encontrado para gerar o par VAPID."
    b64url() { base64 | tr '+/' '-_' | tr -d '=\n'; }
    openssl ecparam -name prime256v1 -genkey -noout -out "$workdir/vapid.pem" 2>/dev/null
    # DER SEC1 de P-256: 7 bytes de cabeçalho e a chave privada de 32 bytes; a pública são os 65 bytes finais.
    private="$(openssl ec -in "$workdir/vapid.pem" -outform DER 2>/dev/null | tail -c +8 | head -c 32 | b64url)"
    public="$(openssl ec -in "$workdir/vapid.pem" -pubout -outform DER 2>/dev/null | tail -c 65 | b64url)"
    [ "${#private}" = 43 ] && [ "${#public}" = 87 ] || fail "Falha ao gerar o par VAPID."
    printf 'Push__VapidPublicKey=%s\nPush__VapidPrivateKey=%s\nPush__Subject=%s\n' \
      "$public" "$private" "mailto:suporte@hemodinks.local" >> "$envfile"
    unset private public
    log "Par VAPID local gerado (Push__VapidPublicKey, Push__VapidPrivateKey, Push__Subject)."
  fi
fi

# --- E-mail opcional (MailHog ou SMTP do .env) ---------------------------------------------------------------
set_env() {
  { grep -v "^$1=" "$envfile" || true; } > "$workdir/env.tmp"
  printf '%s=%s\n' "$1" "$2" >> "$workdir/env.tmp"
  mv "$workdir/env.tmp" "$envfile"
}
if [ "$EMAIL_MODE" = mailhog ]; then
  set_env Email__Provider Smtp
  set_env Email__Smtp__Host host.docker.internal
  set_env Email__Smtp__Port 1025
  set_env Email__Smtp__EnableSsl false
  set_env Email__Smtp__Username mailhog
  set_env Email__Smtp__Password mailhog
  grep -q '^Email__FromEmail=.' "$envfile" || set_env Email__FromEmail nao-responda@hemodinks.local
  # Sem a URL do front o e-mail de reset de senha falha antes do SMTP; mesmo padrão do .env.example e do docker-compose.yml.
  grep -q '^Frontend__ResetPasswordUrl=.' "$envfile" || set_env Frontend__ResetPasswordUrl http://localhost:5173/reset-password
  if ! (exec 3<>/dev/tcp/127.0.0.1/1025) 2>/dev/null; then
    echo "AVISO: nada escutando em 127.0.0.1:1025. Ligue o MailHog na extensão do Docker Desktop com a porta SMTP publicada." >&2
  fi
  log "E-mail: MailHog (host.docker.internal:1025, sem TLS); caixa em http://localhost:8025"
elif [ "$EMAIL_MODE" = gmail ]; then
  [ -f "$ROOT/.env" ] || fail "--email-gmail precisa do .env na raiz do repositório."
  # Só as linhas Email__* do .env; valores nunca são impressos.
  sed -n 's/\r$//; /^Email__[A-Za-z_]*=/p' "$ROOT/.env" | sed -E 's/^([^=]+)="(.*)"$/\1=\2/' > "$workdir/email.env"
  for k in Email__Provider Email__Smtp__Host Email__Smtp__Username Email__Smtp__Password Email__FromEmail; do
    grep -q "^$k=." "$workdir/email.env" || fail "--email-gmail: $k ausente ou vazio no .env."
  done
  { grep -v '^Email__' "$envfile" || true; } > "$workdir/env.tmp"
  cat "$workdir/email.env" >> "$workdir/env.tmp"
  mv "$workdir/env.tmp" "$envfile"
  log "E-mail: SMTP do .env ($(cut -d= -f1 "$workdir/email.env" | sort | tr '\n' ' '))"
fi

# --- 3. Imagem ------------------------------------------------------------------------------------------------
if [ "$BUILD" = 1 ]; then
  log "Construindo $IMAGE"
  docker build -q -t "$IMAGE" "$ROOT" >/dev/null || fail "Build da imagem falhou (rode 'docker build -t $IMAGE .' para ver o erro)."
fi

# --- 4. Troca do container com volta automática ---------------------------------------------------------------
docker rm -f "$backup" >/dev/null 2>&1 || true
docker stop "$API" >/dev/null
docker rename "$API" "$backup"

rollback() {
  echo "ERRO: $1 Voltando o container anterior." >&2
  docker rm -f "$API-falhou" >/dev/null 2>&1 || true
  if docker container inspect "$API" >/dev/null 2>&1; then
    docker stop "$API" >/dev/null 2>&1 || true
    docker rename "$API" "$API-falhou"
    echo "O container novo ficou parado como $API-falhou; veja o motivo com: docker logs $API-falhou" >&2
  fi
  docker rename "$backup" "$API"
  docker start "$API" >/dev/null
  echo "Container anterior restaurado." >&2
  exit 1
}

docker run -d "${run_args[@]}" "$IMAGE" >/dev/null || rollback "docker run falhou."
log "Recriado $API com: $(cut -d= -f1 "$envfile" | sort | tr '\n' ' ')"

log "Aguardando /healthz na porta $health_port"
ok=0
for _ in $(seq 1 "$HEALTH_TIMEOUT"); do
  [ "$(docker inspect -f '{{.State.Running}}' "$API" 2>/dev/null)" = "true" ] || break
  if [ "$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:$health_port/healthz" || true)" = 200 ]; then ok=1; break; fi
  sleep 1
done
if [ "$ok" != 1 ]; then
  rollback "a API nova não respondeu /healthz 200 em ${HEALTH_TIMEOUT} s."
fi

# Só o resultado das migrations, nunca linhas do log.
if docker logs "$API" 2>&1 | grep -q "Nenhuma migration pendente"; then
  log "Migrations: nada pendente."
elif docker logs "$API" 2>&1 | grep -q "migration(s) pendente(s)"; then
  log "Migrations pendentes encontradas e aplicadas no startup."
fi

docker rm "$backup" >/dev/null
docker rm -f "$API-falhou" >/dev/null 2>&1 || true
log "Pronto: API local atualizada em http://127.0.0.1:$health_port"
