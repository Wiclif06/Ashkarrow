# Instalação e operação do backend

## Requisitos

| Uso | Requisitos |
|---|---|
| Desenvolvimento | .NET SDK 10, Git. (Opcional: Docker Desktop para PostgreSQL.) |
| Produção | Docker + Docker Compose (Linux ou Windows). |

## 1. Desenvolvimento local (SQLite, sem Docker)

```powershell
cd backend
dotnet test                          # 46 testes de integração
dotnet run --project src/Ashkarrow.Api
```

- A API sobe em `http://localhost:5032` e cria `ashkarrow.db` (SQLite) na pasta do projeto.
- Em desenvolvimento, se `Jwt__SigningKey` não for definido, uma chave temporária é gerada a cada início (tokens deixam de valer ao reiniciar).
- Para que um servidor de jogo local consiga chamar `/server/...`, defina uma chave (mínimo 32 caracteres):

```powershell
$env:GameServer__ApiKeys__0__Name = "dev-server"
$env:GameServer__ApiKeys__0__Key = (powershell -File scripts/new-secret.ps1)
```

## 2. Produção (Docker Compose + PostgreSQL)

1. Gere os segredos e crie `backend/.env` (o arquivo é ignorado pelo Git):

```powershell
cd backend
Copy-Item .env.example .env
powershell -File scripts/new-secret.ps1   # rode 3 vezes: POSTGRES_PASSWORD, JWT_SIGNING_KEY, GAME_SERVER_KEY
notepad .env
```

2. Suba os serviços:

```powershell
docker compose up -d --build
```

3. Verifique:

```powershell
Invoke-RestMethod http://localhost:8080/health      # {"status":"ok","database":true}
```

4. Cadastre o primeiro administrador: [PRIMEIRO_ADMIN.md](PRIMEIRO_ADMIN.md).

Na inicialização a API aplica as migrações do banco e insere os dados padrão que faltarem (itens, níveis de base, veículos, preços, cargos). Alterações feitas pelo admin nunca são sobrescritas.

### Variáveis de ambiente

| Variável | Obrigatória | Descrição |
|---|---|---|
| `ConnectionStrings__Game` | sim | Conexão PostgreSQL (o compose monta a partir de `POSTGRES_PASSWORD`). |
| `Database__Provider` | não | `Postgres` (padrão na imagem Docker) ou `Sqlite`. |
| `Jwt__SigningKey` | sim (produção) | ≥ 32 caracteres. Sem ela a API **não inicia** em produção. |
| `Jwt__LifetimeMinutes` | não | Validade do token de login (padrão 720). |
| `GameServer__ApiKeys__N__Name` / `__Key` | sim | Uma entrada por servidor dedicado. Chave ≥ 32 caracteres. Trocar a chave = revogar o servidor. |
| `Bootstrap__OwnerAccountId` | primeira vez | ID da conta que vira Owner. |
| `Maintenance__IntervalSeconds` | não | Intervalo das rotinas de manutenção (padrão 60). |
| `RateLimits__AuthPerMinute` | não | Tentativas de login/cadastro por IP por minuto (padrão 20). |

### HTTPS

A API escuta HTTP na porta 8080 dentro do contêiner. Em produção, coloque um proxy reverso com TLS na frente (Caddy, Nginx, Traefik ou o balanceador do provedor). Nunca exponha a API sem TLS na internet: tokens e chaves trafegam em cabeçalhos.

## 3. Backups

```powershell
powershell -File scripts/backup.ps1            # mantém os 48 mais recentes em backend/backups/
powershell -File scripts/backup.ps1 -Keep 168
```

Agendar a cada hora no Windows (Agendador de Tarefas):

```powershell
schtasks /Create /SC HOURLY /TN "Ashkarrow Backup" /TR "powershell -NoProfile -ExecutionPolicy Bypass -File C:\caminho\Ashkarrow\backend\scripts\backup.ps1"
```

Copie a pasta `backups/` para outro disco ou nuvem; um backup na mesma máquina não protege contra perda do disco.

### Restauração

```powershell
powershell -File scripts/restore.ps1 -File backups\ashkarrow-20261201-221910.dump
```

O script para a API, substitui **todos** os dados pelos do arquivo em uma única transação e reinicia a API. Desligue os servidores de jogo antes. (Procedimento testado: dados criados depois do backup somem após a restauração.)

## 4. Testes contra PostgreSQL

Por padrão os testes usam SQLite. Para rodar todos contra PostgreSQL real (cada teste cria e apaga seu próprio banco):

```powershell
docker compose up -d db
$env:ASHKARROW_TEST_POSTGRES = "Host=localhost;Port=5432;Username=ashkarrow;Password=<POSTGRES_PASSWORD do .env>"
dotnet test
```

## 5. Novas migrações

Ao alterar entidades:

```powershell
cd backend
dotnet tool restore
dotnet ef migrations add NomeDaMudanca -p src/Ashkarrow.Api -s src/Ashkarrow.Api -o Data/Migrations
```

A migração é aplicada automaticamente no próximo início da API.
