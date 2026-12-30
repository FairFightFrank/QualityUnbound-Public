# Outpost stock checks

Use the .NET 8 SDK, Barotrauma for Windows, Home & Harbor and LuaCsForBarotrauma in the same Steam library. Set `BAROTRAUMA_STEAMAPPS` to the library's steamapps folder. Build the mod DLLs first. The project reads `bin/Client` and `bin/Server` from QualityUnbound-Public and its sibling SkillsUnbound-Public. Override `-p:QualityRoot` or `-p:SkillsRoot` when the checkouts live elsewhere.

Run these commands from the Quality Unbound repository root. Each example uses a separate output folder to keep the other mod out of solo tests. The `dotnet` host must have the .NET 8 runtime. No packages are downloaded. The test reads installed game files and uses synthetic stock XML. It never opens campaign saves.

## Client

```powershell
dotnet build tools/OutpostStockChecks -c Release -p:Side=Client -p:OnlyMod=QualityUnbound --artifacts-path .work/stock-checks/Client/QualityUnbound
dotnet .work/stock-checks/Client/QualityUnbound/bin/OutpostStockChecks/release/OutpostStockChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/DLC/Home & Harbor/Content" QualityUnbound

dotnet build tools/OutpostStockChecks -c Release -p:Side=Client -p:OnlyMod=SkillsUnbound --artifacts-path .work/stock-checks/Client/SkillsUnbound
dotnet .work/stock-checks/Client/SkillsUnbound/bin/OutpostStockChecks/release/OutpostStockChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/DLC/Home & Harbor/Content" SkillsUnbound

dotnet build tools/OutpostStockChecks -c Release -p:Side=Client --artifacts-path .work/stock-checks/Client/Both
dotnet .work/stock-checks/Client/Both/bin/OutpostStockChecks/release/OutpostStockChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/DLC/Home & Harbor/Content" QualityUnbound SkillsUnbound
dotnet .work/stock-checks/Client/Both/bin/OutpostStockChecks/release/OutpostStockChecks.dll "$env:BAROTRAUMA_STEAMAPPS/common/Barotrauma/DLC/Home & Harbor/Content" SkillsUnbound QualityUnbound
```

## Dedicated server

Repeat the client commands with `Server` in place of `Client` in each build property and output path. Four fresh processes per side should report PASS. Each process checks the mod assemblies on disk, the loaded assemblies and the owner of every stock hook.

## Coverage

The test runs the real mod installers for stock and the optional Quality Unbound food adapter. It uses the original DLC definitions, skill formulas, target calculations, inventory recount and save writer. The room fixture puts a bounded number of item objects in the DLC's overflow list. The full stock exists only as quantities. Fixtures supply the fields normally populated by the campaign loader, call the reserve load hook and drive the batch and visit helpers directly. The suite verifies registration on the native tick and entry methods. An in-game test is still needed for full campaign loading, world spawning and network replication.
