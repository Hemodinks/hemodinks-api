#!/usr/bin/env bash
# Ensaio local de restauração de backup (complementa a #184 e a #206 sem custo): backup nativo do banco de
# desenvolvimento, restauração num SQL Server descartável SEM REDE (cópia isolada) e verificação da cópia.
#
#   scripts/local/ensaiar-restauracao.sh [--container hemodinks-sqlserver-dev] [--banco HemodinksDBDev] [--manter]
#
# Passos: BACKUP COPY_ONLY WITH CHECKSUM (não mexe na cadeia de backups) → RESTORE VERIFYONLY → RESTORE como
# [restore184-ensaio-<data>] → DBCC CHECKDB → scripts/ValidateRestoredDatabase.sql (contrato da #184) → última
# migration e contagem de linhas por tabela comparadas com a origem. Mede o tempo de cada etapa (RTO local).
#
# Use só o banco local (dados fictícios/anonimizados); nunca aponte para produção. Senhas não são impressas:
# a da origem fica dentro do container dela e a do SQL descartável é gerada a cada execução.
# --manter deixa o container descartável e o .bak para inspeção (remova depois com docker rm -f).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
SOURCE=hemodinks-sqlserver-dev
DATABASE=HemodinksDBDev
KEEP=0
while [ $# -gt 0 ]; do
  case "$1" in
    --container) SOURCE="$2"; shift 2 ;;
    --banco) DATABASE="$2"; shift 2 ;;
    --manter) KEEP=1; shift ;;
    -h|--help) sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Opção desconhecida: $1" >&2; exit 2 ;;
  esac
done

fail() { echo "ERRO: $*" >&2; exit 1; }
step() { echo; echo "==> $*"; }
[[ "$DATABASE" =~ ^[A-Za-z0-9_]+$ ]] || fail "nome de banco inválido: $DATABASE"
[[ "$SOURCE" =~ ^[A-Za-z0-9][A-Za-z0-9_.-]*$ ]] || fail "nome de container inválido: $SOURCE"
command -v docker >/dev/null 2>&1 || fail "Docker não encontrado."
[ "$(docker inspect -f '{{.State.Running}}' "$SOURCE" 2>/dev/null)" = "true" ] || fail "container $SOURCE não está rodando."

export MSYS_NO_PATHCONV=1   # Git Bash: não converter /var/opt/... em caminho do Windows
SQLCMD=/opt/mssql-tools18/bin/sqlcmd
STAMP="$(date +%Y%m%d%H%M%S)"
TARGET="restore184-ensaio-$STAMP"
SCRATCH="hemodinks-restore-ensaio-$STAMP"
BAK=/var/opt/mssql/backup/ensaio-$STAMP.bak
TMP="$(mktemp -d)"
# docker.exe no Windows não entende /tmp do Git Bash: caminho do host em formato C:/...
HOST_TMP="$(cygpath -m "$TMP" 2>/dev/null || echo "$TMP")"
IMAGE="$(docker inspect -f '{{.Config.Image}}' "$SOURCE")"
# Senha do SQL descartável: só em variável de ambiente (docker run -e NOME sem valor), nunca na linha de comando.
random_hex() { od -An -N16 -tx1 /dev/urandom | tr -d ' \n'; }
# Maiúsculas + minúsculas + dígitos + símbolo (política de senha do SQL Server), tudo aleatório a cada execução.
MSSQL_SA_PASSWORD="$(random_hex | tr 'a-f' 'A-F')$(random_hex)#"
export MSSQL_SA_PASSWORD

cleanup() {
  docker exec "$SOURCE" rm -f "$BAK" >/dev/null 2>&1 || true
  if [ "$KEEP" = 0 ]; then
    docker rm -f "$SCRATCH" >/dev/null 2>&1 || true
    rm -rf "$TMP"
  else
    echo "Mantidos: container $SCRATCH e $TMP (remova com docker rm -f $SCRATCH; rm -rf \"$TMP\")."
  fi
}
trap cleanup EXIT

