# Xenoblade PC Edition

**Port não oficial de Xenoblade para PC.** &nbsp;·&nbsp; [English](#english)

Esse projeto começou só com o Xenoblade 2, porque eu queria jogar o game no PC rodando liso e com imagem nítida. Acabei expandindo a ideia pra trilogia toda, e com a 0.7.0 os três jogos rodam, num launcher só.

## Como está cada jogo

| Jogo | Situação |
|---|---|
| **Xenoblade Chronicles 2** e *Torna* | Jogável, com tradução PT-BR |
| **Xenoblade Chronicles 3** e *Futuro Redimido* | Jogável, com tradução PT-BR |
| **Xenoblade Chronicles: Definitive Edition** e *Futuros Conectados* | Jogável no Windows, com tradução PT-BR (novidade da 0.7.0) |

O projeto usa as edições de Switch 2 dos jogos (no primeiro, a versão 2.0.0). **Os jogos não vêm inclusos aqui:** você precisa usar a sua própria cópia (`.nup`).

## Onde roda

- **Windows 10 e 11.**
- **Linux:** Xenoblade 2 e 3, em distros atuais (Ubuntu 24.04, Fedora 40, Arch e parecidas). Por enquanto ele continua na 0.6.0, e o primeiro jogo ainda não roda lá. Só consegui testar numa máquina virtual, sem placa de vídeo de verdade, então me conta como rodou aí.
- **GPU:** NVIDIA, AMD e Intel. DLSS nas RTX e FSR 4 nas Radeon RX 6000, 7000 e 9000 (cada um é baixado do GitHub oficial da NVIDIA ou da AMD se você quiser usar). Nas outras, FSR 3.1.
- **CPU:** Intel ou AMD com AVX2 (basicamente de 2013 pra cá).

Como eu testo quase tudo no meu PC com placa NVIDIA, se você rodar em AMD ou Intel e puder [abrir uma issue](https://github.com/nyx2sw/XenobladeTrilogyRE/issues) contando como ficou, ajuda demais.

## Desempenho

Foi onde gastei mais tempo mexendo. Os jogos originais foram feitos pra 30 ou 60 FPS, mas no PC dá pra ir bem além disso. No meu setup (Ryzen 7 5700X3D + RTX 5070) em 1440p, o Xenoblade 2 costuma passar de 120 FPS, e o 1 e o 3 ficam entre 100 e 120 FPS em áreas abertas.

Se o seu PC for mais modesto, o launcher detecta a sua placa e já sugere uma configuração equilibrada. A ideia aqui é só melhorar nitidez e fluidez, mantendo o visual original dos jogos como eles são.

Na primeira vez que você abre um jogo, o launcher prepara os efeitos pra sua placa de vídeo. Leva alguns minutos e serve pra ele não ficar travando enquanto você joga. Se não quiser esperar, tem o botão **Jogar sem esperar**.

## Tradução em português

- **Xenoblade 1:** menus, legendas e missões em PT-BR, incluindo *Futuros Conectados*. As imagens dos tutoriais ainda estão em inglês.
- **Xenoblade 2:** tradução completa para PT-BR, podendo escolher entre os nomes ocidentais (Pyra, Mythra) ou os originais em japonês (Homura, Hikari).
- **Xenoblade 3:** tradução completa da campanha e de *Futuro Redimido* (diálogos e menus), também com opção de nomes ocidentais (Teach, Juniper) ou japoneses (Shidou, Yuzuriha).
- Dá pra trocar os nomes ou voltar ao idioma original a qualquer momento. No 3, dá pra mudar isso inclusive dentro do jogo, em **Opções › PC**.
- A interface do launcher tem suporte a português, inglês, espanhol, francês, alemão, italiano e japonês.

## Como instalar e jogar

1. Baixe o `win-x64.zip` na [página de Releases](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/latest) (no Linux, o `linux-x64.tar.gz` da [0.6.0](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/tag/v0.6.0)) e extraia em uma pasta. Reserve cerca de 45 GB livres para cada jogo que for instalar (30 GB pro primeiro).
2. Abra o `Xenoblade2Launcher` e selecione o jogo.
3. O instalador vai pedir o arquivo `.nup` da sua cópia e cuida do resto em alguns minutos. Se precisar fechar no meio, ele retoma de onde parou quando você abrir de novo.

Na primeira vez, o Windows pode mostrar o aviso do SmartScreen porque o executável não tem assinatura digital.

Dá pra colocar os três na biblioteca da Steam ou na área de trabalho pelas **Configurações** de cada jogo.

## Já usa uma versão antiga?

**Não precisa baixar tudo de novo.** Basta abrir o launcher antigo que ele avisa da atualização e faz o update sozinho, mantendo seus saves, configurações e jogos intactos. O aviso aparece no topo da primeira tela. Até a 0.7.0, ele só aparecia depois de entrar no Xenoblade 2.

Se você vem de uma versão anterior à 0.6.0, entre depois em **Configurações › Sistema** e clique em **Compilar de novo**, que ativa as melhorias de desempenho do Xenoblade 2.

**No Linux:** se o seu launcher é o 0.2.8, ele saiu com um defeito e não consegue se atualizar. Baixe o `linux-x64.tar.gz` da [0.6.0](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/tag/v0.6.0) e extraia por cima da pasta antiga.

## English

**Unofficial PC port project for the Xenoblade series.**

I started this project just for Xenoblade 2 because I wanted to play it on PC with clean visuals and a smooth framerate. Over time it grew into the whole trilogy: with 0.7.0, all three games run from a single launcher.

| Game | Status |
|---|---|
| **Xenoblade Chronicles 2** & *Torna* | Playable |
| **Xenoblade Chronicles 3** & *Future Redeemed* | Playable |
| **Xenoblade Chronicles: Definitive Edition** & *Future Connected* | Playable on Windows (new in 0.7.0) |

These ports target the Switch 2 editions (version 2.0.0 for the first game). **No game files are included:** you need to provide your own `.nup` dump.

- **Windows 10 / 11.**
- **Linux:** Xenoblade 2 and 3, on current distros (Ubuntu 24.04, Fedora 40, Arch and similar). It stays on 0.6.0 for now, and the first game doesn't run there yet. I could only test it in a virtual machine without a real GPU, so let me know how it runs on yours.
- **GPU:** NVIDIA, AMD, and Intel. DLSS on RTX cards and FSR 4 on Radeon RX 6000, 7000 and 9000, each downloaded from NVIDIA's or AMD's official GitHub if you want it. Everything else uses FSR 3.1. I do almost all of my testing on NVIDIA, so if you're on AMD or Intel, [let me know](https://github.com/nyx2sw/XenobladeTrilogyRE/issues) how it runs.
- **CPU:** Intel or AMD with AVX2 (roughly 2013 or newer).

**How to play:** download `win-x64.zip` from the [latest release](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/latest) (on Linux, `linux-x64.tar.gz` from [0.6.0](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/tag/v0.6.0)), extract it, run `Xenoblade2Launcher`, and pick a game. The setup wizard will ask for your `.nup` file and handle the rest (and if you close it halfway through, it picks up where it left off). Make sure you have around 45 GB free per game (30 GB for the first one).

The first time you open a game, the launcher prepares its effects for your graphics card. It takes a few minutes and keeps the game from stuttering while you play. If you'd rather not wait, there's a **Play without waiting** button. You can also add all three games to your Steam library or desktop from each game's **Settings**.

**Updating from an older version?** Just open your existing launcher. It will detect the update and install it automatically while keeping your saves, settings, and games untouched. The notice is at the top of the first screen. Up to 0.7.0, it only showed up after opening Xenoblade 2. If you're coming from a version older than 0.6.0, go to **Settings › System** afterward and click **Compile again** to get the performance improvements in Xenoblade 2. On Linux, the 0.2.8 launcher shipped with a bug and can't update itself, so extract the 0.6.0 `linux-x64.tar.gz` over your old folder.

The launcher UI supports English, Portuguese, Spanish, French, German, Italian, and Japanese. All three games also include an optional Brazilian Portuguese translation, alongside their original languages.

## Créditos / Credits

Projeto pessoal de fã, sem fins comerciais e sem vínculo com a Nintendo ou a Monolith Soft. Todos os jogos e marcas pertencem a elas. / Non-commercial solo fan project, not affiliated with Nintendo or Monolith Soft. All games and trademarks belong to their respective owners.

O motor é baseado em uma versão modificada do [ScarletNX](https://github.com/scarletnx/ScarletNX), que deriva do **SwitchRecomp by MZ Labs**. / The engine is based on a modified [ScarletNX](https://github.com/scarletnx/ScarletNX), derived from **SwitchRecomp by MZ Labs**.

Licenças / Licenses: [GPL 3.0](LICENSE) · [Apache 2.0](LICENSE.apache) · [NOTICE](NOTICE) · [Como compilar / Building](BUILDING.md)
