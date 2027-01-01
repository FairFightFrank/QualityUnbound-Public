# Building and testing

## Requirements

Use Windows, PowerShell 7.6 on .NET 10, and the .NET 8 SDK. The compiler comes from the SDK. The tests load Barotrauma's assemblies into PowerShell. Install Barotrauma and LuaCsForBarotrauma in the same Steam library.

The release manifest targets Barotrauma 1.15.41.0. The automated checks also passed with Barotrauma 1.15.41.0, LuaCs 1.0.125 and SDK 8.0.428. Game and dependency updates may change the available methods or build output.

## Run the checks

Open PowerShell at the repository root. Set `BAROTRAUMA_STEAMAPPS` to the library's `steamapps` folder if you use a custom Steam library. For a portable SDK, set `DOTNET_ROOT` to its installation directory and place that directory first on `PATH`.

```powershell
pwsh -NoProfile -File tools/verify.ps1
```

The script compiles the test assemblies and runs client and server checks against the installed game. It then compiles both release assemblies and runs a second set of tests against those DLLs. Reports and test fixtures go under `.work/`. Production DLLs go under `bin/Client/` and `bin/Server/`.

The verification script also runs `tools/test-sync.ps1`. Two processes load the client and dedicated server builds and exchange game messages using files in `.work/sync-tests/`. Allow about a minute for the real-time checks. They cover console permissions, a 1,495-item round, crafted and upgraded equipment, medicine, poison, server control of explosion radius, reconnects and server timeouts. The connection is simulated.

These tests exercise game methods with synthetic fixtures. A connected multiplayer test still needs a host and at least one other player. Check that item grades, machinery upgrades and timed effects agree on both machines after a handoff and a reconnect.

## Turret and outpost checks

The main suite includes high-skill turret tests. To cover both load orders, first build [Skills Unbound](https://github.com/FairFightFrank/SkillsUnbound-Public) and pass its checkout using the -SkillsRoot parameter of tools/verify.ps1. The [outpost suite](tools/OutpostStockChecks/README.md) uses Home & Harbor and runs separately.

## Skill progression compatibility checks

With Quality Unbound alone, the checks cover the usual skill cap, native talent exceptions and existing high-level saves. With Skills Unbound, they cover both load orders, fractional XP carried over from older saves, and progression after unloading Skills Unbound.

Use .NET 8 with `BAROTRAUMA_STEAMAPPS` set to the Steam library's steamapps folder. Build the Quality Unbound DLLs first. For paired tests, build Skills Unbound in the sibling SkillsUnbound-Public checkout or pass `-p:SkillsRoot=...` to the paired build. No DLC or campaign save is required.

Run from the Quality Unbound root. Separate output directories keep Skills Unbound out of the standalone process. Repeat with `Server` in place of `Client` in every build property and path.

```powershell
dotnet build tools/SkillGainChecks -c Release -p:Side=Client --artifacts-path .work/skill-checks/Client/Solo
dotnet .work/skill-checks/Client/Solo/bin/SkillGainChecks/release/SkillGainChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/Content/SkillSettings.xml" Solo

dotnet build tools/SkillGainChecks -c Release -p:Side=Client -p:WithSkills=true --artifacts-path .work/skill-checks/Client/Both
dotnet .work/skill-checks/Client/Both/bin/SkillGainChecks/release/SkillGainChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/Content/SkillSettings.xml" QualityFirst
dotnet .work/skill-checks/Client/Both/bin/SkillGainChecks/release/SkillGainChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/Content/SkillSettings.xml" SkillsFirst
```

## Create the playable package

```powershell
pwsh -NoProfile -File tools/package.ps1
```

This rebuilds the production DLLs and creates `artifacts/QualityUnbound-0.3.0.zip`. For another build, pass a fresh output directory with `-OutputRoot`. The archive contains only the runtime XML files, the two DLLs and the license.

To test locally, close the game and extract the package into a separate test installation's `LocalMods` folder. Check that `LocalMods/QualityUnbound/filelist.xml` exists. Keep an existing publishing folder and its Workshop ID separate. Enable just one copy of Quality Unbound alongside LuaCs.

The source archive requires compilation. The package script does not publish to Steam or change an existing installation.
