# ASHKARROW

Jogo multiplayer de sobrevivÃªncia em mundo aberto (PvP/PvE, construÃ§Ã£o e invasÃ£o de bases), com servidores dedicados autoritativos e totalmente configurÃ¡veis.

## Estado atual (honesto)

| Parte | Estado |
|---|---|
| **Backend autoritativo** (`backend/`) | **Funcional e testado.** 47 testes de integraÃ§Ã£o passando em SQLite e em PostgreSQL 17 real. Imagem Docker de produÃ§Ã£o validada. |
| **Jogo â€” cliente e servidor** (`game/`, Godot 4 .NET) | **ProtÃ³tipo jogÃ¡vel.** Login, partida local/multiplayer, mapa com regiÃµes, dia/noite e chuva, loot, inventÃ¡rio, sobrevivÃªncia, combate, infectados, morte e renascimento â€” tudo ligado ao backend. Visual ainda provisÃ³rio (formas geomÃ©tricas). Ver [game/README.md](game/README.md). |

**Para jogar:** `powershell -ExecutionPolicy Bypass -File run-local.ps1` na raiz do repositÃ³rio.

### O que o backend jÃ¡ faz (validado por testes)

- **Contas e autenticaÃ§Ã£o**: cadastro/login com senha em hash (PBKDF2), tokens JWT com expiraÃ§Ã£o, limite de tentativas por IP.
- **Primeiro administrador** definido por configuraÃ§Ã£o segura (ID da conta em variÃ¡vel de ambiente), sem credenciais no cÃ³digo. Ver [docs/PRIMEIRO_ADMIN.md](docs/PRIMEIRO_ADMIN.md).
- **Hierarquia Owner > Administrador > Moderador > Suporte > Jogador**, com permissÃµes configurÃ¡veis por cargo e regra de patente (ninguÃ©m age sobre cargo igual ou superior). Rebaixamentos e banimentos valem na hora, mesmo com token antigo.
- **Painel administrativo (API)**: jogadores online/offline, teleporte, reviver, curar, espectar, invisÃ­vel/invencÃ­vel, expulsar, banir (temporÃ¡rio/permanente), dinheiro, itens, inventÃ¡rio, histÃ³rico de puniÃ§Ãµes; veÃ­culos (criar, dono, reparar, abastecer, teleportar, excluir, localizar); bases (criar qualquer nÃ­vel, dono, posiÃ§Ã£o, resistÃªncia, senha, reparar, excluir, proteÃ§Ã£o, histÃ³rico de invasÃµes); configuraÃ§Ãµes gerais.
- **Log de auditoria** de toda aÃ§Ã£o administrativa: responsÃ¡vel, horÃ¡rio, jogador afetado, valor antes/depois.
- **Personagem persistente**: vida, fome, sede, energia, estamina, temperatura, sangramento, infecÃ§Ã£o, fraturas, posiÃ§Ã£o.
- **Morte**: todo o equipamento fica no corpo, saqueÃ¡vel por outros jogadores; o corpo some apÃ³s o tempo configurado.
- **InventÃ¡rio sem duplicaÃ§Ã£o**: toda operaÃ§Ã£o tem ID Ãºnico (repetir a chamada nÃ£o aplica duas vezes) e controle de versÃ£o (duas operaÃ§Ãµes simultÃ¢neas sobre o mesmo item: sÃ³ uma vence). Peso e espaÃ§os validados no servidor.
- **Loot** com 5 raridades, tabelas por nÃ­vel de perigo da regiÃ£o, multiplicador configurÃ¡vel e reaparecimento que nÃ£o duplica com reinÃ­cios.
- **Bases de 5 nÃ­veis** com HP, C4 por estrutura, capacidade de membros, custos â€” tudo editÃ¡vel pelo admin. Upgrade de nÃ­vel sem reconstruir. Senhas em portas/cofres com bloqueio apÃ³s tentativas erradas. ManutenÃ§Ã£o periÃ³dica com decaimento e remoÃ§Ã£o de bases abandonadas.
- **Raid**: dano por estrutura individual (C4 exato por nÃ­vel, conforme a tabela do projeto), horÃ¡rios de raid, proteÃ§Ã£o de novos jogadores, proteÃ§Ã£o offline opcional, alarmes, histÃ³rico de danos com autor, bloqueio de reparo logo apÃ³s dano, cofre destruÃ­do vira saqueÃ¡vel.
- **VeÃ­culos**: os 8 tipos com atributos prÃ³prios, chaves (trocadas ao mudar de dono), trancamento, combustÃ­vel, peÃ§as com dano individual (motor, bateria, 4 pneus, carroceria, farÃ³is), reparo consumindo itens reais, persistÃªncia.
- **Economia virtual**: carteira e banco, comerciantes com preÃ§os configurÃ¡veis, transferÃªncias entre jogadores, recompensas, histÃ³rico de transaÃ§Ãµes.
- **Anti-trapaÃ§a**: servidor dedicado autenticado por chave; detecÃ§Ã£o de velocidade/teleporte impossÃ­vel; combustÃ­vel e vida de peÃ§as sÃ³ aumentam via aÃ§Ãµes que consomem itens.
- **Backup e restauraÃ§Ã£o** do PostgreSQL por script (testados).

## Estrutura

```
backend/            API autoritativa (.NET 10, ASP.NET Core, EF Core, PostgreSQL)
  src/Ashkarrow.Api/   cÃ³digo
  tests/Ashkarrow.Tests/ testes de integraÃ§Ã£o (API real + banco real)
  scripts/            backup, restauraÃ§Ã£o, geraÃ§Ã£o de segredos
  docker-compose.yml  PostgreSQL + API
docs/               documentaÃ§Ã£o
game/               jogo em Godot 4 (.NET): cliente, host local e servidor dedicado
run-local.ps1       sobe backend + jogo para testes locais
```

## DocumentaÃ§Ã£o

- [Arquitetura](docs/ARQUITETURA.md)
- [InstalaÃ§Ã£o e operaÃ§Ã£o](docs/INSTALACAO.md)
- [Cadastro do primeiro administrador](docs/PRIMEIRO_ADMIN.md)
- [ConfiguraÃ§Ã£o do servidor](docs/CONFIGURACAO_SERVIDOR.md)
- [Banco de dados](docs/BANCO_DE_DADOS.md)
- [API para o servidor de jogo e painel](docs/API.md)
- [Roteiro por etapas](docs/ROADMAP.md)
- [Jogo: contas, IDs, bases, comandos e testes](docs/JOGO.md)

## InÃ­cio rÃ¡pido (desenvolvimento)

```powershell
cd backend
dotnet test
dotnet run --project src/Ashkarrow.Api
```
