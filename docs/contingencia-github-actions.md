# Contingência: GitHub Actions fora do ar ou travado (#473)

Em 07/12/2026 o GitHub Actions ficou horas em "major outage": os PRs travaram, uma reexecução ficou presa na fila e o
push na `main` do #466 não disparou o **Publish Production**. Este runbook diz o que fazer nesses casos **sem pular
nenhuma proteção**.

Regras que não mudam durante a queda:

- Merge só com os checks obrigatórios verdes no GitHub. **Nunca** `gh pr merge --admin` e nunca desligar a proteção de branch.
- Deploy só pelos workflows (`Publish Production`, `publish-homologation`). Nada de `az containerapp update`, `docker push`
  manual ou migration aplicada à mão.
- Validação local (abaixo) é diagnóstico: mostra se o código está bom, mas não substitui o check do PR.

## 1. Conferir se o problema é do GitHub

- Página de status: <https://www.githubstatus.com>. Veja o componente **Actions** (e **Webhooks**: sem webhook, o push
  não dispara workflow).
- Pelo terminal (sem `jq`, funciona no Git Bash):
  `curl -s https://www.githubstatus.com/api/v2/components.json | grep -oE '"name":"(Actions|Webhooks)","status":"[a-z_]+"'`
  (`operational` é normal; `degraded_performance`, `partial_outage` e `major_outage` indicam problema).
- Sinais típicos: run em `queued` por muitos minutos sem runner, check que nunca aparece no PR, push sem run nenhum.

Se o status está normal e só um run travou, vá direto ao item 2.

## 2. Destravar execuções presas

Primeiro, veja o que existe para a branch:

```bash
gh run list --branch <branch> --limit 10 --json databaseId,name,status,conclusion,headSha,event
```

| Situação | O que fazer |
| --- | --- |
| Run em `queued`/`in_progress` há muito tempo | `gh run cancel <id>` e depois `gh run rerun <id>` (todos os jobs) |
| Run falhou por instabilidade (timeout de runner, download, rede) | `gh run rerun <id> --failed` (só os jobs com falha) |
| Check obrigatório nunca apareceu no PR (o evento se perdeu) | commit vazio na branch do PR: `git commit --allow-empty -m "ci: reexecutar checks" && git push`. Gera um evento novo sem mudar código |
| Run de outro PR segurando a fila do mesmo grupo de `concurrency` | cancele o run antigo; os workflows de produção usam `cancel-in-progress: false`, então um run preso bloqueia os seguintes |

Depois que o GitHub normalizar, confira que o run novo é do **último commit** do PR (`headSha` igual a
`git rev-parse HEAD`) antes de mergear. Um check verde de um commit anterior não vale.

## 3. O push na `main` gerou o Publish Production?

Depois de um merge na `main`:

```bash
git fetch origin
sha=$(git rev-parse origin/main)
gh run list --workflow "Publish Production" --branch main --event push --limit 5 --json databaseId,headSha,status,conclusion \
  --jq ".[] | select(.headSha==\"$sha\")"
```

- **Tem run e está verde**: segue o fluxo normal do `docs/deployment.md` (deploy manual com `deploy_to_azure=true`).
- **Tem run com falha**: `gh run rerun <id> --failed`. O deploy manual só aceita um run de **push** bem-sucedido do
  mesmo SHA (#278), então ele precisa terminar verde antes.
- **Não tem run** (o webhook do push se perdeu): o deploy manual vai falhar antes das aprovações, porque não acha o run
  de push. Não existe "rerun" de um run que não foi criado. O caminho é gerar um push novo na `main` pelo fluxo normal:
  1. esperar o Actions voltar (item 1);
  2. abrir um PR para a `main` com uma mudança mínima (por exemplo, uma linha neste runbook registrando o incidente),
     esperar o CI do PR ficar verde e mergear normalmente;
  3. o push desse merge dispara o Publish Production; seguir o item anterior.

  Não use `workflow_dispatch` sem deploy como substituto: ele roda build e testes, mas o deploy só reaproveita runs
  de push. Não faça push direto na `main`.

O mesmo vale para a homologação: o `publish-homologation` só roda pelo próprio workflow.

## 4. Validar localmente enquanto o Actions está fora

`scripts/local/validar-como-ci.sh` (Git Bash) roda os mesmos passos do job **Build and test** do `ci.yml`:

- os mesmos testes de `scripts/tests` que o `ci.yml` roda (a lista é lida do próprio workflow), o teste do bootstrap
  do proxy, a validação do New Relic e o `shellcheck`;
- `dotnet tool restore` e `restore --locked-mode`;
- auditoria NuGet;
- build Release;
- `Test-Migrations.ps1 -NoBuild`;
- testes em todas as partes de `scripts/ci_test_shards.py` (três desde 21/12/2026), com o mesmo filtro e o TRX;
- `check_coverage.py`;
- `check-test-results.py --suite api`.

```bash
export HEMODINKS_TEST_SQLSERVER_CONNECTION_STRING="Server=127.0.0.1,14330;User ID=sa;Password=<senha>;Encrypt=False;TrustServerCertificate=True;MultipleActiveResultSets=True"
scripts/local/validar-como-ci.sh                  # completo, cerca de 15 min
scripts/local/validar-como-ci.sh --sem-cobertura  # sem o coletor de cobertura
```

- Precisa de SQL Server **com Full-Text Search**: a imagem `hemodinks-sqlserver:2022-fts`, como em
  `PRIMEIRA_EXECUCAO.md`. Sem ele os testes SQL são ignorados e o portão reprova, igual ao CI.
- Resultados ficam em `TestResults/local-ci/`. O valor da connection string nunca é impresso.
- Sem `jq` ou `shellcheck` na máquina, o teste dos scripts de deploy e o lint deles são pulados e listados no aviso
  final ("não reproduzido localmente"): esses ficam só no CI. Não instale ferramenta nova só para isso.
  O `jq` do Windows grava CRLF e faria esses testes falharem sem defeito real: o script também os pula nesse caso.
  Quem já tem o `jq` pode chamá-lo por um atalho com `-b` (saída com LF); assim os 50 testes passam no Windows.
- Ficam de fora os jobs que dependem do GitHub ou do navegador: o E2E de login (`login-e2e.yml`, gate próprio), o
  `Decide test scope`, o CodeQL e o GitGuardian.

Se a validação local passar, deixe o PR pronto e espere o CI. Se falhar, corrija antes: o CI vai falhar do mesmo jeito.
