# Banco de dados

PostgreSQL 17 em produção (SQLite aceito em desenvolvimento/testes). Esquema gerado por migrações EF Core em `backend/src/Ashkarrow.Api/Data/Migrations`, aplicadas automaticamente na inicialização. Datas em UTC. Enums gravados como texto.

Todas as tabelas com coluna `Version` usam **concorrência otimista**: uma atualização baseada em dados desatualizados falha em vez de sobrescrever.

## Contas e administração

| Tabela | Chave | Colunas principais |
|---|---|---|
| `Accounts` | `Id` (GUID) | `Username`, `NormalizedUsername` (único), `PasswordHash` (PBKDF2), `Role`, `CreatedAt`, `LastLoginAt`, `LastSeenAt`, `IsOnline`, `Wallet`, `Bank`, `Version` |
| `Roles` | `Name` | `Rank` (Owner 100, Admin 80, Moderador 60, Suporte 40, Jogador 0), `PermissionsCsv` |
| `Bans` | `Id` | `AccountId`, `Reason`, `IssuedById`, `IssuedAt`, `ExpiresAt` (nulo = permanente), `RevokedAt`, `RevokedById` |
| `Kicks` | `Id` | `AccountId`, `Reason`, `IssuedById`, `IssuedAt` |
| `AuditLogs` | `Id` | `At`, `ActorAccountId` (nulo = sistema/servidor), `ActorName`, `Action`, `TargetAccountId`, `TargetType`, `TargetId`, `Details` (JSON com antes/depois) |
| `AdminCommands` | `Id` | `TargetAccountId`, `Type` (teleport, revive, heal, spectate, kick, invisible, invincible), `PayloadJson`, `IssuedById`, `IssuedAt`, `AckedAt`, `Result` |
| `AntiCheatEvents` | `Id` | `At`, `AccountId`, `CharacterId`, `Kind`, `Details` |
| `Settings` | `Id` (=1) | todas as regras do servidor (ver CONFIGURACAO_SERVIDOR.md); `RaidWindows` em JSON |

## Personagens, itens e loot

| Tabela | Chave | Colunas principais |
|---|---|---|
| `Characters` | `Id` | `AccountId` (único), `Name`, `AppearanceJson`, `Alive`, `Health`, `Hunger`, `Thirst`, `Energy`, `Stamina`, `BodyTemperature`, `BleedingRate`, `Infection`, `Fractures` (flags), `PosX/Y/Z`, `Yaw`, `LastStateAt`, `TeleportAllowedUntil`, `InventoryContainerId`, `Kills`, `Deaths`, `Version` |
| `ItemDefinitions` | `Id` (texto) | `Name`, `Category`, `Rarity`, `Weight`, `MaxStack`, `HasDurability` |
| `Containers` | `Id` | `Kind` (CharacterInventory, Corpse, WorldLoot, Storage, Safe, VehicleTrunk, Trader), `OwnerRefId`, `MaxWeight`, `MaxSlots`, `PosX/Y/Z`, `ExpiresAt` |
| `Items` | `Id` | `DefinitionId`, `Quantity`, `Durability`, `ContainerId`, `Slot`, `Metadata`, `Origin`, `CreatedAt`, `Version` |
| `LootSpawnPoints` | `Id` | `Region`, `DangerTier` (1–5), `Categories`, `PosX/Y/Z`, `ContainerId`, `NextSpawnAt` (nulo enquanto há loot no ponto) |
| `ProcessedOperations` | `OperationId` | `Kind`, `ResultJson`, `At` — registro de idempotência |

Cada item existe em exatamente um contêiner. Mover um item muda `ContainerId`; dividir uma pilha cria um item novo e reduz o original na mesma transação.

## Bases e raids

| Tabela | Chave | Colunas principais |
|---|---|---|
| `BaseTiers` | `Level` | `Name`, `Material`, `StructureHp`, `C4Required`, `MaxMembers`, `UpgradeCost`, `UpkeepCostPerDay` |
| `Bases` | `Id` | `Name`, `OwnerAccountId`, `ClanId` (reservado para clãs), `Tier`, `PosX/Y/Z`, `Radius`, `CreatedAt`, `UpkeepPaidUntil`, `LastDecayAt`, `ProtectedUntil`, `Version` |
| `BaseMembers` | (`BaseId`, `AccountId`) | `Permission` (Access, Build, Admin), `AddedAt` |
| `Structures` | `Id` | `BaseId`, `Kind`, `MaxHp`, `Hp`, `Destroyed`, `PosX/Y/Z`, `Yaw`, `CodeHash`, `FailedCodeAttempts`, `CodeLockedUntil`, `ContainerId`, `LastDamagedAt`, `Version` |
| `DamageEvents` | `Id` | `At`, `BaseId`, `StructureId`, `AttackerAccountId`, `AttackerCharacterId`, `Source`, `Amount`, `HpAfter`, `Destroyed` |
| `RaidAlerts` | `Id` | `At`, `BaseId`, `StructureId`, `AlarmTriggered`, `Message` |

## Veículos

| Tabela | Chave | Colunas principais |
|---|---|---|
| `VehicleTypes` | `Type` | `Name`, `MaxSpeedKmh`, `Seats`, `TrunkCapacityKg`, `FuelCapacityL`, `ConsumptionLPer100Km`, `BodyHp`, `Price` |
| `Vehicles` | `Id` | `Type`, `OwnerAccountId`, `KeyId`, `Locked`, `Fuel`, `BodyHp`, `EngineHp`, `BatteryCharge`, `TireFL/FR/RL/RR`, `HeadlightsOk`, `PosX/Y/Z`, `Yaw`, `TrunkContainerId`, `Destroyed`, `Version` |

A chave do veículo é um item `key_vehicle` cujo `Metadata` é o `KeyId`. Trocar o dono gera um `KeyId` novo (chaves antigas deixam de funcionar).

## Economia

| Tabela | Chave | Colunas principais |
|---|---|---|
| `WalletTransactions` | `Id` | `At`, `AccountId`, `Account` (wallet/bank), `Amount`, `BalanceAfter`, `Kind`, `Reference` |
| `TraderPrices` | `ItemDefinitionId` | `BuyPrice`, `SellPrice`, `Enabled` |

Todo movimento de saldo grava uma linha em `WalletTransactions` na mesma transação.

## Planejado (ainda não existe)

Clãs (`Clans`, `ClanMembers`, `ClanAlliances`, `ClanWars`, `ClanActivity`), contratos/missões e eventos dinâmicos — Etapa 6.
