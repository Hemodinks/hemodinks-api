# Notificações push da agenda (#460)

Aviso Web Push **sem conteúdo** quando um evento da agenda gera aviso para alguém. O serviço de push do navegador recebe só
um sinal assinado (VAPID); nenhum título, mensagem, nome ou dado de paciente sai da API. O service worker do front mostra
texto genérico e abre `/agenda`. Custo zero: Web Push dos navegadores é gratuito.

## Configuração (secrets)

| Chave | Valor |
| --- | --- |
| `Push__VapidPublicKey` | Ponto P-256 não comprimido (65 bytes) em base64url |
| `Push__VapidPrivateKey` | Escalar P-256 (32 bytes) em base64url — **secret**, nunca em log ou repositório |
| `Push__Subject` | `mailto:<email de contato>` ou URL `https://` do sistema |

Sem as três chaves válidas o recurso fica **desligado**: `GET /api/push/chave-publica` responde `204` e o front não oferece a opção.

Onde ficam:

- Produção (Container Apps): secrets `push-vapid-public-key`, `push-vapid-private-key` e `push-vapid-subject`, gravados
  como `secretRef` em toda revisão candidata por `scripts/deploy/create-candidate-revision.sh`; sem eles o deploy falha
  com código 10, antes de qualquer mutação ([deployment.md](deployment.md)).
- Homologação (Render): as três variáveis de ambiente do serviço, com par de chaves próprio (nunca o de produção),
  gravadas pelo `publish-homologation` a cada publicação a partir dos secrets do ambiente `homologation`
  `HOMOLOGATION_PUSH_VAPID_PUBLIC_KEY`, `HOMOLOGATION_PUSH_VAPID_PRIVATE_KEY` e `HOMOLOGATION_PUSH_VAPID_SUBJECT` (#470).
  Sem nenhum dos três, o workflow só avisa e o Render mantém o que já tem; com só parte deles ou fora do formato, a
  publicação para antes de gravar qualquer variável.

Gerar o par (uma vez por ambiente; trocar o par invalida as inscrições existentes):

```bash
openssl ecparam -name prime256v1 -genkey -noout -out vapid.pem
openssl ec -in vapid.pem -outform DER 2>/dev/null | tail -c +8 | head -c 32 | base64 | tr '+/' '-_' | tr -d '='   # privada
openssl ec -in vapid.pem -pubout -outform DER 2>/dev/null | tail -c 65 | base64 | tr '+/' '-_' | tr -d '='       # pública
rm vapid.pem
```

## Troca do par VAPID

Procedimento, verificação, volta e limpeza em [rotacao-de-chaves.md](rotacao-de-chaves.md) (seção VAPID).
Resumo do ensaio de 08/12/2026: com o par novo, o serviço de push responde **403** às inscrições antigas (a API só
remove em 404/410); cada pessoa precisa ativar de novo em Configurações; voltar ao par anterior restaura as inscrições.

## Rede

Saída HTTPS (443) para os serviços de push aceitos pela API (`WebPushEndpointPolicy`): `fcm.googleapis.com`,
`updates.push.services.mozilla.com`, `*.notify.windows.com`, `web.push.apple.com` e `*.push.apple.com`. Qualquer outro
endereço é recusado no cadastro e no envio (proteção contra SSRF).

## Comportamento

- Rotas `/api/push/*` exigem login e o módulo Agenda do plano; inscrição é do próprio usuário na clínica ativa (até 10 dispositivos).
- Envio na criação do evento, depois de salvar, com limite de 4 s; falha de push nunca derruba a requisição.
- Inscrição recusada pelo serviço (404/410) é removida. Saiu do sistema → o front remove a inscrição do dispositivo.
- Migration: `20261207183638_AddInscricoesPush` (tabela nova `InscricoesPush`, não destrutiva).
- O mesmo dispositivo registrado por outro login da mesma clínica passa a ser desse usuário (o endereço só é conhecido
  pelo navegador; a URL não é registrada em log: `System.Net.Http.HttpClient.WebPush` em `Warning`).
- SuperAdministrador que troca de clínica mantém a inscrição por clínica; o aviso continua sem conteúdo.
- Cadastro/remoção limitados a 20 por minuto por usuário (`PushInscricoes`).
