# Roteiro por etapas

Legenda: ✅ feito e testado · 🟡 parcial · ⬜ não iniciado. "Backend" = regras/persistência; "UE5" = jogo propriamente dito.

## Etapa 1 — mapa, personagem, movimentação, câmera, multiplayer
| Item | Estado |
|---|---|
| Contas, login, validação do jogador pelo servidor dedicado | ✅ backend |
| Personagem persistente (atributos, posição), entrada/saída, limite de jogadores | ✅ backend |
| Projeto UE5 (C++), servidor dedicado, replicação, personagem, câmera 1ª/3ª pessoa | ⬜ UE5 — requer instalação do Unreal Engine |
| Mapa 8×8 km (World Partition, Nanite, Lumen), ciclo dia/noite, clima | ⬜ UE5 |

## Etapa 2 — inventário, loot, sobrevivência, combate, infectados
| Item | Estado |
|---|---|
| Inventário com peso/espaços, mover/dividir/empilhar, anti-duplicação | ✅ backend |
| Loot com raridades, níveis de perigo por região, reaparecimento | ✅ backend |
| Morte com itens no corpo saqueável | ✅ backend |
| Catálogo de itens (armas fictícias, munição, comida, remédios, materiais, explosivos, peças, roupas, ferramentas, raros) | ✅ backend (50 itens) |
| Simulação de fome/sede/temperatura/sangramento/infecção, caça, pesca, cozinhar | ⬜ UE5 (o backend já persiste os valores) |
| Combate (recuo, acessórios, dano por região), IA dos infectados, hordas | ⬜ UE5 |
| Inventário arrastar-e-soltar (interface) | ⬜ UE5 |

## Etapa 3 — bases, permissões, raid
| Item | Estado |
|---|---|
| 5 níveis com HP/C4/capacidade/custos configuráveis | ✅ backend |
| Estruturas com vida individual, upgrade sem reconstruir, membros e permissões | ✅ backend |
| Senhas com bloqueio, cofres, baús, alarmes, histórico de danos, autor do ataque | ✅ backend |
| Horários de raid, proteção de novatos, proteção offline, reparo bloqueado após dano | ✅ backend |
| Manutenção periódica, decaimento e remoção de bases abandonadas | ✅ backend |
| Construção visual, encaixe de peças, animação de C4, efeitos, destruição parcial | ⬜ UE5 |

## Etapa 4 — veículos
| Item | Estado |
|---|---|
| 8 tipos configuráveis, combustível, peças, chaves, trancamento, porta-malas, persistência | ✅ backend |
| Física (Chaos Vehicles), faróis, buzina, garagens no mapa | ⬜ UE5 |

## Etapa 5 — painel administrativo e persistência
| Item | Estado |
|---|---|
| Hierarquia de cargos com permissões configuráveis, primeiro Owner por configuração | ✅ backend |
| Todas as ações de jogadores/veículos/bases/configuração da especificação | ✅ API |
| Log de auditoria completo | ✅ backend |
| Backups e restauração | ✅ scripts testados |
| Interface do painel (web e/ou dentro do jogo) | ⬜ |

## Etapa 6 — clãs, economia, comerciantes, eventos
| Item | Estado |
|---|---|
| Carteira, banco, comerciantes, transferências, recompensas, histórico | ✅ backend |
| Clãs (tag, emblema, cargos, alianças, guerras, ranking) | ⬜ |
| Contratos/missões, mercado entre jogadores, eventos dinâmicos | ⬜ |

## Etapa 7 — gráficos, otimização, segurança, testes multiplayer
| Item | Estado |
|---|---|
| Validação no servidor, anti-teleporte, controle de permissões | ✅ backend |
| Testes automatizados de regras (46, SQLite e PostgreSQL) | ✅ |
| Otimização gráfica, escalabilidade de qualidade, testes de carga com 100 jogadores | ⬜ UE5 |

## Próximo passo

Instalar o Unreal Engine 5 (ver [game/README.md](../game/README.md)) e iniciar a Etapa 1 do lado UE5, ligando o servidor dedicado a este backend.