# sqlcmd dentro de um container, com a senha lida do ambiente dele e passada por SQLCMDPASSWORD (fora dos argumentos,
# que apareceriam no ps). -b: erro SQL vira código de saída.
src() { docker exec "$SOURCE" bash -c "SQLCMDPASSWORD=\"\$MSSQL_SA_PASSWORD\" $SQLCMD -S 127.0.0.1 -U sa -l 15 -C -b $1"; }
dst() { docker exec "$SCRATCH" bash -c "SQLCMDPASSWORD=\"\$MSSQL_SA_PASSWORD\" $SQLCMD -S 127.0.0.1 -U sa -l 15 -C -b $1"; }
now() { date +%s; }
declare -A ELAPSED
# Devolve o status do comando: chamado à esquerda de || o set -e não vale dentro dele, e a falha não pode sumir.
timed() { local name="$1"; shift; local start status=0; start=$(now); "$@" || status=$?; ELAPSED[$name]=$(( $(now) - start )); return "$status"; }

COUNTS_SQL="SET NOCOUNT ON; SELECT s.name + '.' + t.name + '=' + CAST(SUM(p.rows) AS varchar(20)) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1) WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name ORDER BY 1"
LAST_MIGRATION_SQL="SET NOCOUNT ON; SELECT TOP 1 MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId DESC"

TOTAL_START=$(now)
step "Origem: $SOURCE / $DATABASE (imagem $IMAGE)"
src "-d $DATABASE -h -1 -W -Q \"$LAST_MIGRATION_SQL\"" | tr -d '\r' > "$TMP/source-migration.txt"
src "-d $DATABASE -h -1 -W -Q \"$COUNTS_SQL\"" | tr -d '\r' > "$TMP/source-counts.txt"

step "Backup COPY_ONLY com CHECKSUM"
docker exec "$SOURCE" mkdir -p /var/opt/mssql/backup
timed backup src "-Q \"BACKUP DATABASE [$DATABASE] TO DISK = N'$BAK' WITH COPY_ONLY, CHECKSUM, INIT, STATS = 25\""

step "SQL Server descartável sem rede ($SCRATCH)"
docker run -d --name "$SCRATCH" --network none -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD "$IMAGE" >/dev/null
for _ in $(seq 1 60); do
  dst "-Q \"SELECT 1\"" >/dev/null 2>&1 && break
  sleep 2
done
dst "-Q \"SELECT 1\"" >/dev/null || fail "SQL descartável não respondeu."

step "Transferência do backup"
transfer() {
  docker cp "$SOURCE:$BAK" "$HOST_TMP/ensaio.bak"
  docker exec -u 0 "$SCRATCH" mkdir -p /var/opt/mssql/backup
  docker cp "$HOST_TMP/ensaio.bak" "$SCRATCH:$BAK"
  docker exec -u 0 "$SCRATCH" chown -R mssql /var/opt/mssql/backup
}
timed transfer transfer
BAK_BYTES=$(stat -c %s "$TMP/ensaio.bak" 2>/dev/null || wc -c < "$TMP/ensaio.bak")

step "RESTORE VERIFYONLY"
timed verify dst "-Q \"RESTORE VERIFYONLY FROM DISK = N'$BAK' WITH CHECKSUM\""

step "RESTORE como [$TARGET]"
MOVES="$(dst "-h -1 -W -s '|' -Q \"SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'$BAK'\"" | tr -d '\r' \
  | awk -F'|' -v db="$TARGET" 'NF > 2 { ext = ($3 == "L") ? "ldf" : ($3 == "F") ? "ft" : "mdf"; dir = ($3 == "F") ? "/var/opt/mssql/data/" db "-" $1 : "/var/opt/mssql/data/" db "-" $1 "." ext; printf "MOVE N'"'"'%s'"'"' TO N'"'"'%s'"'"', ", $1, dir }')"
