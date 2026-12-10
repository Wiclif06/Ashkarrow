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
  - A porta tem mola: aberta, ela fecha sozinha depois de 12 segundos sem ninguém parado na porta.
- **Baú** (item "Baú de madeira"):
  - Use o item para colocar o baú no chão, na sua frente.
  - **E** abre ou fecha o baú, mas só para quem está na frente dele e com visão livre: não dá para abrir por trás nem através de uma parede.
  - Com o baú aberto, **Tab** mostra o que tem dentro.
  - Baú fechado: ninguém mexe nos itens.
- Os arquivos ficam em `local/bases-placed.json` e `local/chests.json`.

### As 12 bases e a invasão com C4

- Cada parede é dividida em trechos de ~1,4 m. As C4 que explodem no mesmo trecho se somam; ao chegar no número da base, o trecho desaba e abre um buraco por onde dá para passar. A porta também é um trecho.
- A C4 é instalada com uma animação (não se mexa). Ela fica grudada na parede com cronômetro vermelho, LED piscando e bipe, que acelera nos últimos 10 segundos. Explode depois de **3 minutos**.
- O dono conserta os buracos com `/base reparar`.

  | Base | Tamanho | C4 por trecho |
  |---|---|---|
  | Cabana de madeira | Pequena | 4 |
  | Barraco de alvenaria | Pequena | 5 |
  | Bunker de concreto | Pequena | 6 |
  | Casa de alvenaria | Média | 6 |
  | Galpão fortificado | Média | 7 |
  | Casa de tijolos aparentes | Média | 7 |
  | Casa de contêineres | Média | 8 |
  | Posto de guarda fortificado | Média | 9 |
  | Armazém reforçado | Grande | 10 |
  | Casarão | Grande | 11 |
  | Complexo bunker | Grande | 12 |
  | Bunker-cofre | Cofre | à prova de C4: só entra quem achar a porta aberta |

- A porta de todas as bases fecha sozinha 12 s depois que ninguém está nela. Para o Bunker-cofre, "esquecer a porta aberta" é, portanto, uma janela curta.

### Baús e cofres (15 tipos)

- Preço no mercado negro; nas lojas da safe zone custa 50 % a mais.
- Cofres só abrem para quem os colocou (e para o dono da base onde estão).

  | Item | Espaços | Peso máx. | Preço (mercado negro) |
  |---|---|---|---|
  | Caixote de feira | 8 | 25 kg | 60 |
  | Caixa organizadora | 10 | 30 kg | 90 |
  | Caixa térmica | 10 | 30 kg | 110 |
  | Caixa de ferramentas grande | 12 | 45 kg | 160 |
  | Caixa de munição militar | 8 | 40 kg | 180 |
  | Baú de madeira | 30 | 120 kg | 250 |
  | Baú militar | 24 | 100 kg | 320 |
  | Caixa metálica reforçada | 36 | 160 kg | 480 |
  | Caixote militar de armas | 40 | 200 kg | 620 |
  | Armário de aço | 40 | 180 kg | 700 |
  | Armário de armas | 30 | 200 kg | 900 |
  | Cofre pequeno | 12 | 60 kg | 1.200 |
  | Cofre médio | 24 | 120 kg | 2.200 |
  | Cofre de armas | 30 | 220 kg | 3.500 |
  | Cofre-forte | 60 | 400 kg | 6.000 |

## Interação, recarga e morte

- **E** escolhe o que está na sua frente: porta, item ou corpo. Se houver mais de um perto, vence o que você está olhando.
- Não dá para pegar item nem revistar corpo através de parede, chão ou porta fechada. O servidor também confere isso.
- Durante a recarga a arma não dispara: o gatilho trava assim que você aperta **R** e só volta quando a recarga termina.
- Ao morrer, só o corpo fica no chão (o seu personagem em pé some). A tela de morte mostra a causa e quanto tempo você sobreviveu. O botão "Renascer" libera depois de 3 s.

## Armas novas (modelos CC0 do OpenGameArt)

| Arma | Munição | Pente | Raridade |
|---|---|---|---|
| Pistola M1911 | .45 | 7 | Incomum |
| Revólver .357 Magnum | .357/.38 | 6 | Rara |
| Revólver antigo de oficial | .357/.38 | 7 | Comum |
| Fuzil AK-47 de coronha de madeira | 7.62x39 | 30 | Rara |
| Fuzil de ferrolho Lee-Enfield | .308 | 10 | Incomum |
| Rifle de caça semiautomático | .308 | 5 | Incomum |
| Escopeta de cano duplo | calibre 12 | 2 | Comum |

- Os revólveres recarregam devagar (bala por bala) e não aceitam silenciador.
- A escopeta de cano duplo dispara os dois canos em sequência e não aceita miras.
- Os modelos ficam em `game/assets/ext/weapons2` (fora do git). Para refazê-los, use `tools/build-weapons2.py` no Blender.

## Inventário

