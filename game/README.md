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

O script cria uma chave de servidor de desenvolvimento em `local/`, inicia o backend (SQLite em `local/ashkarrow-dev.db`), compila e abre o jogo. No menu: **CRIAR CONTA** → **JOGAR · HOSPEDAR PARTIDA** (o personagem é escolhido com as setas embaixo dele).

Para um segundo jogador na mesma rede: abra o jogo em outro PC (ou outra janela), faça login no mesmo backend e use **CONECTAR** com o IP de quem hospeda (porta UDP 7777).

Requisitos: Godot 4.7 .NET (`winget install GodotEngine.GodotEngine.Mono`) e .NET SDK 8+.

## Controles

| Tecla | Ação |
|---|---|
| WASD | mover |
| Shift | correr (gasta fôlego) |
| Ctrl (ou C) | toque: agachar / levantar · segurar: deitar (infectados percebem menos; deitado o alvo é menor) |
| Espaço | pular |
| Mouse esquerdo / direito | atacar / mirar |
| R | recarregar (usa munição do inventário) |
| 1 / 2 / 3 | sacar arma longa / pistola / arma branca (de novo guarda) |
| X | guardar a arma |
| E | pegar item do chão, abrir/fechar porta, vasculhar corpo, negociar no mercado negro |
| F1 | mostrar a ajuda de teclas |
| Tab | inventário: arraste roupas para o personagem para vestir, para a mochila para tirar, para "No chão" para largar; clique duplo usa |
| M | mapa (roda do mouse: zoom, arrastar: mover, Espaço: centralizar; botão direito: marcador temporário · duplo clique direito: marcador fixo, que continua salvo depois de sair do jogo · botão direito em cima de um marcador: menu com Fixar / Excluir) |
| V | 1ª / 3ª pessoa (se o servidor permitir) |
| Enter | chat por proximidade: só quem está a até 50 m lê a mensagem |
| Esc | menu |

### Comandos de administrador (chat)

Só contas com cargo **Owner** ou **Admin** podem usar; a conta do dono é definida em `local/owner-account.txt` (o id da conta, nunca vai para o git), lido pelo `run-local.ps1` ao iniciar o backend. Para o administrador a barra `/` é opcional.

| Comando | O que faz |
|---|---|
| `/aviso texto` | faixa de aviso no topo da tela de todos os jogadores do servidor |
| `/nc` | liga/desliga o modo voo: invisível, invencível, sem colisão (WASD + Espaço sobe, Ctrl desce, Shift acelera) |
| `/tp` | teleporta para o marcador do mapa (M) |
| `/tp x z` | teleporta para a coordenada |
| `/tp nome` | vai até outro jogador |
| `/ajuda` | lista os comandos |

## O que já funciona (verificado pelo teste automatizado)

