param(
 [ValidateSet('Client','Server')][string]$Target='Server',
 [string]$GamePath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'common\Barotrauma'),
 [string]$LuaCsPath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'workshop\content\602960\2559634234'),
 [string]$BuildRoot=(Join-Path $PSScriptRoot '..\.work\build')
)
$ErrorActionPreference='Stop'
$env:QU_TEST_PACKAGE=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$env:QU_TEST_GAME=(Resolve-Path -LiteralPath $GamePath).Path
$main=if($Target -eq 'Client'){'Barotrauma.dll'}else{'DedicatedServer.dll'}
foreach($binary in @($main,'BarotraumaCore.dll','Farseer.NetStandard.dll','XNATypes.dll','0Harmony.dll')){
 [void][Reflection.Assembly]::LoadFrom((Join-Path $GamePath $binary))
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $LuaCsPath ('Windows\'+$Target+'\MoonSharp.Interpreter.dll')))
[void][Reflection.Assembly]::LoadFrom((Join-Path $LuaCsPath ('Windows\'+$Target+'\LuaCsForBarotraumaPlugin'+$Target+'.dll')))
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $BuildRoot ($Target+'\InternalsAwareAssembly.dll')))
$reportPath=Join-Path $PSScriptRoot ('..\.work\native-'+$Target.ToLowerInvariant()+'.json')
try{$checks=$assembly.GetType('NativeTests',$true).GetMethod('Run').Invoke($null,@())}
catch {
 $exception=$_.Exception
 while($exception.InnerException){$exception=$exception.InnerException}
 [ordered]@{result='FAIL';target=$Target;error=$exception.ToString()}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $reportPath -Encoding utf8
 Write-Output $exception.ToString()
 $completed=$assembly.GetType('NativeTests').GetField('Results',[Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
 $completed | Select-Object -Last 6 | Write-Output
 exit 1
}
$report=[ordered]@{result='PASS';target=$Target;kind='Installed game assemblies with synthetic fixtures; not a launched gameplay or multiplayer session';gameVersion=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $GamePath $main)).Version.ToString();checks=$checks}
$report|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $reportPath -Encoding utf8
Write-Output ($Target+': '+$checks.Count+' checks passed. '+$reportPath)
