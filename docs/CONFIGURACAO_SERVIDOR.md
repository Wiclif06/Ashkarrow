# Configuração do servidor

Tudo abaixo é alterado em tempo real pelo painel (permissão `config.edit`), sem reiniciar. Cada alteração entra no log de auditoria com os valores antes e depois. Valores fora dos limites são recusados com erro `400`.

## Configurações gerais — `GET/PUT /admin/config/settings`

O `PUT` recebe o objeto completo (faça `GET`, altere e envie de volta).

| Campo | Padrão | Limites | Efeito |
|---|---|---|---|
| `serverName` | Ashkarrow | — | Nome exibido. |
| `maxPlayers` | 100 | 1–1000 | Conexões acima disso recebem `server_full`. |
| `perspective` | `FirstAndThird` | `FirstPersonOnly`, `ThirdPersonOnly` | Câmera permitida (aplicada pelo servidor UE5). |
| `weather` | `Dynamic` | `Clear`, `Rain`, `Fog`, `Storm` | Clima forçado ou dinâmico. |
| `worldTimeScale` | 6 | 0–120 | Minutos de jogo por minuto real. |
| `fixedWorldHour` | null | 0–24 | Fixa o horário do mundo. |
| `timeZoneId` | UTC | fuso válido | Fuso usado nos horários de raid (ex.: `E. South America Standard Time` no Windows, `America/Sao_Paulo` no Linux). |
| `lootMultiplier` | 1 | 0–100 | Aumenta chance de raridades altas e quantidade. |
| `xpMultiplier` | 1 | 0–100 | Multiplicador de experiência. |
| `pvpDamageMultiplier` | 1 | 0–100 | Dano entre jogadores (e dano corpo a corpo em estruturas de madeira). |
| `pveDamageMultiplier` | 1 | 0–100 | Dano de/para infectados. |
| `c4DamageMultiplier` | 1 | 0–100 | Multiplica o dano de explosivos em bases. |
| `baseHpMultiplier` | 1 | 0.01–100 | Multiplica o HP de estruturas novas e de upgrades. |
| `infectedDensity` | 1 | 0–100 | Quantidade de infectados. |
| `eventFrequency` | 1 | 0–100 | Frequência de eventos dinâmicos. |
| `lootRespawnMinutes` | 30 | 1–10080 | Tempo para um ponto de loot reaparecer após ser esvaziado. |
| `corpseDespawnMinutes` | 60 | 1–10080 | Tempo que o corpo (com os itens) fica no mapa. |
| `raidingEnabled` | true | — | Desliga raids totalmente. |
| `raidWindows` | `[]` | ver abaixo | Vazio = raid a qualquer hora. |
| `newPlayerProtectionHours` | 24 | 0–720 | Bases de contas mais novas que isso não podem ser invadidas. |
| `offlineProtectionEnabled` | false | — | Reduz dano quando nenhum membro da base está online. |
| `offlineDamageMultiplier` | 0.5 | 0–1 | 0 = base imune com todos offline. |
| `repairBlockedAfterDamageSeconds` | 30 | 0–3600 | Impede reparo no meio de um raid. |
| `maxBasesPerPlayer` | 2 | 0–100 | Limite de bases por jogador. |
| `initialUpkeepHours` | 72 | 1–720 | Manutenção já paga ao criar a base. |
| `decayPercentPerHour` | 2 | 0–100 | Perda de HP por hora com manutenção vencida. |
| `abandonedDeleteHours` | 168 | 1–8760 | Base sem manutenção por esse tempo é removida (com o conteúdo). |
| `maxPlausibleSpeed` | 60 | 5–1000 | m/s; acima disso o movimento é rejeitado e registrado como suspeito. |
| `startingWallet` | 250 | 0–1.000.000 | Dinheiro virtual de contas novas. |

### Horários de raid

```json
"raidWindows": [
  { "day": "Saturday", "startHour": 18, "endHour": 23 },
  { "day": "Sunday",   "startHour": 14, "endHour": 22 },
  { "day": null,       "startHour": 20, "endHour": 2 }
]
```

- `day: null` = todos os dias. Janelas podem cruzar a meia-noite (`20 → 2`); nesse caso `day` é o dia em que a janela começa.
- Fora das janelas, explosões retornam `blockedReason: "outside_raid_window"` e não causam dano.