[ -n "$MOVES" ] || fail "não foi possível ler os arquivos do backup."
timed restore dst "-Q \"RESTORE DATABASE [$TARGET] FROM DISK = N'$BAK' WITH $MOVES CHECKSUM, RECOVERY, STATS = 25\""

step "DBCC CHECKDB"
timed checkdb dst "-Q \"DBCC CHECKDB ([$TARGET]) WITH NO_INFOMSGS, ALL_ERRORMSGS\""

step "ValidateRestoredDatabase.sql (#184)"
docker cp "$(cygpath -m "$ROOT" 2>/dev/null || echo "$ROOT")/scripts/ValidateRestoredDatabase.sql" "$SCRATCH:/tmp/ValidateRestoredDatabase.sql"
printf "EXEC sys.sp_set_session_context @key = N'Restore184ExpectedDatabase', @value = N'%s';\n:r /tmp/ValidateRestoredDatabase.sql\n" "$TARGET" > "$TMP/validate.sql"
docker cp "$HOST_TMP/validate.sql" "$SCRATCH:/tmp/validate.sql"
validate() { dst "-d \"$TARGET\" -W -i /tmp/validate.sql" > "$TMP/validate.raw" || return 1; tr -d '\r' < "$TMP/validate.raw" > "$TMP/validate.txt"; }
timed validate validate || { cat "$TMP/validate.raw" 2>/dev/null; fail "verificação da #184 reprovou."; }
VIOLATIONS=$(awk 'NF == 2 && $2 ~ /^[0-9]+$/ { sum += $2; n++ } END { printf "%d %d", sum, n }' "$TMP/validate.txt")

step "Comparação com a origem"
dst "-d \"$TARGET\" -h -1 -W -Q \"$LAST_MIGRATION_SQL\"" | tr -d '\r' > "$TMP/target-migration.txt"
dst "-d \"$TARGET\" -h -1 -W -Q \"$COUNTS_SQL\"" | tr -d '\r' > "$TMP/target-counts.txt"
MIGRATION_OK=no; cmp -s "$TMP/source-migration.txt" "$TMP/target-migration.txt" && MIGRATION_OK=yes
DIFF_TABLES=$(diff "$TMP/source-counts.txt" "$TMP/target-counts.txt" | grep -c '^[<>]' || true)
TOTAL=$(( $(now) - TOTAL_START ))

echo
echo "================ Resultado do ensaio ================"
echo "Origem:            $SOURCE / $DATABASE"
echo "Cópia isolada:     $TARGET (container sem rede)"
echo "Backup:            $(( BAK_BYTES / 1024 / 1024 )) MB"
echo "Última migration:  $(head -1 "$TMP/target-migration.txt") (igual à origem: $MIGRATION_OK)"
echo "Tabelas:           $(wc -l < "$TMP/target-counts.txt"); contagens diferentes da origem: $(( DIFF_TABLES / 2 ))"
read -r SUM CHECKS <<< "$VIOLATIONS"
[ "$CHECKS" -gt 0 ] || fail "verificação da #184 não devolveu checagens."
echo "Verificação #184:  $CHECKS checagens, $SUM violações"
printf 'Tempos (s):        backup %s · transferência %s · verify %s · restore %s · checkdb %s · validação %s\n' \
  "${ELAPSED[backup]}" "${ELAPSED[transfer]}" "${ELAPSED[verify]}" "${ELAPSED[restore]}" "${ELAPSED[checkdb]}" "${ELAPSED[validate]}"
echo "RTO local total:   ${TOTAL}s (inclui subir o SQL descartável)"
echo "====================================================="
[ "$MIGRATION_OK" = yes ] && [ "$SUM" = 0 ] || fail "ensaio reprovado (migration divergente ou violações)."
[ "$DIFF_TABLES" = 0 ] || echo "Aviso: contagens mudaram entre a leitura e o backup (a origem recebeu escrita?)."
echo "Ensaio aprovado."
