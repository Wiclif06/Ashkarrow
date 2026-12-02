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
