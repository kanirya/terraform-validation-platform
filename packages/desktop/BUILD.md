# Desktop Build Configuration

This document describes how to build the Tauri desktop application
(`Desktop_Crate`, crate name `tfvp-desktop`) and the configuration required to
build it when the workspace path contains spaces.

> **Build verification is environment-dependent.** A successful build depends on
> the local toolchain being installed and configured correctly (Rust MSVC
> toolchain, the Visual Studio C++ build tools, and WebView2). This document
> lists the prerequisites and the required configuration; it does **not**
> assert a guaranteed build on every machine. See
> [Prerequisites](#prerequisites) and [Verification](#verification).

## Paths with spaces (the `windres` problem)

The repository lives under a path that contains spaces, for example:

```
C:\Creative Work\TF AWS semulation\packages\desktop\src-tauri
```

Tauri generates a Windows resource file (application icon and version
information) that must be compiled during the build. The behaviour depends on
which Rust host toolchain is active:

- **GNU toolchain** (`*-pc-windows-gnu`): compiles the resource file with GNU
  `windres`. `windres` does **not** correctly handle build paths that contain
  spaces, so the build fails with an error while compiling the resource — even
  though nothing is wrong with the application code.
- **MSVC toolchain** (`*-pc-windows-msvc`): compiles the resource file with the
  Microsoft resource compiler (`rc.exe`), which handles spaces in paths
  correctly. The build proceeds normally.

### Fix: pin the MSVC toolchain

The crate pins the MSVC host toolchain via
[`src-tauri/rust-toolchain.toml`](src-tauri/rust-toolchain.toml):

```toml
[toolchain]
channel = "stable-x86_64-pc-windows-msvc"
```

Because `rust-toolchain.toml` lives next to `Cargo.toml`, `rustup`
automatically selects this toolchain for any Cargo/Tauri command run inside the
crate, regardless of the machine's global default toolchain. This avoids the
GNU `windres` path-with-spaces failure without moving the repository or
renaming directories.

No change to `build.rs` or `tauri.conf.json` is required for this fix:

- `build.rs` only calls `tauri_build::build()`; the toolchain choice (not the
  build script) determines whether `windres` or `rc.exe` is used.
- `tauri.conf.json` is toolchain-agnostic and needs no adjustment for the
  path-with-spaces issue.

## Prerequisites

On Windows, install the following before building:

1. **Rust with the MSVC toolchain** (installed via
   [rustup](https://rustup.rs/)):

   ```powershell
   rustup toolchain install stable-x86_64-pc-windows-msvc
   ```

   The pinned `rust-toolchain.toml` will trigger `rustup` to install/select
   this toolchain automatically on first build if it is missing.

2. **Microsoft Visual Studio C++ Build Tools** (provides the MSVC linker and
   `rc.exe`). Install "Desktop development with C++" from the Visual Studio
   Installer, or the standalone Build Tools for Visual Studio.

3. **WebView2 Runtime** — present by default on current Windows 10/11. Tauri's
   bundle is configured with `downloadBootstrapper` install mode
   (`tauri.conf.json`) for end users.

4. **Node.js dependencies** for the desktop package and the frontend (the Tauri
   `beforeBuildCommand` builds the frontend):

   ```powershell
   npm install            # in packages/desktop
   npm install            # in packages/frontend
   ```

## Building

From `packages/desktop`:

```powershell
# Development
npm run dev      # tauri dev

# Production bundle
npm run build    # tauri build
```

Run these commands from inside the crate/package directory so that
`rust-toolchain.toml` is picked up.

## Verification

Build verification is **environment-dependent** and is not asserted here as a
guaranteed outcome:

- Confirm the active toolchain resolves to MSVC inside the crate:

  ```powershell
  cd packages/desktop/src-tauri
  rustup show active-toolchain
  # expect: stable-x86_64-pc-windows-msvc (...)
  ```

- A full `npm run build` (`tauri build`) requires all prerequisites above and a
  working local toolchain. On a machine missing the Visual Studio C++ build
  tools or WebView2, the build may still fail for reasons unrelated to the
  path-with-spaces issue. Install the prerequisites and re-run to verify in
  your environment.

## Non-Windows platforms

The `windres` path-with-spaces issue is specific to the Windows GNU toolchain.
On macOS and Linux the standard Rust toolchain is used and the pinned
Windows-MSVC channel does not apply. Follow the standard Tauri prerequisites for
those platforms (Xcode command line tools on macOS; `webkit2gtk`/`gtk`
development packages on Linux, as reflected in the `linux.deb.depends` entry of
`tauri.conf.json`).
