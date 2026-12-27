# Xenoblade PC Edition

**Port não oficial de Xenoblade para PC.** &nbsp;·&nbsp; [English](#english)

Esse projeto começou só com o Xenoblade 2, porque eu queria jogar o game no PC rodando liso e com imagem nítida. Acabei expandindo a ideia pra trilogia toda: agora é um launcher só reunindo os três jogos na mesma tela.

## Como está cada jogo

| Jogo | Situação |
|---|---|
| **Xenoblade Chronicles 2** e *Torna* | Jogável, com tradução PT-BR |
| **Xenoblade Chronicles 3** e *Futuro Redimido* | Jogável, com tradução PT-BR (novidade da 0.6.0) |
| **Xenoblade Chronicles: Definitive Edition** | Já aparece no launcher, mas ainda não fiz o port |

O projeto usa as edições de Switch 2 dos jogos. **Os jogos não vêm inclusos aqui:** você precisa usar a sua própria cópia (`.nup`).

## Onde roda

- **Windows 10 e 11.**
- **Linux:** os dois jogos e o launcher novo, em distros atuais (Ubuntu 24.04, Fedora 40, Arch e parecidas). Só consegui testar numa máquina virtual, sem placa de vídeo de verdade, então me conta como rodou aí.
- **GPU:** NVIDIA, AMD e Intel.
- **CPU:** Intel ou AMD com AVX2 (basicamente de 2013 pra cá).

Como eu testo quase tudo no meu PC com placa NVIDIA, se você rodar em AMD ou Intel e puder [abrir uma issue](https://github.com/nyx2sw/XenobladeTrilogyRE/issues) contando como ficou, ajuda demais.

## Desempenho

Foi onde gastei mais tempo mexendo. Os jogos originais foram feitos pra 30 ou 60 FPS, mas no PC dá pra ir bem além disso. No meu setup (Ryzen 7 5700X3D + RTX 5070) em 1440p, o Xenoblade 2 costuma passar de 120 FPS e o 3 fica entre 100 e 120 FPS em áreas abertas.

Se o seu PC for mais modesto, o launcher detecta a sua placa e já sugere uma configuração equilibrada. A ideia aqui é só melhorar nitidez e fluidez, mantendo o visual original dos jogos como eles são.

## Tradução em português

- **Xenoblade 2:** tradução completa para PT-BR, podendo escolher entre os nomes ocidentais (Pyra, Mythra) ou os originais em japonês (Homura, Hikari).
- **Xenoblade 3:** tradução completa da campanha e de *Futuro Redimido* (diálogos e menus), também com opção de nomes ocidentais (Teach, Juniper) ou japoneses (Shidou, Yuzuriha).
- Dá pra trocar os nomes ou voltar ao idioma original a qualquer momento. No 3, dá pra mudar isso inclusive dentro do jogo, em **Opções › PC**.
- A interface do launcher tem suporte a português, inglês, espanhol, francês, alemão, italiano e japonês.

## Como instalar e jogar

1. Baixe o `win-x64.zip` (Windows) ou o `linux-x64.tar.gz` (Linux) na [página de Releases](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/latest) e extraia em uma pasta. Reserve cerca de 45 GB livres para cada jogo que for instalar.
2. Abra o `Xenoblade2Launcher` e selecione o jogo.
3. O instalador vai pedir o arquivo `.nup` da sua cópia e cuida do resto em alguns minutos. Se precisar fechar no meio, ele retoma de onde parou quando você abrir de novo.

Na primeira vez, o Windows pode mostrar o aviso do SmartScreen porque o executável não tem assinatura digital.

## Já usa uma versão antiga?

**Não precisa baixar tudo de novo.** Basta abrir o launcher antigo que ele avisa da atualização e faz o update sozinho, mantendo seus saves, configurações e jogos intactos.

Depois de atualizar, entre em **Configurações › Sistema** e clique em **Compilar de novo**. Isso leva alguns minutos e ativa as melhorias de desempenho novas no Xenoblade 2.

**No Linux, só dessa vez, precisa ser na mão:** o launcher 0.2.8 de Linux saiu com um defeito e não consegue se atualizar. Baixe o `linux-x64.tar.gz` e extraia por cima da pasta antiga. Saves, configurações e jogos continuam lá, e daqui pra frente ele se atualiza sozinho.

## English

**Unofficial PC port project for the Xenoblade series.**

I started this project just for Xenoblade 2 because I wanted to play it on PC with clean visuals and a smooth framerate. Over time it grew into a unified launcher built for the whole trilogy.

| Game | Status |
|---|---|
| **Xenoblade Chronicles 2** & *Torna* | Playable |
| **Xenoblade Chronicles 3** & *Future Redeemed* | Playable (new in 0.6.0) |
| **Xenoblade Chronicles: Definitive Edition** | Listed in the launcher, port not started yet |

These ports target the Switch 2 editions. **No game files are included:** you need to provide your own `.nup` dump.

- **Windows 10 / 11.**
- **Linux:** both games and the new launcher, on current distros (Ubuntu 24.04, Fedora 40, Arch and similar). I could only test it in a virtual machine without a real GPU, so let me know how it runs on yours.
- **GPU:** NVIDIA, AMD, and Intel. I do almost all of my testing on NVIDIA, so if you're on AMD or Intel, [let me know](https://github.com/nyx2sw/XenobladeTrilogyRE/issues) how it runs.
- **CPU:** Intel or AMD with AVX2 (roughly 2013 or newer).

**How to play:** download `win-x64.zip` (Windows) or `linux-x64.tar.gz` (Linux) from the [latest release](https://github.com/nyx2sw/XenobladeTrilogyRE/releases/latest), extract it, run `Xenoblade2Launcher`, and pick a game. The setup wizard will ask for your `.nup` file and handle the rest (and if you close it halfway through, it picks up where it left off). Make sure you have around 45 GB free per game.

**Updating from an older version?** Just open your existing launcher. It will detect the update and install it automatically while keeping your saves, settings, and games untouched. After updating, go to **Settings › System** and click **Compile again** to enable the new performance improvements in Xenoblade 2. On Linux, just this once, update by hand: the 0.2.8 Linux launcher shipped with a bug and can't update itself, so extract `linux-x64.tar.gz` over your old folder. Saves, settings and games stay, and it updates itself from here on.

The launcher UI supports English, Portuguese, Spanish, French, German, Italian, and Japanese. Both games also include an optional Brazilian Portuguese translation (with either Western or Japanese names), alongside all of the games' original languages.

## Créditos / Credits

Projeto pessoal de fã, sem fins comerciais e sem vínculo com a Nintendo ou a Monolith Soft. Todos os jogos e marcas pertencem a elas. / Non-commercial solo fan project, not affiliated with Nintendo or Monolith Soft. All games and trademarks belong to their respective owners.

O motor é baseado em uma versão modificada do [ScarletNX](https://github.com/scarletnx/ScarletNX), que deriva do **SwitchRecomp by MZ Labs**. / The engine is based on a modified [ScarletNX](https://github.com/scarletnx/ScarletNX), derived from **SwitchRecomp by MZ Labs**.

Licenças / Licenses: [GPL 3.0](LICENSE) · [Apache 2.0](LICENSE.apache) · [NOTICE](NOTICE) · [Como compilar / Building](BUILDING.md)
