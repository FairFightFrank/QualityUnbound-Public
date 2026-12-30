[CmdletBinding()]
param([string]$SteamApps = ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')),
      [string]$SkillsRoot)
$ErrorActionPreference = 'Stop'
if ([Environment]::Version.Major -ne 10) { throw 'Use PowerShell 7.6 (.NET 10) to run the native tests.' }
$env:BAROTRAUMA_STEAMAPPS = (Resolve-Path -LiteralPath $SteamApps).Path
$game = Join-Path $env:BAROTRAUMA_STEAMAPPS 'common\Barotrauma'
$lua = Join-Path $env:BAROTRAUMA_STEAMAPPS 'workshop\content\602960\2559634234'
foreach ($path in "$game\Barotrauma.dll","$game\DedicatedServer.dll","$lua\Content\Publicized\Windows\Barotrauma.dll","$lua\Content\Publicized\Windows\DedicatedServer.dll") {
    if (!(Test-Path -LiteralPath $path)) { throw "Missing dependency $path" }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:COMPlus_JitNoInline = $null
$env:COMPlus_TieredCompilation = '0'
Write-Host "Game $((Get-Item "$game\Barotrauma.dll").VersionInfo.FileVersion), LuaCs $(([xml](Get-Content "$lua\filelist.xml" -Raw)).contentpackage.modversion), PowerShell $($PSVersionTable.PSVersion)"
dotnet --list-sdks
function Invoke-ModCheck {
    param([string]$ScriptName)
    & "$PSHOME\pwsh.exe" -NoProfile -File "$PSScriptRoot\$ScriptName.ps1" @args
    if ($LASTEXITCODE) { throw "$ScriptName $args failed ($LASTEXITCODE)" }
}
Invoke-ModCheck build -WithTests
foreach ($target in 'Client','Server') {
    Invoke-ModCheck test -Target $target
}
Invoke-ModCheck build -Package
foreach ($target in 'Client','Server') {
    Invoke-ModCheck test-production -Target $target
    Invoke-ModCheck test-turret-aim -Target $target
    if ($SkillsRoot) {
        foreach ($order in 'Skills','QualityFirst','SkillsFirst') {
            Invoke-ModCheck test-turret-aim -Target $target -SkillsRoot $SkillsRoot -Order $order
        }
    }
}
Invoke-ModCheck test-sync
