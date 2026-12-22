# Primeira execucao - Hemodinks API

## Pre-requisitos

Opcao Docker:

- Docker Desktop
- PowerShell

Opcao local:

- .NET 10 SDK
- SQL Server local/Express com Full-Text Search instalado, ou Azure SQL
- SQL Server LocalDB nao e suportado porque as migrations criam indices Full-Text
- EF Core CLI, se for usar comandos `dotnet ef`

## Subir com Docker

```powershell
cd "c:\George Marcone\GitHub\personal\HEMODINKS\hemodinks-api"
Copy-Item .env.example .env
```

Edite `.env`:

```text
MSSQL_SA_PASSWORD=uma_senha_forte
JWT_SECRET_KEY=uma_chave_com_32_caracteres_ou_mais
```

Suba os containers:

```powershell
docker compose up -d --build api workers
docker compose ps
```

A API ficara em:

- `http://localhost:5000`
- Swagger: `http://localhost:5000/swagger`
- Scalar: `http://localhost:5000/scalar`
- OpenAPI: `http://localhost:5000/openapi/v1.json`

Esse compose deixa `api`, `workers`, `sqlserver` e `azurite` com `restart: unless-stopped`. Assim, apos a primeira subida, o Docker Desktop inicia o stack inteiro quando o engine voltar. Se voce ja usava o compose avulso de `sqlserver/`, pare esse container antigo uma vez:

```powershell
docker compose -f sqlserver/docker-compose.yml stop
docker update --restart=no hemodinks-sqlserver-dev
```

Em ambiente publicado, Swagger/Scalar/OpenAPI exigem `ApiDocumentation__Enabled=true`.

## Rodar localmente

```powershell
dotnet restore
dotnet user-secrets set --project HemodinksAPI.Api "ConnectionStrings:DefaultConnection" "Server=.;Database=HemodinksDB;Integrated Security=true;TrustServerCertificate=true;Encrypt=false"
dotnet user-secrets set --project HemodinksAPI.Api "JwtSettings:SecretKey" "troque_por_uma_chave_com_32_caracteres_ou_mais"
dotnet user-secrets set --project HemodinksAPI.Api "JwtSettings:Issuer" "HemodinksAPI"
dotnet user-secrets set --project HemodinksAPI.Api "JwtSettings:Audience" "HemodinksAPI"
dotnet user-secrets set --project HemodinksAPI.Api "JwtSettings:ExpirationMinutes" "30"
dotnet run --project HemodinksAPI.Api
```

Em `Development` (padrao do `dotnet run`), `appsettings.Development.json` liga migrations, manutencao e seeds no startup: sao criados perfis, usuarios iniciais, licencas quando necessario e a tabela CBHPM quando estiver vazia. Ambientes publicados mantem tudo isso desligado.

## Testes com SQL Server (Full-Text Search)

Os testes `*SqlServerTests` e os de concorrencia rodam as migrations, que criam indices Full-Text. Eles precisam de um
SQL Server **com Full-Text Search**; o LocalDB e a imagem oficial `mcr.microsoft.com/mssql/server` nao tem.

Suba o SQL local com FTS (imagem `hemodinks-sqlserver:2022-fts`, de `sqlserver/Dockerfile.fts`):

```powershell
docker compose up -d sqlserver                          # compose principal: porta 1433, senha MSSQL_SA_PASSWORD do .env
# ou: docker compose -f sqlserver/docker-compose.yml up -d   # container hemodinks-sqlserver-dev, porta 14330
```

Aponte os testes para ele (cada teste cria e apaga o proprio banco):

```powershell
$env:HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING = "Server=127.0.0.1,1433;User ID=sa;Password=<senha>;Encrypt=False;TrustServerCertificate=True;MultipleActiveResultSets=True"
dotnet test HemodinksAPI.slnx --filter "FullyQualifiedName!~LoginBrowserTests"
```

Use `127.0.0.1`, nao `localhost`: no Windows, `localhost` pode resolver para IPv6 e a conexao expira.