- Login e cadastro no backend; host local e conexão de um segundo jogador pela rede.
- Mapa de 5 × 5 km gerado de forma determinística (terreno detalhado carregado em blocos ao redor do jogador), com 12 cidades ligadas por estradas: Porto Velho, Nova Esperança, Monte Azul, Rio Claro, Pedra Branca e Morro Alto (cidades com prefeitura, delegacia, hospital, mercado, bombeiros, loja de roupas e um centro de prédios colados com lojas no térreo e sacadas) e Vila Cinza, Santa Luzia, São Bento, Campo Alegre, Serra Verde e Boa Vista (vilas com igreja, delegacia, hospital, mercado e loja de roupas). Bairros com seis casas por quarteirão, cercas, portões e quintais; ruas com faixa central, faixas de pedestre, postes, carros estacionados, lixeiras e hidrantes. A Favela do Morro, ao lado de Morro Alto, tem cerca de 370 casas de tijolo ou reboco desbotado coladas umas nas outras ao longo de becos tortos, com pilares e vigas de concreto aparentes, andares inacabados com vergalhão, lajes, caixas d'água, varais, grades e fiação. Também: aeroporto, base militar, distrito industrial, Zona Contaminada, quatro fazendas, três postos, cinco lagos e florestas.
- Zona Segura Refúgio: área murada com portões, torres e barracas onde ninguém leva tiro nem dano de ataque, as armas não disparam e os infectados não entram (fome, sede e sangramento continuam). Dentro dela fica o Mercado Negro: vende-se qualquer item da mochila (o preço cai com o desgaste) e compram-se munição, comida, remédios e materiais com o dinheiro da carteira do backend; armas raras, explosivos e equipamento militar só são comprados, nunca vendidos.
- Janelas de verdade: aberturas na parede com vidro, batente, travessa e peitoril (algumas tapadas com tábuas); prédios com sacadas só nos andares de cima.
- Mapa (M) em estilo topográfico limpo (campos claros, matas verdes, água azul, estradas em âmbar, ruas brancas, prédios com sombra, curvas de nível), quadrículas A–J × 1–10, legenda e nomes que não se sobrepõem. Marcadores: o temporário (âmbar) e os fixos (ciano, salvos neste computador) aparecem no mapa, na bússola e no mundo como uma coluna de luz com um anel no chão, visível de longe e que some quando você chega.
- Toda casa tem porta que abre e fecha com E (sincronizada entre jogadores; fechada, bloqueia a passagem), parede interna, teto e móveis (sofá, mesa de centro, estante, quadro, mesa de jantar, planta, cama, criado-mudo, armário). Prédios públicos têm portas duplas, prateleiras, mesas e leitos.
- Ciclo dia/noite, chuva, neblina, sombras, oclusão de ambiente.
- Escolha de personagem no menu (5 homens e 3 mulheres, com prévia 3D), salva no servidor e visível para os outros jogadores.
- Personagem com câmera 1ª/3ª pessoa, corrida, agachar, deitar (rastejando), pulo com pernas recolhidas, passos. Em 1ª pessoa aparecem os braços e as mãos do personagem segurando a arma (com a roupa vestida), balançando ao andar e baixando a arma ao correr.
- Sem baús: os itens ficam no chão (com modelo 3D) em cerca de 1.900 pontos fixos ligados ao backend, com raridade por nível de perigo da região. Cada ponto reabastece a cada 6 horas no mesmo lugar, sempre com um item diferente do anterior.
- Inventário com peso, uso de consumíveis (comida, água, curativo, tala, antibiótico, bolsa de sangue, morfina) e equipamento de armas. Comer, beber e se tratar têm animação (o item vai à boca ou ao braço por alguns segundos e só então faz efeito; a arma abaixa enquanto isso). A faca e o facão têm golpe em arco, em 1ª e 3ª pessoa.
- Tela de carregamento com dicas e progresso desde o "Jogar" até o mundo aparecer.
- Lojas temáticas no térreo das cidades: barbearia (cadeiras, espelhos, piso xadrez, poste listrado), farmácia (prateleiras, balcão, cruz verde), mercado (gôndolas, geladeiras, caixas, carrinhos), padaria, açougue, bar, oficina, papelaria, loja de roupas, banco, hotel, delegacia (recepção com vidro, mesas, celas, bandeiras), hospital (leitos com cortina) e igreja (bancos), com vitrines e toldos.
- Itens no chão com modelo próprio (vara de pescar, ferramentas, comida, remédios, explosivos, materiais, mochila…) e mochila vestida com volume, bolsos, alças e fivelas.
- Roupas no chão (camiseta, flanela, moletom, jaqueta de couro, capa de chuva, parka, jeans, calça cargo, gorro, boné, tênis, coturno, luvas): vestir/tirar no inventário (Tab), uma peça por parte do corpo. Roupas aquecem (frio à noite e na chuva causa hipotermia) e algumas dão proteção; capacete e colete militares também são vestíveis. Roupa pega no chão é vestida automaticamente se a parte do corpo estiver livre. A roupa vestida aparece no personagem (para você e para os outros jogadores), inclusive mochila, colete e capacete. Itens podem ser largados no chão e somem depois de um tempo.
- Sobrevivência no servidor: fome, sede, energia, fôlego, temperatura, sangramento, infecção, fraturas, regeneração.
- HUD limpa, sem caixas: bússola fina com os graus, hora no canto, cinco anéis com ícone (vida, fome, sede, energia, fôlego) que ficam discretos quando cheios e acendem/piscam quando baixos, etiquetas de estado (sangrando, infecção, fratura, frio), munição sem moldura com os atalhos 1/2/3, avisos e efeito de dano.
- Combate: a arma sacada aparece na mão (1ª e 3ª pessoa, visível para os outros jogadores); 8 armas de fogo e 2 brancas com cadência, carregador, recarga, dispersão, recuo, alcance e mira. Tiros matam por número fixo, qualquer que seja a arma: infectado com 1 tiro na cabeça, 3 no corpo ou 5 em braços, mãos, pernas ou pés; jogador com 1 na cabeça, 10 no corpo ou 20 em braços, mãos, pernas ou pés (o colete não muda essa contagem; uma rajada de espingarda conta como um tiro). Armas brancas usam o dano da arma e os multiplicadores do servidor. Arma de fogo encontrada já vem com 5 a 30 balas no carregador (limitado à capacidade dele).
- 240 infectados espalhados pelo mapa (os longe de jogadores ficam dormentes para poupar CPU) (comum, corredor, militar, brutamontes) com vozes gravadas (OpenGameArt, CC0), que reagem a movimento, corrida e tiros, perseguem e atacam (dano, sangramento, infecção, fratura); mortos reaparecem longe dos jogadores.
- Morte: todos os itens vão para o corpo, saqueável por qualquer jogador; tela de morte e renascimento com kit inicial.
- Comandos administrativos do painel aplicados ao vivo (teleporte, curar, reviver, expulsar, invencível, invisível).
- Salvamento automático a cada 20 s e ao sair; anti-teleporte no servidor.

