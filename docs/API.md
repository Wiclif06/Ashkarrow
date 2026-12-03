# API

JSON em camelCase; enums como texto. Erros sempre no formato `{"error": "codigo", "message": "texto"}` com o status HTTP adequado (400 inválido, 401 sem autenticação, 403 sem permissão/regra, 404 não encontrado, 409 conflito, 429 excesso de tentativas).

## Autenticação

| Quem | Como |
|---|---|
| Jogador / equipe | `Authorization: Bearer <token>` obtido em `/auth/login` |
| Servidor dedicado UE5 | `X-Server-Key: <chave>` configurada em `GameServer__ApiKeys` |

## `operationId` (obrigatório em mutações do servidor)

Gere um ID único (8–80 caracteres, ex.: GUID) **por ação do jogador**, guarde-o e reenvie o **mesmo** ID se a chamada falhar por rede. O backend devolve o mesmo resultado sem aplicar de novo. Nunca reutilize um ID para outra ação (resulta em `409 operation_id_reused`).

## Público

| Método | Rota | Descrição |
|---|---|---|
| GET | `/health` | Estado da API e do banco. |
| POST | `/auth/register` | `{username, password}` → `{token, accountId, username, role}` |
| POST | `/auth/login` | idem |
| GET | `/me` | Conta, cargo, permissões, saldo. |
| GET | `/me/character`, `/me/inventory`, `/me/transactions`, `/me/bases`, `/me/vehicles`, `/me/alerts` | Dados do próprio jogador (somente leitura). |
| GET | `/me/appearance/models` | Ids dos 8 sobreviventes jogáveis (5 homens, 3 mulheres). |
| PUT | `/me/appearance` | `{ "model": "f_kate" }` — troca o sobrevivente do próprio personagem (só ids da lista; 400 para outros). O jogo também envia a escolha ao entrar na partida (`model` em `POST /server/players/{id}/join`). |

## Servidor dedicado (`/server`, chave de servidor)

### Sessão
| Método | Rota | Corpo / descrição |
|---|---|---|
| POST | `/server/auth/validate` | `{token}` → conta, cargo, banido. Chamar quando o cliente conecta. |
| POST | `/server/players/{accountId}/join` | `{spawn?}` → personagem (cria na 1ª vez com kit inicial), proteção de novato, comandos pendentes. Recusa banidos e servidor cheio. |
| POST | `/server/players/{accountId}/leave` | Marca offline (usado na proteção offline). |
| PUT | `/server/characters/{id}/state` | Salvamento periódico: posição e atributos. Resposta indica `positionRejected` se o movimento for impossível — o servidor deve devolver o jogador para `position`. |
| POST | `/server/characters/{id}/death` | `{operationId, killerCharacterId?, cause}` → contêiner do corpo com todos os itens. |
| POST | `/server/characters/{id}/respawn` | `{position}` |
| GET | `/server/commands/pending` | Comandos de admin a executar (teleporte, reviver, curar, espectar, expulsar, invisível, invencível). |
| POST | `/server/commands/{id}/ack` | `{result}` após executar. |

### Dados e configuração
`GET /server/settings`, `/server/items/definitions`, `/server/base-tiers`, `/server/vehicle-types`, `/server/trader-prices`

### Inventário e loot
| Método | Rota | Corpo |
|---|---|---|
| GET | `/server/containers/{id}` | Itens, peso atual, posição. |
| POST | `/server/items/move` | `{operationId, itemId, toContainerId, quantity?, slot?, mergeIntoItemId?, actorCharacterId?, expectedVersion?}` — mover, dividir (quantity parcial) ou empilhar. |
| POST | `/server/items/consume` | `{operationId, itemId, quantity, actorCharacterId?}` — comer, beber, usar curativo, gastar munição/C4. |
| PUT | `/server/items/{id}/durability` | `{durability}` — desgaste de armas/roupas. |
| POST | `/server/items/{id}/drop` | `{operationId, position, actorCharacterId?}` — larga o item no chão: cria um contêiner `GroundPile` na posição, que expira junto com os corpos e some quando fica vazio. Responde `{containerId, itemId, position, expiresAt}`. |
| POST | `/server/loot/spawn-points` | Lista `{id?, region, dangerTier, categories, position}` exportada do mapa. |
| POST | `/server/loot/tick` | `{maxPoints}` — o backend também roda isso sozinho a cada minuto. Ponto vazio reabastece após `LootRespawnMinutes` (padrão 360 = 6 h) com um item diferente do último (`LastDefinitionId`). |

