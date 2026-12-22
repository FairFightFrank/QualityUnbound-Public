param(
 [ValidateSet('Client','Server')][string]$Target='Client',
 [string]$GamePath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'common\Barotrauma'),
 [string]$LuaCsPath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'workshop\content\602960\2559634234'),
 [string]$BuildRoot=(Join-Path $PSScriptRoot '..\.work\build')
)
$ErrorActionPreference='Stop'
$main=if($Target -eq 'Client'){'Barotrauma.dll'}else{'DedicatedServer.dll'}
foreach($binary in @($main,'BarotraumaCore.dll','Farseer.NetStandard.dll','XNATypes.dll','0Harmony.dll','MonoMod.Utils.dll')){
 [void][Reflection.Assembly]::LoadFrom((Join-Path $GamePath $binary))
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $LuaCsPath ('Windows\'+$Target+'\MoonSharp.Interpreter.dll')))
[void][Reflection.Assembly]::LoadFrom((Join-Path $LuaCsPath ('Windows\'+$Target+'\LuaCsForBarotraumaPlugin'+$Target+'.dll')))
$production=[Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot ('..\bin\'+$Target+'\QualityUnbound.dll')))
$fixtures=[Reflection.Assembly]::LoadFrom((Join-Path $BuildRoot ($Target+'\InternalsAwareAssembly.dll')))
$flags=[Reflection.BindingFlags]'Static,Public,NonPublic'
$plugin=$production.GetType('QualityUnbound.QualityPlugin',$true)
$settings=[Activator]::CreateInstance($production.GetType('QualityUnbound.Settings',$true))
$plugin.GetField('Config',$flags).SetValue($null,$settings)
$harmony=[HarmonyLib.Harmony]::new('qualityunbound.production.probe')
try {
 # Exercise native consumers before hooks, as in a running game with late plugin loading.
 [void]$fixtures.GetType('PowerTests').GetMethod('WarmMachineryConsumers').Invoke($null,@())
 # Only the fixture constructor is borrowed; all patches and rules run from the shipped DLL.
 [void]$plugin.GetMethod('Install',$flags).Invoke($null,@($harmony))
 $plugin.GetField('Active',$flags).SetValue($null,$true)
 $item=$fixtures.GetType('NativeTests').GetMethod('Item',$flags).Invoke($null,@('<Item identifier="qu_production_tool" tags="tool"><RepairTool/><Quality><QualityStat stattype="RepairSpeed" value="0.1"/></Quality></Item>'))
 $item.Quality=100
 $modifier=$item.GetQualityModifier([Barotrauma.Items.Components.Quality+StatType]::RepairSpeed)
 if([Math]::Abs($modifier-10) -gt .001){throw ('Packaged Q100 native effect failed: '+$modifier)}
 $settings.Mode='Capped';$settings.MaximumQuality=7
 $capped=$item.GetQualityModifier([Barotrauma.Items.Components.Quality+StatType]::RepairSpeed)
 if([Math]::Abs($capped-.7) -gt .001){throw ('Packaged Q7 native effect failed: '+$capped)}
 $settings.Mode='Unlimited'
 $factory=$fixtures.GetType('NativeTests').GetMethod('Item',$flags)
 $round=$factory.Invoke($null,@('<Item identifier="qu_production_round"><Projectile/></Item>'))
 $box=$factory.Invoke($null,@('<Item identifier="qu_production_box" tags="ammobox"><ItemContainer/></Item>'))
 $box.Quality=100
 $attack=[Barotrauma.Attack]::new(0,0,0,0,100,0)
 $ammo=$production.GetType('QualityUnbound.AmmoEffects',$true)
 [void]$ammo.GetMethod('Snapshot',$flags).Invoke($null,@($attack,$round,$box))
 $damage=$attack.GetItemDamage(1)
 $blast=$ammo.GetMethod('BlastFactor',$flags).Invoke($null,@($round))
 $box.Quality=0
 $frozen=$ammo.GetMethod('BlastFactor',$flags).Invoke($null,@($round))
 if([Math]::Abs($damage-600) -gt .001 -or [Math]::Abs($blast-6) -gt .001 -or [Math]::Abs($frozen-6) -gt .001){throw 'Packaged ammunition effects or launch snapshot failed.'}
 $powerChecks=$fixtures.GetType('PowerTests',$true).GetMethod('Run').Invoke($null,@($production))
 $genericChecks=$fixtures.GetType('GenericHookTests',$true).GetMethod('Run').Invoke($null,@($production))
 $kitChecks=$fixtures.GetType('UpgradeKitTests',$true).GetMethod('Run').Invoke($null,@($production,[string](Split-Path -Parent $PSScriptRoot)))
 [ordered]@{result='PASS';target=$Target;assembly=$production.GetName().Name;kind='Shipped DLL hooks actual native methods using synthetic item fixtures';unlimitedQ100RepairModifier=$modifier;cappedQ7RepairModifier=$capped;ammoQ100NativeItemDamage=$damage;ammoQ100BlastFactor=$blast;blastFactorAfterSourceGradeChange=$frozen;powerChecks=$powerChecks;genericChecks=$genericChecks;kitChecks=$kitChecks} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $PSScriptRoot ('..\.work\production-'+$Target.ToLowerInvariant()+'.json')) -Encoding utf8
 Write-Output "$Target shipped DLL: native repair, capped effects, Q100 ammunition damage and blast snapshot passed; $($powerChecks.Count) power, $($genericChecks.Count) generic hook and $($kitChecks.Count) upgrade kit regression checks passed."
} finally {
 $plugin.GetField('Active',$flags).SetValue($null,$false)
 $harmony.UnpatchSelf()
}