- Coluna "PERTO DE VOCÊ": o baú ou corpo aberto (com espaços e peso usados) e os itens no chão. Arrastar para essa coluna larga o item no chão.
- As roupas mostram o que carregam. Clique no título de uma peça para recolher ou expandir.
- Cada item tem condição: Intacto, Desgastado, Danificado, Muito danificado ou Arruinado, com uma cor para cada.
- Passe o mouse sobre um item para ver os detalhes.
- Slots de equipamento vazios mostram a silhueta do que vai neles.

## Mundo

- Casas mobiliadas:
  - sala com sofá, rack com TV e ventilador de teto;
  - cozinha com fogão e pia;
  - quarto com cama e guarda-roupa;
  - banheiro azulejado com vaso, pia e chuveiro, nas casas mais largas.
- Paredes com sujeira e escorridos sob janelas e beirais. Caixas-d'água redondas nas lajes da favela.
- Jardins nos lotes da cidade: canteiros de arbustos floridos junto ao muro (hibisco, buganvília, ixora, alamanda, gardênia), flores e bananeiras no quintal.
- Sítios têm bananeiras atrás da casa e arbustos na frente. A praça alterna arbustos podados e floridos.
- Manchas de flores silvestres (5 tipos) aparecem no capim.
- Zumbis: comum, corredor (mais magro e pálido), militar e brute (maior e mais pesado). Todos são humanos, com sujeira e sangue.
- A pele dos personagens tem subsurface scattering.
- Itens largados e derrubados caem até o chão (não ficam flutuando).
- Postos de gasolina com bombas modernas (3 bicos por lado, mangueiras, visores e terminal de cartão) voltadas para as pistas. Ilhas com meio-fio zebrado, frades amarelos, lixeira e extintor. Cobertura com forro, luminárias embutidas, pilares revestidos e faixa de marca. Piso com juntas e manchas de óleo. Gaiola de botijões e freezer de gelo na frente da loja.
- Minimapa com relevo: sombreado das encostas, tons mais claros no alto, curvas de nível a cada 10 m (mais fortes a cada 50 m), estradas amarelas, ruas brancas, casas, nomes dos lugares próximos e pontos cardeais N, L, S e O.
- Um ano de abandono: cerca de 1 em cada 7 vidraças já começa quebrada, as manchas de umidade e escorridos ficaram mais fortes, há mais mato e lixo nas calçadas e a igreja está com a pintura desbotada.
- Favela do Morro: fica na encosta de um morro de ~55 m, com becos de concreto (sem capim), casas de 1 a 4 andares com porta de entrada e fios entre os postes.
- Vidros: 2 tiros trincam a vidraça e o 3º a estilhaça, com cacos e som. Depois disso as balas atravessam.
- Mar: as ondas são calculadas igual na tela e no servidor. Quem nada mais de 50 m além da arrebentação atrai um tubarão; ele circula e ataca em 8 s, a menos que a pessoa volte para perto da praia.
- Telhados de fibrocimento ondulado na favela, mais tijolo aparente e reboco desbotado. Caminhão-baú, pneus, ganchos de açougue e destroços de helicóptero foram refeitos com mais detalhes.

## Personagens realistas (Microsoft Rocketbox)

- Os sobreviventes e os zumbis usam avatares do Microsoft Rocketbox (licença MIT), com textura de cor, normal e especular.
- Os arquivos ficam em `game/assets/ext/rocketbox/<Avatar>/` e não vão para o git. A licença está em `LICENSE.md` na mesma pasta.
- Sem essa pasta, o jogo volta para os modelos Mixamo.
- Sobreviventes (id → avatar):

  | Id | Nome | Avatar |
  |---|---|---|
  | `m_remy` | Rafael | Male_Adult_01 |
  | `m_brian` | Bruno | Male_Adult_04 |
  | `m_josh` | Júlio | Male_Adult_08 |
  | `m_leonard` | Leonardo | Male_Adult_12 |
  | `m_drake` | Diego | Mixamo |
  | `f_kate` | Karina | Female_Adult_01 |
  | `f_megan` | Marina | Female_Adult_03 |
  | `f_sophie` | Sofia | Female_Adult_07 |
  | `f_lara` | Larissa | Female_Adult_10 (novo) |

- Zumbis:
  - comum e corredor sorteiam entre pessoas comuns (Male_Adult_01, 04, 08 e 12; Female_Adult_01, 03, 07 e 12), o operário (Construction_Male_02) e o enfermeiro (Medical_Male_02);
  - o militar usa Police_Male_02;
  - o brute usa Construction_Male_02, Male_Adult_08 ou Male_Adult_12.
  - O shader deixa a pele cinza-esverdeada, com hematomas e veias. As roupas ficam desbotadas e imundas, com manchas de podridão, sangue seco e escorridos.
- `RocketboxRig` renomeia o esqueleto Biped para os nomes Mixamo e o coloca em pose T. Por isso as mesmas animações, poses de arma e mãos funcionam nos dois tipos de modelo.

