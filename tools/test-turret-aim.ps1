#requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('Client','Server')][string]$Target,
    [string]$SkillsRoot,
    [ValidateSet('Quality','Skills','QualityFirst','SkillsFirst')][string]$Order='Quality',
    [string]$SteamApps=$env:BAROTRAUMA_STEAMAPPS
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$game=Join-Path $SteamApps 'common/Barotrauma'
$lua=Join-Path $SteamApps "workshop/content/602960/2559634234/Windows/$Target"
$main=if ($Target -eq 'Client') {'Barotrauma.dll'} else {'DedicatedServer.dll'}
foreach ($file in $main,'BarotraumaCore.dll','Farseer.NetStandard.dll','XNATypes.dll','0Harmony.dll','MonoMod.Utils.dll'){
    [void][Reflection.Assembly]::LoadFrom("$game/$file")
}
foreach ($file in 'MoonSharp.Interpreter.dll',"LuaCsForBarotraumaPlugin$Target.dll"){
    [void][Reflection.Assembly]::LoadFrom("$lua/$file")
}
if ($Order -ne 'Quality' -and !$SkillsRoot) {throw 'Pass -SkillsRoot for Skills Unbound coverage.'}
if($SkillsRoot){$SkillsRoot=(Resolve-Path -LiteralPath $SkillsRoot).Path}
$quality="$root/bin/$Target/QualityUnbound.dll"
$skills="$SkillsRoot/bin/$Target/SkillsUnbound.dll"
$files=switch ($Order) {
    'Quality' {$quality}
    'Skills' {$skills}
    'QualityFirst' {$quality; $skills}
    'SkillsFirst' {$skills; $quality}
}
[Reflection.Assembly[]]$mods=foreach($file in $files){[Reflection.Assembly]::LoadFrom($file)}
$tests=[Reflection.Assembly]::LoadFrom("$root/.work/build/$Target/InternalsAwareAssembly.dll")
try {
    $tests.GetType('TurretTests').GetMethod('RunAim').Invoke($null,@([string]$game,$mods))
} catch {
    $err=$_.Exception
    while($err.InnerException){$err=$err.InnerException}
    throw $err.ToString()
}