## Níveis de base — `GET /admin/config/base-tiers`, `PUT /admin/config/base-tiers/{nível}`

| Nível | Material | HP da estrutura padrão | C4 para destruir | Membros |
|---|---|---:|---:|---:|
| 1 | Madeira | 1.000 | 1 | 2 |
| 2 | Metal | 2.500 | 2 | 4 |
| 3 | Concreto | 5.000 | 4 | 6 |
| 4 | Aço reforçado | 10.000 | 8 | 10 |
| 5 | Bunker militar | 20.000 | 16 | 15 |

Também editáveis: `upgradeCost`, `upkeepCostPerDay`, `name`, `material`.

**Como o dano de C4 é calculado:** cada carga causa `HP padrão do nível ÷ C4 necessário × c4DamageMultiplier`. Assim, mudar o número de C4 de um nível muda automaticamente quantas cargas derrubam uma parede — testado para os 5 níveis.

Estruturas têm HP proporcional ao padrão do nível: fundação 150%, parede/porta/portão/garagem/torre/cofre 100%, janela 50%, terminal de propriedade 50%, gerador/bancada 30%, baú 25%, luz/câmera/alarme 10%. Granada vale 0,1 C4. Armas de fogo e corpo a corpo só danificam nível 1 (madeira).

Mudanças nos níveis valem para estruturas **criadas ou atualizadas** depois; para ajustar uma base existente use `PATCH /admin/bases/{id}` (`maxHpOverride` ou `tier`).

## Veículos — `GET /admin/config/vehicle-types`, `PUT /admin/config/vehicle-types`

Editáveis por tipo: velocidade máxima, lugares, capacidade do porta-malas (kg), tanque (L), consumo (L/100 km), HP da carroceria, preço.

| Tipo | Velocidade | Lugares | Porta-malas | Tanque | Consumo | HP |
|---|---:|---:|---:|---:|---:|---:|
| Hatchback | 145 | 4 | 60 | 40 | 7 | 800 |
| Sedan | 170 | 4 | 90 | 55 | 9 | 1.000 |
| Pickup4x4 | 150 | 2 | 250 | 80 | 13 | 1.500 |
| Suv | 160 | 5 | 140 | 70 | 12 | 1.400 |
| Motorcycle | 180 | 2 | 10 | 15 | 4 | 350 |
| CargoTruck | 100 | 3 | 1.200 | 200 | 28 | 3.000 |
| MilitaryJeep | 130 | 4 | 120 | 75 | 15 | 2.200 |
| ArmoredCarrier | 95 | 8 | 400 | 300 | 45 | 9.000 |

## Comerciantes — `GET/PUT /admin/config/trader-prices`

`{ "itemDefinitionId": "food_beans", "buyPrice": 15, "sellPrice": 5, "enabled": true }`. O preço de venda não pode ser maior que o de compra (impede dinheiro infinito). A venda é proporcional à durabilidade do item.

## Cargos e permissões — `GET /admin/roles`, `PUT /admin/roles/{cargo}`

| Permissão | Owner | Admin | Moderador | Suporte |
|---|:-:|:-:|:-:|:-:|
| `players.view` | ✔ | ✔ | ✔ | ✔ |
| `players.inventory.view` | ✔ | ✔ | ✔ | ✔ |
| `players.inventory.edit` | ✔ | ✔ | | |
| `players.money` | ✔ | ✔ | | |
| `players.kick` | ✔ | ✔ | ✔ | |
| `players.ban` | ✔ | ✔ | ✔ | |
| `players.commands` (teleporte, reviver, curar, espectar) | ✔ | ✔ | ✔ | ✔ |
| `players.admin_modes` (invisível, invencível) | ✔ | ✔ | | |
| `punishments.view` | ✔ | ✔ | ✔ | ✔ |
| `vehicles.manage` | ✔ | ✔ | | |
| `bases.manage` | ✔ | ✔ | | |
| `bases.password` | ✔ | ✔ | | |
| `config.edit` | ✔ | ✔ | | |
| `roles.manage` | ✔ | | | |
| `logs.view` | ✔ | ✔ | ✔ | |

Regras fixas: ninguém age sobre conta de cargo igual ou superior; só se atribui cargo abaixo do seu; não se concede permissão que não se possui; o cargo Owner não é editável; modos invisível/invencível só em si mesmo (exceto Owner).