### Bases e raid
| Método | Rota | Corpo |
|---|---|---|
| POST | `/server/bases` | `{ownerAccountId, name, position}` — cria base nível 1 com terminal de propriedade. |
| GET | `/server/bases/{id}` | Base, membros e estruturas. |
| POST | `/server/bases/{id}/structures` | `{actorAccountId, kind, position, yaw}` |
| PUT | `/server/bases/{id}/members` | `{actorAccountId, memberAccountId, permission}` (`permission: null` remove) |
| POST | `/server/bases/{id}/upgrade` | `{actorAccountId}` |
| POST | `/server/bases/{id}/upkeep` | `{hours}` — após o servidor consumir os materiais. |
| GET | `/server/bases/{id}/damage` | Histórico de danos. |
| POST | `/server/structures/{id}/damage` | `{operationId, attackerCharacterId, source: c4\|grenade\|melee\|bullet\|vehicle, amount}` → `{damage, hpAfter, destroyed, alarmTriggered, blockedReason}` |
| POST | `/server/structures/{id}/repair` | `{actorAccountId, amount}` |
| PUT | `/server/structures/{id}/code` | `{actorAccountId, code}` (4–8 dígitos) |
| POST | `/server/structures/{id}/code/check` | `{accountId, code?}` → `{granted, attemptsLeft, lockedUntil}` |

`blockedReason` possíveis: `raiding_disabled`, `base_protected`, `outside_raid_window`, `new_player_protection`, `own_base`, `immune_to_source`, `offline_protection`, `already_destroyed`.

### Veículos
| Método | Rota | Corpo |
|---|---|---|
| GET | `/server/vehicles` | Todos (para recriar no mapa após reinício). |
| PUT | `/server/vehicles/{id}/state` | Posição, combustível, peças (só podem diminuir aqui). |
| POST | `/server/vehicles/{id}/lock` | `{characterId, locked}` — exige ser dono ou ter a chave. |
| POST | `/server/vehicles/{id}/refuel` | `{operationId, itemId, characterId}` — consome galão (+20 L). |
| POST | `/server/vehicles/{id}/repair` | `{operationId, itemId, characterId, part}` — consome a peça certa. |

### Economia
`POST /server/economy/buy | sell | transfer | bank | reward`, `GET /server/economy/balance/{accountId}` — todos com `operationId`.

## Painel administrativo (`/admin`, token + permissão)

| Área | Rotas |
|---|---|
| Jogadores | `GET /admin/players?online=&search=&skip=&take=`, `GET /admin/players/{id}`, `GET .../inventory`, `POST .../items`, `DELETE .../items/{itemId}`, `PUT .../money`, `POST .../kick`, `POST .../ban` (`hours` omitido = permanente), `POST .../unban`, `GET .../punishments`, `PUT .../role`, `POST .../commands` (`type`: teleport, revive, heal, spectate, invisible, invincible) |
| Veículos | `GET/POST /admin/vehicles`, `GET /admin/vehicles/{id}`, `PUT .../owner`, `POST .../repair`, `POST .../refuel`, `POST .../teleport`, `DELETE` |
| Bases | `GET/POST /admin/bases`, `GET/PATCH/DELETE /admin/bases/{id}`, `PUT .../members`, `POST .../repair`, `GET .../raids`, `PUT /admin/structures/{id}/code`, `POST /admin/structures/{id}/repair` |
| Configuração | `GET/PUT /admin/config/settings`, `/admin/config/base-tiers[/{nível}]`, `/admin/config/vehicle-types`, `/admin/config/trader-prices` |
| Cargos e logs | `GET /admin/roles`, `PUT /admin/roles/{cargo}`, `GET /admin/audit?target=&action=&take=`, `GET /admin/anticheat` |
