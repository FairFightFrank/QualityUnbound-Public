param(
 [string]$GamePath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'common\Barotrauma'),
 [string]$LuaCsPath=(Join-Path ($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')) 'workshop\content\602960\2559634234'),
 [string]$BuildRoot=(Join-Path $PSScriptRoot '..\.work\build'),
 [switch]$WithTests,
 [switch]$Package
)
$ErrorActionPreference='Stop'
if($Package -and $WithTests){throw 'Test assemblies must not be packaged. Run the two builds separately.'}
$packageRoot=Split-Path -Parent $PSScriptRoot
$sdkRoot=Join-Path ($env:DOTNET_ROOT ?? (Join-Path $env:ProgramFiles 'dotnet')) 'sdk'
$sdkPath=(Get-ChildItem -LiteralPath $sdkRoot -Directory -Filter '8.0.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
if(!$sdkPath){throw 'Set DOTNET_ROOT to the directory containing the .NET 8 SDK.'}
$compiler=Join-Path $sdkPath 'Roslyn\bincore\csc.dll'
foreach($target in @('Client','Server')) {
 $destination=Join-Path $BuildRoot $target
 [void][IO.Directory]::CreateDirectory($destination)
 $gameAssembly=if($target -eq 'Client'){'Barotrauma.dll'}else{'DedicatedServer.dll'}
 $runtimeRoot=Join-Path $LuaCsPath ('Windows\'+$target)
 $references=@{}
 foreach($file in (Get-ChildItem -LiteralPath $GamePath -File -Filter '*.dll')){
  if($file.Name -in @('Barotrauma.dll','DedicatedServer.dll') -and $file.Name -ne $gameAssembly){continue}
  try{[void][Reflection.AssemblyName]::GetAssemblyName($file.FullName);$references[$file.Name]=$file.FullName}catch{}
 }
 foreach($file in (Get-ChildItem -LiteralPath $runtimeRoot -File -Filter '*.dll')){$references[$file.Name]=$file.FullName}
 $publicized=Join-Path $LuaCsPath ('Content\Publicized\Windows\'+$gameAssembly)
 if(!(Test-Path -LiteralPath $publicized)){throw "LuaCs publicized reference missing: $publicized"}
 $references[$gameAssembly]=$publicized
 $outputName=if($WithTests){'InternalsAwareAssembly.dll'}else{'QualityUnbound.dll'}
 $lines=@('/nologo','/target:library','/nostdlib+','/langversion:latest','/nullable:disable','/deterministic+',('/out:"'+(Join-Path $destination $outputName)+'"'))
 $lines+=('/define:'+$target.ToUpperInvariant())
 $lines+= $references.Values | Sort-Object | ForEach-Object {'/reference:"'+$_+'"'}
 $lines+= Get-ChildItem -LiteralPath (Join-Path $packageRoot 'CSharp') -Recurse -File -Filter '*.cs' | Where-Object {$_.FullName -notmatch ('[\\/]'+$(if($target -eq 'Client'){'Server'}else{'Client'})+'[\\/]')} | ForEach-Object {'"'+$_.FullName+'"'}
 if($WithTests){$lines+=Get-ChildItem -LiteralPath (Join-Path $packageRoot 'tests') -File -Filter '*.cs' | ForEach-Object {'"'+$_.FullName+'"'}}
 $response=Join-Path $destination 'compile.rsp'
 [IO.File]::WriteAllLines($response,$lines)
 & dotnet $compiler ('@'+$response)
 if($LASTEXITCODE -ne 0){throw "$target compilation failed"}
 if($Package){
  $binaryPath=Join-Path $packageRoot ('bin\'+$target)
  [void][IO.Directory]::CreateDirectory($binaryPath)
  Copy-Item -LiteralPath (Join-Path $destination $outputName) -Destination (Join-Path $binaryPath $outputName) -Force
 }
 Write-Output "$target compilation passed: $destination"
}
