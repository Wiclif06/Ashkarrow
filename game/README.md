# Projeto Unreal Engine 5 (ainda não criado)

Esta pasta receberá o projeto `Ashkarrow.uproject` (C++). Ele ainda não existe porque o Unreal Engine 5 não está instalado nesta máquina, e nenhum código de jogo será considerado pronto sem compilar e rodar.

## O que instalar

1. **Epic Games Launcher → Unreal Engine → Biblioteca → instalar a versão 5.x mais recente.** Nas opções de instalação, marque também *Editor symbols for debugging* (útil para C++) e as plataformas *Linux* se o servidor dedicado for rodar em Linux. Ocupa ~60–100 GB.
2. **Visual Studio** (já instalado: Community 2026). No Visual Studio Installer, confirme a carga de trabalho **Desenvolvimento de jogos com C++** com os componentes *Unreal Engine installer* e o *Windows SDK* mais recente.
3. **Servidor dedicado**: o executável de servidor dedicado exige o Unreal Engine compilado a partir do código-fonte (GitHub da Epic, requer vincular a conta Epic ao GitHub). Para desenvolver e testar o multiplayer no início, o editor roda o modo "Play as Listen/Client + Dedicated Server" sem isso.

A máquina atende bem: RTX 4060, 32 GB de RAM, 207 GB livres.

## Plano da Etapa 1 (lado UE5)

- Módulos C++: `AshkarrowCore` (tipos comuns, cliente HTTP do backend), `AshkarrowGame` (GameMode, PlayerController, Character com câmera 1ª/3ª pessoa e movimento replicado), `AshkarrowUI` (menus e HUD).
- `UBackendSubsystem` (GameInstanceSubsystem no servidor): chama `/server/auth/validate`, `/join`, `/leave`, salva estado a cada 30 s e executa a fila `/server/commands/pending`, com `operationId` persistido para repetição segura.
- Login no cliente via `/auth/login`; o token vai na URL de conexão (`?token=...`) e é validado em `PreLogin` antes de aceitar o jogador.
- Mapa inicial com **World Partition** (8×8 km), Nanite e Lumen ligados, com perfis de escalabilidade para máquinas intermediárias.
