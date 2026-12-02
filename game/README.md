# Jogo (Godot 4 .NET)

Cliente e servidor do Ashkarrow, em **Godot 4.7 com C#**. O mesmo projeto roda como:

- **Cliente** (menu, login, jogo);
- **Host de partida local** (servidor autoritativo + jogador no mesmo processo);
- **Servidor dedicado** headless (`-- --server`).

Todo o estado persistente e com valor (contas, personagem, inventário, loot, mortes, punições) passa pelo backend em `../backend`.

> O projeto começou planejado para Unreal Engine 5. Para ficar jogável já, a engine escolhida foi Godot 4 (instalável sem conta, tudo em arquivos de texto, multiplayer e servidor dedicado nativos). O backend é independente de engine.

## Como jogar localmente

Na raiz do repositório:

```powershell
powershell -ExecutionPolicy Bypass -File run-local.ps1
```

O script cria uma chave de servidor de desenvolvimento em `local/`, inicia o backend (SQLite em `local/ashkarrow-dev.db`), compila e abre o jogo. No menu: **CRIAR CONTA** → **HOSPEDAR PARTIDA LOCAL**.

Para um segundo jogador na mesma rede: abra o jogo em outro PC (ou outra janela), faça login no mesmo backend e use **CONECTAR** com o IP de quem hospeda (porta UDP 7777).

Requisitos: Godot 4.7 .NET (`winget install GodotEngine.GodotEngine.Mono`) e .NET SDK 8+.

## Controles

| Tecla | Ação |
|---|---|
| WASD | mover |
| Shift | correr (gasta fôlego) |
| C | agachar (infectados percebem menos) |
| Espaço | pular |
| Mouse esquerdo / direito | atacar / mirar |
| R | recarregar (usa munição do inventário) |
| E | vasculhar caixa ou corpo |
| Tab | inventário (usar, equipar, guardar, pegar) |
| V | 1ª / 3ª pessoa (se o servidor permitir) |
| Enter | chat por proximidade (60 m) |
| Esc | menu |

## O que já funciona (verificado pelo teste automatizado)

- Login e cadastro no backend; host local e conexão de um segundo jogador pela rede.
- Mapa de 512 × 512 m gerado de forma determinística: vila com hospital e delegacia, base militar com torres, fazenda, posto de combustível, zona contaminada com névoa, lago, floresta, rochas.
- Ciclo dia/noite, chuva, neblina, sombras, oclusão de ambiente.
- Personagem com câmera 1ª/3ª pessoa, corrida, agachar, pulo, passos.
- 88 pontos de loot ligados ao backend, com raridade por nível de perigo da região; caixas vasculhadas ficam abertas e reabastecem pelo tempo configurado.
- Inventário com peso, uso de consumíveis (comida, água, curativo, tala, antibiótico, bolsa de sangue, morfina) e equipamento de armas.
- Sobrevivência no servidor: fome, sede, energia, fôlego, temperatura, sangramento, infecção, fraturas, regeneração.
- Combate: 8 armas de fogo e 2 brancas com cadência, carregador, recarga, dispersão, recuo, alcance e dano por região do corpo (cabeça ×2,5); PvP e PvE com os multiplicadores do servidor.
- Infectados (comum, corredor, militar, brutamontes) que reagem a movimento, corrida e tiros, perseguem e atacam (dano, sangramento, infecção, fratura); mortos reaparecem longe dos jogadores.
- Morte: todos os itens vão para o corpo, saqueável por qualquer jogador; tela de morte e renascimento com kit inicial.
- Comandos administrativos do painel aplicados ao vivo (teleporte, curar, reviver, expulsar, invencível, invisível).
- Salvamento automático a cada 20 s e ao sair; anti-teleporte no servidor.

## Teste automatizado

```powershell
powershell -ExecutionPolicy Bypass -File run-local.ps1 -AutoTest
```

Cria uma conta de teste, hospeda, percorre o mapa, vasculha uma caixa, luta, morre, renasce e salva capturas de tela em `local/screens/`.

## Arte

- **Mapa**: texturas fotográficas, céu HDRI, abetos escaneados, grama, samambaias, arbustos, rochas com musgo, troncos, postes e sacos de lixo do [Poly Haven](https://polyhaven.com) (CC0). Baixados por `tools/fetch-assets.mjs` (com verificação MD5) e não versionados no Git.
- **Árvores**: `tools/build-trees.mjs` converte os abetos escaneados (4 milhões de triângulos cada) em 3 níveis de detalhe (até ~167k / ~55k / ~15k), com casca repetível no tronco e agulhas em recorte alfa.
- **Personagens**: modelos e animações do Mixamo — ver [docs/PERSONAGENS_MIXAMO.md](../docs/PERSONAGENS_MIXAMO.md). Até os arquivos serem adicionados, jogador e infectados usam bonecos provisórios.
- **Física**: Jolt, com colisão estática dividida em blocos de 64 m.

## Limitações atuais

- **Personagem e infectados ainda provisórios** até os arquivos do Mixamo serem adicionados.
- Prédios ainda são volumes simples (com texturas, janelas e telhado); o próximo passo é usar modelos modulares.
- Infectados não usam navegação por malha (podem ficar presos em paredes).
- Ainda não há construção de bases, raid, veículos, clãs ou economia **dentro do jogo** — essas regras já existem no backend e serão ligadas nas próximas etapas.
- Sons são sintetizados (placeholder); chat de voz não implementado.