## Veículos e combustível

- Cada veículo tem tanque e consumo próprios. Os veículos aparecem com 35 % a 75 % do tanque.

  | Veículo | Tanque | Consumo |
  |---|---|---|
  | Sedã | 55 L | 9 L/100 km |
  | Caminhonete 4x4 | 80 L | 13 L/100 km |
  | Moto esportiva | 15 L | 5 L/100 km |
  | Moto de trilha | 8 L | 4 L/100 km |
  | Blindado 4x4 | 160 L | 35 L/100 km |
  | Helicóptero | 300 L | 90 L/100 km |

- O painel mostra o marcador de combustível (E a F, em litros) e acende a luz "RESERVA" abaixo de 12 %.
- Sem combustível, o motor apaga e não pega mais.
- Para abastecer, chegue a até 6 m do veículo parado e use um "Galão de combustível (20 L)". Leva 6 segundos.

- Interior dos carros: painel com mostradores iluminados, volante de couro com 3 raios, saídas de ar, rádio, porta-luvas, pedais, assoalho de carpete e retrovisor espelhado. Os vidros ficaram mais transparentes.

## Visão noturna térmica

- Item "Óculos de visão noturna térmica" (`rare_nvg`). Com ele no inventário, a tecla **N** liga e desliga.
- Ligado: zumbis e jogadores aparecem em amarelo e vermelho; o resto da imagem fica verde e clara, mesmo à noite.

## Gráficos

- Presets: Baixo, Médio, Alto, Ultra e **Ultra realista**.
- O Ultra realista tem:
  - luz indireta (SSIL) e oclusão de ambiente na qualidade máxima;
  - sombras de 240 m que endurecem no contato e suavizam com a distância;
  - a maior distância de visão e a grama mais densa.
- Os autotestes podem forçar um preset com `ASH_QUALITY=0..4`, sem mudar a escolha salva do jogador.

## Noite e zumbis

- Velocidade de corrida dos zumbis (20 % menor que antes): corredor 5,3 m/s, militar 3,7, comum 3,2 e brute 2,7. Um sobrevivente correndo (5,2 m/s) escapa de todos, menos do corredor.
- Das 19h30 às 5h30 surgem mais zumbis (mais corredores) a 60–140 m dos jogadores.
- De dia, os zumbis extras que ninguém está vendo voltam a sumir.
- Os zumbis contornam paredes e passam por vãos estreitos (testado com 65, 75 e 90 cm).
- Veículo em movimento mata zumbi na hora. Um jogador atropelado perde vida conforme a velocidade: cerca de 30 a 30 km/h e 70 a 70 km/h.

## Autotestes

Rodam com a variável `ASH_AUTOTEST_ONLY=<modo>` (veja os scripts de teste locais). Modos novos:

- `bases`: IDs, as 5 bases, a senha da porta, o baú, a noite e o atropelamento.
- `vao`: um zumbi atravessa um vão estreito numa parede de 40 m.
- `auditoria`: confere se há props flutuando e postes sobre o asfalto.
- `props`: fotos de carros abandonados, casas em ruína, interiores de lojas e das fachadas da delegacia e do hospital (filtro opcional `ASH_SIGHTS=carro,ruina,loja_café,fachada_policia,fachada_hospital`).
- `galeria` com `ASH_GALLERY_ONLY="id1,id2"`: close de cada arma (lado, cima e frente).
- `mira`: o tiro não cai com a distância.
- `dano`: sniper mata zumbi com 2 tiros no corpo ou 1 na cabeça.
- `meiofio`: zumbi sobe o meio-fio.
- `baus`: os 15 baús e cofres, preços e quem pode abrir.
- `raid`: C4 somando por trecho, buraco, porta explodida, reparo, cofre imune e galeria das 12 bases.
- `inventario`: a tela de inventário.
- `comodos`: sala, cozinha, quarto e banheiro de várias casas.
- `plantas`: jardins, quintais, sítio, praça e campo florido.
- `skins`: close dos zumbis e sobreviventes e fotos em movimento (andar, correr, atacar). Loga a altura de quadril, cabeça e pés.
- `propsgal`: foto de cada prop de `Fixtures` e `Plants` numa plataforma (filtro opcional `ASH_PROPS=nome1,nome2`).
- `rbinfo`: lista malhas e ossos de dois avatares Rocketbox.
- `portas`: ~140 portas de todo tipo, por fora e por dentro; aperta E e confere se abre. Também confere se algum item é oferecido através de parede.
- `pedidos`: fotos do minimapa (cidade e estrada), trava de tiro na recarga e tela de morte.
- `vidro`: 3 tiros numa vidraça (trinca, trinca, estilhaça) e o 4º atravessa.
- `termica`: liga a visão térmica e confere a cor dos zumbis.
- `mar`: nado, tubarão, fuga para a praia e morte.
- `favela`: fotos da encosta, de um beco, da rua principal e de cima do morro.
- `modelos`: todos os sobreviventes lado a lado.
