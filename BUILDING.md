# Building and testing

## Requirements

Use Windows, PowerShell 7.6 on .NET 10, and the .NET 8 SDK. The compiler comes from the SDK. The tests load Barotrauma's assemblies into PowerShell. Install Barotrauma and LuaCsForBarotrauma in the same Steam library.

The release manifest targets Barotrauma 1.15.40.0. The automated checks also passed with Barotrauma 1.15.41.0, LuaCs 1.0.125 and SDK 8.0.428. Game and dependency updates may change the available methods or build output.

## Run the checks

Open PowerShell at the repository root. Set `BAROTRAUMA_STEAMAPPS` to the library's `steamapps` folder if you use a custom Steam library. For a portable SDK, set `DOTNET_ROOT` to its installation directory and place that directory first on `PATH`.

```powershell
pwsh -NoProfile -File tools/verify.ps1
```

The script compiles the test assemblies and runs client and server checks against the installed game. It then compiles both release assemblies and runs a second set of tests against those DLLs. Reports and test fixtures go under `.work/`. Production DLLs go under `bin/Client/` and `bin/Server/`.

The verification script also runs `tools/test-sync.ps1`. Two processes load the client and dedicated server builds and exchange game messages using files in `.work/sync-tests/`. The checks cover local console permissions, server confirmation, reconnects, timeouts and a Q100 tool bonus. This uses a simulated connection.

These tests exercise game methods with synthetic fixtures. A connected multiplayer test still needs a host and at least one other player. Check that item grades, machinery upgrades and timed effects agree on both machines after a handoff and a reconnect.

## Create the playable package

```powershell
pwsh -NoProfile -File tools/package.ps1
```

This rebuilds the production DLLs and creates `artifacts/QualityUnbound-0.2.29.zip`. For another build, pass a fresh output directory with `-OutputRoot`. The archive contains only the runtime XML files, the two DLLs and the license.

To test locally, close the game and extract the package into a separate test installation's `LocalMods` folder. Check that `LocalMods/QualityUnbound/filelist.xml` exists. Keep an existing publishing folder and its Workshop ID separate. Enable just one copy of Quality Unbound alongside LuaCs.

The source archive requires compilation. The package script does not publish to Steam or change an existing installation.