Sem essa variavel, a maioria desses testes aparece como ignorada com o motivo. Se o SQL configurado (ou o LocalDB, usado por
`EventReminderProcessorConcurrencyTests` quando nada esta configurado) nao tiver Full-Text Search, o teste e ignorado com a
mensagem "SQL Server de teste sem Full-Text Search" em vez de falhar (#471). No CI a imagem tem FTS e
`scripts/check-test-results.py` reprova qualquer teste ignorado.

## Atualizar a API local

Com a API rodando no container `hemodinks-api-local` (SQL no `hemodinks-sqlserver-dev`, base `HemodinksDBDev`), um comando
no Git Bash atualiza para o codigo atual sem perder a configuracao (login, 2FA, e-mail, CPF, push):

```bash
scripts/local/recriar-api-local.sh                 # sobe o SQL se preciso, reconstroi a imagem e recria o container
scripts/local/recriar-api-local.sh --gerar-vapid   # idem; se o container nao tiver Push__*, gera um par VAPID local
scripts/local/recriar-api-local.sh --email-mailhog # idem; e-mails vao para o MailHog local, nada sai da maquina
scripts/local/recriar-api-local.sh --email-gmail   # idem; volta ao SMTP real (le do .env so as Email__*)
```

O script copia as variaveis do container atual (menos as que ja vem da imagem), a rede e a porta, por um env-file temporario
apagado ao final; nao le o `.env` e so imprime nomes de variaveis, nunca valores. As migrations pendentes sao aplicadas no
startup (Development). Se a API nova nao responder `/healthz` 200 (padrao 180 s, `HEALTH_TIMEOUT`), o container anterior
volta e o novo fica parado como `hemodinks-api-local-falhou` para `docker logs`. O container precisa existir antes: o script
recria, nao cria do zero.

**E-mail local com MailHog.** Instale a extensao MailHog no Docker Desktop, clique em Start com as portas publicadas
(SMTP 1025 e Web UI 8025) e desligue o "Jim" (chaos monkey, que rejeita ~5% dos envios de proposito). Depois rode
`--email-mailhog` uma vez: a escolha fica no container e as proximas recriacoes a mantem. Os e-mails (reset de senha,
convites, avisos) aparecem em http://localhost:8025.

## Ensaiar restauracao de backup

```bash
scripts/local/ensaiar-restauracao.sh            # HemodinksDBDev do hemodinks-sqlserver-dev
scripts/local/ensaiar-restauracao.sh --manter   # deixa a copia e o .bak para inspecao
```

Faz `BACKUP ... COPY_ONLY WITH CHECKSUM` do banco local, restaura num SQL Server descartavel sem rede como
`restore184-ensaio-<data>`, roda `RESTORE VERIFYONLY`, `DBCC CHECKDB` e `scripts/ValidateRestoredDatabase.sql`
(contrato da #184), compara a ultima migration e as contagens por tabela com a origem e mostra o tempo de cada etapa.
Apaga o container e o backup no final. Custo zero; nao substitui o ensaio PITR real (#206). So banco local: nunca
aponte para producao.

## Testar login

```powershell
curl -X POST http://localhost:5000/api/users/authenticate `
  -H "Content-Type: application/json" `
  -d '{"email":"gmarcone@gmail.com","senha":"SUA_SENHA"}'
```

Copie o token retornado e use:

```text
Authorization: Bearer <token>
```

## Testar CBHPM

```powershell
curl "http://localhost:5000/api/cbhpm?page=1&pageSize=10&procedimento=consulta" `
  -H "Authorization: Bearer <token>"
```

Se a tabela estiver populada, a resposta deve retornar itens e total proximo de `1677`.

## Testar Agenda

```powershell
$start = (Get-Date).ToUniversalTime().AddDays(1).ToString("o")
$end = (Get-Date).ToUniversalTime().AddDays(1).AddHours(1).ToString("o")

curl -X POST http://localhost:5000/api/events `
  -H "Authorization: Bearer <token>" `
  -H "Content-Type: application/json" `
  -d "{`"title`":`"Consulta teste`",`"start`":`"$start`",`"end`":`"$end`",`"notifyUser`":true,`"notifyMedicalProfile`":false,`"reminderPeriodMinutes`":60}"
```

Depois liste:

```powershell
curl "http://localhost:5000/api/events" `
  -H "Authorization: Bearer <token>"
```

## Testar frontend local

No repositorio do frontend:

```powershell
cd "c:\George Marcone\GitHub\personal\HEMODINKS\hemodinks-front"
Copy-Item .env.example .env.local
npm ci
npm run dev
```

URL padrao:

```text
http://localhost:5173
```

## Checklist

- [ ] API respondeu em `/healthz`
- [ ] Swagger abriu em `/swagger`
- [ ] Scalar abriu em `/scalar`
- [ ] Login retornou JWT
- [ ] `GET /api/cbhpm` retornou procedimentos
- [ ] `GET /api/licencas/current` retornou a licenca do usuario
- [ ] `GET /api/events` retornou a agenda
- [ ] Frontend aponta para `VITE_API_URL=http://localhost:5000`

## Documentos

- [README](./README.md)
- [Implementacao](./IMPLEMENTACAO.md)
- [Troubleshooting](./TROUBLESHOOTING.md)
- [Deploy](./docs/deployment.md)
- [Exemplos HTTP](./HemodinksAPI.Api/HemodinksAPI.Api.http)
