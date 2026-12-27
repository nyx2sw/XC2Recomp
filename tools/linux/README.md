# Xenoblade PC Edition 0.6.0 para Linux

O Xenoblade 2 (com *Torna*) e o Xenoblade 3 (com *Futuro Redimido*) no Linux, com o launcher novo. Os jogos não vêm aqui: você usa a sua cópia.

## Abrir

1. Extraia o arquivo `.tar.gz` numa pasta sua, em um disco Linux (ext4, btrfs ou xfs). Deixe uns 45 GB livres para cada jogo.
2. Abra o `Xenoblade2Launcher`.
3. Escolha o jogo. O guia pede o seu arquivo `.nup` e faz o resto.

Pelo terminal:

```
tar xf XC2Recomp-v0.6.0-linux-x64.tar.gz
cd XC2Recomp-v0.6.0-linux-x64
./Xenoblade2Launcher
```

## O que precisa

- Processador Intel ou AMD de 2013 para cá, mais ou menos (com AVX2).
- Placa com driver Vulkan 1.3.
- Um sistema de mesa atual, com glibc @GLIBC@ ou mais nova (Ubuntu 24.04, Fedora 40, Arch e parecidos).

## Já usa a 0.2.8?

O launcher daquela versão tinha um defeito no Linux e não consegue se atualizar sozinho. Extraia este pacote por cima da pasta antiga e abra o `Xenoblade2Launcher`. Seus saves, configurações e jogos ficam. Depois, em **Configurações › Sistema**, clique em **Compilar de novo**. Daqui para frente ele se atualiza sozinho.

```
tar xf XC2Recomp-v0.6.0-linux-x64.tar.gz -C PASTA_ANTIGA --strip-components=1
```

---

# Xenoblade PC Edition 0.6.0 for Linux

Xenoblade 2 (with *Torna*) and Xenoblade 3 (with *Future Redeemed*) on Linux, with the new launcher. Bring your own games.

Extract the `.tar.gz` into a folder of yours on a Linux disk, open `Xenoblade2Launcher`, pick a game and give it your `.nup` file. Keep about 45 GB free for each game. You need a processor with AVX2, a Vulkan 1.3 driver and glibc @GLIBC@ or newer.

Coming from 0.2.8? That launcher had a fault on Linux and cannot update itself. Extract this package over the old folder (`tar xf XC2Recomp-v0.6.0-linux-x64.tar.gz -C OLD_FOLDER --strip-components=1`), open it, then press **Compile again** in **Settings › System**. Your saves, settings and games stay. From here on it updates by itself.
