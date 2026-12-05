# Jogo: contas, IDs, bases, comandos e testes

## Conta e personagem

- Na primeira vez, clique em **CRIAR PERSONAGEM**. Escolha nome, sobrenome, usuário, senha e o sobrevivente (setas ao lado).
- Regras: nome e sobrenome só com letras (2 ou mais cada, até 32 no total). Usuário com 3 ou mais caracteres. Senha com 8 ou mais.
- Nas próximas vezes basta usuário e senha em **ENTRAR NO SERVIDOR**.
- O jogo abre em tela cheia sem borda (como o F11).

## IDs

- Toda conta recebe um ID curto no primeiro acesso ao servidor: 2, 3, 4…
- A conta dona do servidor é sempre o **ID 1**, com permissão total. Ela é definida em `local/owner-account.txt` (veja [PRIMEIRO_ADMIN.md](PRIMEIRO_ADMIN.md)).
- Os IDs ficam em `local/player-ids.json`.

## Comandos no chat

| Quem | Comando | O que faz |
|---|---|---|
| Todos | `/id` | Mostra o seu ID |
| Todos | `/base` | Lista as suas bases e diz se a senha está definida |
| Dono da base | `/base senha 1234` | Define ou troca a senha da porta (4 a 8 números) |
| Admin | `/ids` | Lista quem está online, com o ID |
| Admin | `/kick ID [motivo]` | Expulsa o jogador |
| Admin | `/ban ID [horas] [motivo]` | Bane o jogador; sem horas, o banimento é permanente |
| Admin | `/unban ID` | Remove o banimento |
| Admin | `/ir ID` | Teleporta você até o jogador |
| Admin | `/puxar ID` | Traz o jogador até você |
| Admin | `/darbase ID tipo` | Cria uma base na sua frente para o ID. Tipos: `pequena_1`, `pequena_2`, `pequena_3`, `media_1`, `media_2` |
| Admin | `/aviso texto`, `/nc`, `/tp`, `/clima …`, `/ajuda` | Comandos que já existiam |

## Painel staff (`/painelstaff`, só o dono)

O painel tem cinco abas:

- **Staff:** jogadores com o ID, avisos, banimentos e reinício do servidor.
- **Itens:** dar itens.
- **Bases:** 3 bases pequenas e 2 médias. Digite o ID do dono e clique em "Dar para o ID". A base é criada na sua frente.
- **Mundo:** clima (sol, chuva, tempestade, neblina ou automático), hora do dia (6, 12, 18, 22 e 2 h) e o botão para parar ou andar o relógio.
- **Veículos:** criar um veículo na sua frente.

## Bases e baú

- **Porta da base:** o dono (e a staff) abre com **E**. Os outros jogadores digitam a senha no teclado da porta.
  - Depois de 3 senhas erradas, o teclado trava por 1 minuto.
  - Qualquer pessoa pode fechar uma porta aberta.
- **Baú** (item "Baú de madeira"):
  - Use o item para colocar o baú no chão, na sua frente.
  - **E** abre ou fecha o baú, mas só para quem está na frente dele e com visão livre: não dá para abrir por trás nem através de uma parede.
  - Com o baú aberto, **Tab** mostra o que tem dentro.
  - Baú fechado: ninguém mexe nos itens.
- Os arquivos ficam em `local/bases-placed.json` e `local/chests.json`.

## Noite e zumbis

- Das 19h30 às 5h30 surgem mais zumbis (mais corredores) a 60–140 m dos jogadores.
- De dia, os zumbis extras que ninguém está vendo voltam a sumir.
- Os zumbis contornam paredes e passam por vãos estreitos (testado com 65, 75 e 90 cm).
- Veículo em movimento mata zumbi na hora. Um jogador atropelado perde vida conforme a velocidade: cerca de 30 a 30 km/h e 70 a 70 km/h.

## Autotestes

Rodam com a variável `ASH_AUTOTEST_ONLY=<modo>` (veja os scripts de teste locais). Modos novos:

- `bases`: IDs, as 5 bases, a senha da porta, o baú, a noite e o atropelamento.
- `vao`: um zumbi atravessa um vão estreito numa parede de 40 m.
- `auditoria`: confere se há props flutuando e postes sobre o asfalto.
