# Personagens e zumbis realistas (Mixamo)

O jogo usa personagens com esqueleto e animações baixados do **Mixamo** (gratuito, conta Adobe). Os arquivos podem ser usados em jogos comerciais, mas **não podem ser redistribuídos como arquivos soltos**, por isso a pasta abaixo não vai para o Git.

## Onde salvar

```
game/assets/characters/mixamo/characters/   ← personagens (com pele)
game/assets/characters/mixamo/animations/   ← animações (sem pele)
```

Use exatamente os nomes de arquivo da tabela.

## 1. Personagens — aba "Characters"

Configuração do download: **Format: FBX Binary (.fbx)** · **Pose: T-pose**.

| Salvar como | O que procurar no Mixamo | Sugestão |
|---|---|---|
| `survivor.fbx` | `soldier` ou `swat` (roupa tática/civil, aparência realista) | qualquer personagem humano realista |
| `zombie_common.fbx` | `zombie` | ex.: *Zombiegirl W Kurniawan* |
| `zombie_runner.fbx` | `zombie` / `parasite` | ex.: *Parasite L Starkie* |
| `zombie_military.fbx` | `zombie` / `cop` | um zumbi com roupa de uniforme |
| `zombie_brute.fbx` | `mutant` / `warrok` | ex.: *Warrok W Kurniawan* ou *Mutant* |

### Sobreviventes jogáveis (escolhidos no menu)

Baixados **With Skin**. O jogador escolhe um deles na tela inicial, depois do login; a escolha vai para o servidor ao entrar na partida, fica salva no personagem (backend, campo `AppearanceJson`) e aparece para os outros jogadores e no corpo após a morte. Sem o arquivo, o jogo usa `survivor.fbx`.

| Salvar como | Personagem no Mixamo | Nome no jogo |
|---|---|---|
| `m_remy.fbx` | Remy | Rafael |
| `m_brian.fbx` | Brian | Bruno |
| `m_josh.fbx` | Josh | Júlio |
| `m_leonard.fbx` | Leonard | Leonardo |
| `m_drake.fbx` | Drake | Diego |
| `f_kate.fbx` | Kate | Karina |
| `f_megan.fbx` | Megan | Marina |
| `f_sophie.fbx` | Sophie | Sofia |

A lista de ids aceitos fica em `backend/src/Ashkarrow.Api/Domain/Appearance.cs` e `game/scripts/Core/Survivors.cs`.

## 2. Animações — aba "Animations"

Antes de procurar, selecione o personagem **survivor** (para as animações do jogador) ou **zombie_common** (para as dos zumbis).

Configuração do download: **Format: FBX Binary (.fbx)** · **Skin: Without Skin** · **Frames per Second: 30** · **Keyframe Reduction: none**. Em animações de locomoção, marque **In Place**.

| Salvar como | Procurar | In Place |
|---|---|:-:|
| `player_idle.fbx` | `Idle` | — |
| `player_walk.fbx` | `Walking` | ✔ |
| `player_run.fbx` | `Running` | ✔ |
| `player_crouch_walk.fbx` | `Crouched Walking` | ✔ |
| `player_death.fbx` | `Dying` | — |
| `zombie_idle.fbx` | `Zombie Idle` | — |
| `zombie_walk.fbx` | `Zombie Walk` | ✔ |
| `zombie_run.fbx` | `Zombie Running` | ✔ |
| `zombie_attack.fbx` | `Zombie Attack` | — |
| `zombie_death.fbx` | `Zombie Death` | — |

## 3. Depois de salvar

Avise e o jogo passa a usar esses modelos: o jogador e os quatro tipos de infectado com animações de parado, andar, correr, atacar e morrer, sincronizadas pela rede. Enquanto os arquivos não existirem, o jogo continua usando os bonecos provisórios.
