# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

@AGENTS.md

## Claude Code

- Para revisar diff que toca autenticação, sessão, `ClinicaId` ou autorização, use o subagente `security-reviewer`.
- Mudança que cruza API e front: adicione o outro repositório com `/add-dir` em vez de abrir outra sessão.

## Imagens Docker locais

Ao gerar a imagem local do HemoDinks, use sempre as mesmas tags (`hemodinks-api:local`, `hemodinks-workers:local` e
`hemodinks-front:local`), sem criar tags novas. Recrie os containers da aplicação com os mesmos nomes, removendo os
antigos, e mantenha as mesmas configurações, redes e volumes. Não recrie nem remova `hemodinks-sqlserver-dev` e
`hemodinks-azurite`. Depois de confirmar que os containers subiram, rode `docker image prune -f`. Nunca use
`docker system prune`, `docker volume prune` nem `docker compose down -v`.

Rotina semanal de limpeza: toda segunda-feira às 9h, a tarefa "HemoDinks - Limpeza Docker" do Agendador de Tarefas do
Windows roda `C:\Users\George Marcone\scripts\hemodinks-limpeza-docker.ps1`, que executa
`docker builder prune -a -f --filter "until=168h"` (cache de build com mais de 7 dias) e
remove as imagens sem container com mais de 5 dias, exceto as imagens base dos Dockerfiles do HemoDinks
(`mcr.microsoft.com/dotnet/sdk`, `dotnet/aspnet`, `azure-functions/dotnet-isolated`, `mssql/server`, `node` e `nginx`),
com `docker rmi` sem `-f`, e no fim `docker image prune -f`. `-WhatIf` só lista. Se o Docker estiver parado, pula a semana. Log em `C:\Users\George Marcone\scripts\hemodinks-limpeza-docker.log`. Ao mudar a rotina, atualize o
script, a tarefa e este texto juntos.

## Triagem antes de começar

Baseada em `.codex/ORCHESTRATION.md`. Antes de agir, localize os arquivos e testes pertinentes,
classifique a tarefa e diga a classificação em uma linha:

- **Baixo** (texto/doc ou ajuste localizado, 1–2 arquivos, nada de "Alto risco") → delegue ao subagente `executor-simples` (Haiku).
  Diferente do Codex, que faz baixo no agente principal. Se a tarefa for tão pequena que explicá-la custa mais que fazê-la, faça direto.
- **Moderado** (fluxo único) → sessão principal.
- **Alto** (vários componentes, contratos ou banco) → `architect` investiga antes; a sessão principal implementa; `security-reviewer` no diff.
- **Crítico** (autenticação, autorização, JWT, sessão, `ClinicaId`) → `security` analisa antes; a sessão principal implementa com testes negativos entre clínicas; `security-reviewer` no diff.

Esta seção é pedido explícito para usar esses subagentes. No máximo dois ativos, nunca editando os mesmos arquivos.
O relatório final diz a classificação e os subagentes realmente acionados.