## Teste automatizado

```powershell
powershell -ExecutionPolicy Bypass -File run-local.ps1 -AutoTest
```

Cria uma conta de teste, hospeda, percorre o mapa, pega itens do chão, abre e fecha porta de casa, saca as armas, luta, morre, renasce e salva capturas de tela em `local/screens/`. Também visita as cidades novas, a favela, a zona segura (vende um item no mercado negro e confere a carteira), testa agachar/deitar/pular e as mãos em 1ª pessoa. Com `$env:ASH_AUTOTEST_ONLY = "fp"` roda só a verificação rápida das mãos em 1ª pessoa.

## Arte

- **Mapa**: texturas fotográficas, céu HDRI, abetos escaneados, grama, samambaias, arbustos, rochas com musgo, troncos, postes e sacos de lixo do [Poly Haven](https://polyhaven.com) (CC0). Baixados por `tools/fetch-assets.mjs` (com verificação MD5) e não versionados no Git.
- **Árvores**: `tools/build-trees.mjs` converte os abetos escaneados (4 milhões de triângulos cada) em 3 níveis de detalhe (até ~167k / ~55k / ~15k), com casca repetível no tronco e agulhas em recorte alfa.
- **Personagens**: modelos e animações do Mixamo — ver [docs/PERSONAGENS_MIXAMO.md](../docs/PERSONAGENS_MIXAMO.md). Sem os arquivos, jogador e infectados usam bonecos provisórios.
- **Roupas**: o modelo do personagem não muda visualmente ao vestir (os modelos do Mixamo já vêm vestidos); o efeito é de jogo (calor e proteção).
- **Física**: Jolt, com colisão estática dividida em blocos de 64 m.

## Limitações atuais

- Prédios ainda são volumes simples (com texturas, janelas e telhado); o próximo passo é usar modelos modulares.
- Infectados não usam navegação por malha (podem ficar presos em paredes).
- Ainda não há construção de bases, raid, veículos, clãs ou economia **dentro do jogo** — essas regras já existem no backend e serão ligadas nas próximas etapas.
- Sons são sintetizados (placeholder); chat de voz não implementado.
