# Building from Source

Since v0.7.0 there are two runtime binaries, each with the recompiler inside: `runtime/xenoblade2.exe` runs Xenoblade Chronicles 2 and 3, and `xenoblade1.exe` runs the first game. The launcher carries the second one and unpacks it into `runtime/xc1/`. Full source, build scripts and flags for both are in `XC2Recomp-v0.7.1-sources.tar.gz`, under `engine/` and `engine-xc1/`. The Linux package is still the one from v0.6.0, with its own sources in that release.

The Brazilian Portuguese files (`xc3-ptbr.bin`, `xc3-ptbr-jp.bin` and `xc1-ptbr.bin`) and the first game's engine are not committed to this repo. They come in the same sources tarball and in the release; without them, the launcher still builds and runs, but it won't offer that translation or the first game.

Note for packaging: each GitHub release must have only one `.zip` asset, since launchers up to v0.2.8 auto-update from the first `.zip` they find.

## Prerequisites (Windows x64)

- **.NET 10 SDK** (for `Xenoblade2Launcher.exe` and `XC2.Core.Tests`)
- **Node.js** (used by `launcher/build.ps1` for `node --check` on `ui/app.js`)
- **Clang / llvm-mingw** (`clang`, `llvm-strip`) + **CMake >= 3.25** + **Ninja** (for the ScarletNX runtime fork and native C extensions)
- **Python 3.10+** (for `tools/audit_public_repo.py` and optional `tools/build_shader_catalog.py`)

---

## 1. Build the Runtime (`ScarletNX`, branch `xc2-sw2-native`)

Clone the companion runtime repository (`xc2-sw2-native` branch) alongside this repository, e.g. `../ScarletNX`, and build with Clang + Ninja (universal `x86-64-v3` target):

```powershell
cmake -S ../ScarletNX -B ../snx_build -G Ninja `
  -DCMAKE_BUILD_TYPE=Release `
  -DCMAKE_C_COMPILER=clang `
  -DCMAKE_CXX_COMPILER=clang++ `
  -DCMAKE_C_FLAGS="-O3 -march=x86-64-v3 -flto=thin -ffile-prefix-map=$PWD=/src" `
  -DCMAKE_CXX_FLAGS="-O3 -march=x86-64-v3 -flto=thin -ffile-prefix-map=$PWD=/src" `
  -DSNX_UPSCALE_FSR3=ON -DSNX_DEPLOY=OFF

cmake --build ../snx_build --target scarletnx -j
ctest --test-dir ../snx_build -R "shader_direct|state_decode|hactool" --output-on-failure
```

*(Note: Strip debug symbols at link time with `-Wl,-S` or `-DCMAKE_BUILD_TYPE=Release` instead of running `llvm-strip` post-link — post-link `llvm-strip` on unsigned Windows PE executables can trigger Windows Defender heuristic false positives.)*

---

## 2. Build the Native Extensions (`native_ui.dll` & `presence.dll`)

Pass the path to your ScarletNX checkout (for `src/nx/runtime/native_ui.h`):

```powershell
./extensions/native_ui/build.ps1 -SnxRoot ../ScarletNX
./extensions/presence/build.ps1  -SnxRoot ../ScarletNX
```

Both scripts compile with `-Wall -Wextra -Werror -O2 -ffile-prefix-map`, strip debug symbols, and run their C unit test suites (`test_model.exe`, `model_test.exe`).

---

## 3. Build & Test the Launcher

```powershell
./launcher/build.ps1
```

This checks `launcher/ui/app.js` syntax, runs `XC2.Core.Tests`, and publishes a self-contained single-file `Xenoblade2Launcher.exe` (with `<Deterministic>true</Deterministic>` and `<PathMap>` enabled so no local workspace paths are embedded).

---

## 4. Assemble a Portable Release Archive

```powershell
./tools/build_release.ps1 -SnxBuildDir ../snx_build -SnxRoot ../ScarletNX -OutDir release/XC2-PC-Edition
```

This creates a clean, stripped, privacy-verified portable folder (`Xenoblade2Launcher.exe` + `runtime/`) ready to zip for GitHub Releases, containing **zero copyrighted game data**.

---

## Linux

One source tree serves both systems. On Ubuntu 24.04 with .NET 10, Node.js, Clang/LLVM 23 and `patchelf`:

1. Build the engine from the `engine/` folder of the sources file: `cmake --preset default` with `-DCMAKE_C_FLAGS=-march=x86-64-v3`, target `scarletnx`.
2. Run `tools/linux/build.sh` from the root of this repository. The variables it needs are listed at its top.

The window is Electron (`launcher/linux-host/`); everything else is the same program as on Windows.

---

## 5. Run the Pre-Push Privacy & Copyright Audit

Before committing or pushing to a public repository, always run:

```powershell
python tools/audit_public_repo.py
```

The script fails non-zero if any game assets, saves, ROMs, `.nup` files, debug `.pdb`s, large binaries, personal paths/usernames, or missing attribution notices are detected.
