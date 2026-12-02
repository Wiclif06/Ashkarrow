# Arquitetura

## Visão geral

```
 Jogadores (cliente UE5)                 Equipe (painel admin)
        │  UDP (replicação UE5)                  │ HTTPS + JWT
        ▼                                        ▼
 ┌──────────────────────────┐   HTTPS +    ┌──────────────────────────┐
 │ Servidor dedicado UE5     │  X-Server-Key│ Backend Ashkarrow (.NET)  │
 │ (autoritativo: física,    │─────────────▶│ (autoritativo: dados     │──▶ PostgreSQL
 │  combate, IA, movimento)  │◀─────────────│  persistentes, regras)   │
 └──────────────────────────┘              └──────────────────────────┘
```

Há **duas camadas autoritativas**, e o cliente do jogador não confia em nenhuma delas por conta própria:

1. **Servidor dedicado UE5** (a construir): simula o mundo em tempo real — movimento, tiros, recuo, dano por região do corpo, IA dos infectados, física dos veículos. O cliente só envia comandos (inputs); o servidor decide o resultado. Esta é a arquitetura padrão de replicação do Unreal (servidor autoritativo).
2. **Backend** (pronto): guarda tudo o que precisa sobreviver a uma queda ou reinício e tudo que tem valor (itens, dinheiro, bases, veículos, punições, configuração). Só o servidor dedicado, autenticado por chave, pode alterar esses dados. O cliente do jogador só **lê** os próprios dados (`/me/...`).

O jogador nunca fala com os endpoints `/server/...`. Ele faz login no backend, recebe um token e o apresenta ao servidor UE5 ao conectar; o servidor valida o token no backend (`POST /server/auth/validate`).

## Por que um backend separado do servidor UE5

- **Persistência confiável**: o servidor de jogo pode travar; o banco e as regras continuam íntegros.
- **Vários servidores** podem compartilhar contas, punições e (opcionalmente) economia.
- **Painel administrativo** funciona mesmo com o servidor de jogo desligado.
- **Testável**: as regras de negócio (raid, loot, economia) têm testes automáticos independentes do motor gráfico.

## Garantias contra duplicação de itens

| Mecanismo | O que impede |
|---|---|
| `operationId` obrigatório em toda mutação (tabela `ProcessedOperations`) | Repetição de chamada por timeout, perda de conexão ou reinício aplicar a mesma ação duas vezes. A repetição devolve o resultado original. |
| Transação única por operação | Estado parcial (ex.: dinheiro debitado e item não criado). |
| Token de concorrência (`Version`) em itens, personagens, bases, veículos e contas | Duas operações simultâneas sobre o mesmo item: só uma vence, a outra recebe `409`. Testado com 6 requisições paralelas. |
| Loot ligado a pontos de spawn persistentes | Reinícios do servidor recriando loot em cima de loot existente. |
| Combustível/peças só sobem com consumo de itens | Cliente forjando estado do veículo. |

## Módulos do backend

| Pasta | Conteúdo |
|---|---|
| `Domain/` | Entidades, permissões, configurações, dados iniciais (itens, níveis de base, veículos, preços). |
| `Data/` | `GameDb` (EF Core), migrações PostgreSQL, semeadura idempotente. |
| `Infrastructure/` | Erros, idempotência, auditoria, autenticação (JWT e chave de servidor), permissões. |
| `Services/` | Regras: contas, personagens, inventário/loot, bases/raid/manutenção, veículos, economia, admin, configuração, tarefas em segundo plano. |
| `Endpoints/` | Rotas HTTP: públicas (`/auth`, `/me`), servidor (`/server`), painel (`/admin`). |

## Escala (100 jogadores por servidor)

O backend não está no caminho de cada quadro do jogo. O servidor UE5 chama o backend em eventos (pegar item, morrer, explodir C4) e em salvamentos periódicos (ex.: estado do personagem a cada 30–60 s). Com 100 jogadores isso é da ordem de dezenas de requisições por segundo — confortável para uma única instância com PostgreSQL. Para mais servidores, a API é sem estado e pode rodar em várias instâncias atrás de um balanceador.

## Decisões registradas

- **.NET 10 + EF Core + PostgreSQL**: tipagem forte, transações e concorrência otimista nativas, boa integração com UE5 via HTTP/JSON. SQLite é aceito para desenvolvimento e testes.
- **Enums gravados como texto** no banco: legível e seguro contra reordenação.
- **Configuração em banco** (tabela `Settings`, `BaseTiers`, `VehicleTypes`, `TraderPrices`, `Roles`): o admin altera sem reiniciar; valores padrão só são inseridos se ainda não existirem.
- **Segredos só por variável de ambiente**: em produção a API se recusa a iniciar sem `Jwt__SigningKey`.
