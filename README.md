# ASHKARROW

Jogo multiplayer de sobrevivência em mundo aberto (PvP/PvE, construção e invasão de bases), com servidores dedicados autoritativos e totalmente configuráveis.

## Estado atual (honesto)

| Parte | Estado |
|---|---|
| **Backend autoritativo** (`backend/`) | **Funcional e testado.** 46 testes de integração passando em SQLite e em PostgreSQL 17 real. Imagem Docker de produção validada. |
| **Cliente / servidor dedicado UE5** (`game/`) | **Não iniciado.** Unreal Engine 5 ainda não está instalado nesta máquina. Ver [game/README.md](game/README.md). |

Nada do lado visual (mapa, personagem, HUD, veículos dirigíveis, zumbis, efeitos) existe ainda. O que existe é a camada que o servidor de jogo UE5 vai usar para tudo que precisa ser persistente e à prova de trapaça.

### O que o backend já faz (validado por testes)

- **Contas e autenticação**: cadastro/login com senha em hash (PBKDF2), tokens JWT com expiração, limite de tentativas por IP.
- **Primeiro administrador** definido por configuração segura (ID da conta em variável de ambiente), sem credenciais no código. Ver [docs/PRIMEIRO_ADMIN.md](docs/PRIMEIRO_ADMIN.md).
- **Hierarquia Owner > Administrador > Moderador > Suporte > Jogador**, com permissões configuráveis por cargo e regra de patente (ninguém age sobre cargo igual ou superior). Rebaixamentos e banimentos valem na hora, mesmo com token antigo.
- **Painel administrativo (API)**: jogadores online/offline, teleporte, reviver, curar, espectar, invisível/invencível, expulsar, banir (temporário/permanente), dinheiro, itens, inventário, histórico de punições; veículos (criar, dono, reparar, abastecer, teleportar, excluir, localizar); bases (criar qualquer nível, dono, posição, resistência, senha, reparar, excluir, proteção, histórico de invasões); configurações gerais.
- **Log de auditoria** de toda ação administrativa: responsável, horário, jogador afetado, valor antes/depois.
- **Personagem persistente**: vida, fome, sede, energia, estamina, temperatura, sangramento, infecção, fraturas, posição.
- **Morte**: todo o equipamento fica no corpo, saqueável por outros jogadores; o corpo some após o tempo configurado.
- **Inventário sem duplicação**: toda operação tem ID único (repetir a chamada não aplica duas vezes) e controle de versão (duas operações simultâneas sobre o mesmo item: só uma vence). Peso e espaços validados no servidor.
- **Loot** com 5 raridades, tabelas por nível de perigo da região, multiplicador configurável e reaparecimento que não duplica com reinícios.
- **Bases de 5 níveis** com HP, C4 por estrutura, capacidade de membros, custos — tudo editável pelo admin. Upgrade de nível sem reconstruir. Senhas em portas/cofres com bloqueio após tentativas erradas. Manutenção periódica com decaimento e remoção de bases abandonadas.
- **Raid**: dano por estrutura individual (C4 exato por nível, conforme a tabela do projeto), horários de raid, proteção de novos jogadores, proteção offline opcional, alarmes, histórico de danos com autor, bloqueio de reparo logo após dano, cofre destruído vira saqueável.
- **Veículos**: os 8 tipos com atributos próprios, chaves (trocadas ao mudar de dono), trancamento, combustível, peças com dano individual (motor, bateria, 4 pneus, carroceria, faróis), reparo consumindo itens reais, persistência.
- **Economia virtual**: carteira e banco, comerciantes com preços configuráveis, transferências entre jogadores, recompensas, histórico de transações.
- **Anti-trapaça**: servidor dedicado autenticado por chave; detecção de velocidade/teleporte impossível; combustível e vida de peças só aumentam via ações que consomem itens.
- **Backup e restauração** do PostgreSQL por script (testados).

## Estrutura

```
backend/            API autoritativa (.NET 10, ASP.NET Core, EF Core, PostgreSQL)
  src/Ashkarrow.Api/   código
  tests/Ashkarrow.Tests/ testes de integração (API real + banco real)
  scripts/            backup, restauração, geração de segredos
  docker-compose.yml  PostgreSQL + API
docs/               documentação
game/               (futuro) projeto Unreal Engine 5
```

## Documentação

- [Arquitetura](docs/ARQUITETURA.md)
- [Instalação e operação](docs/INSTALACAO.md)
- [Cadastro do primeiro administrador](docs/PRIMEIRO_ADMIN.md)
- [Configuração do servidor](docs/CONFIGURACAO_SERVIDOR.md)
- [Banco de dados](docs/BANCO_DE_DADOS.md)
- [API para o servidor de jogo e painel](docs/API.md)
- [Roteiro por etapas](docs/ROADMAP.md)

## Início rápido (desenvolvimento)

```powershell
cd backend
dotnet test
dotnet run --project src/Ashkarrow.Api
```
