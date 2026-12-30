param([string]$SteamApps=($env:BAROTRAUMA_STEAMAPPS ?? (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Steam\steamapps')))
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$folder=Join-Path $root ('.work\sync-tests\'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($folder)
$jobs=@()
try {
    foreach($side in 'Client','Server'){
        $jobs+=Start-Job -WorkingDirectory $root -ArgumentList $side,$root,$folder,$SteamApps -ScriptBlock {
            param($side,$root,$folder,$steam)
            $ErrorActionPreference='Stop'
            $game=Join-Path $steam 'common\Barotrauma'
            $lua=Join-Path $steam "workshop\content\602960\2559634234\Windows\$side"
            $main=if($side -eq 'Client'){'Barotrauma.dll'}else{'DedicatedServer.dll'}
            foreach($file in $main,'BarotraumaCore.dll','Farseer.NetStandard.dll','XNATypes.dll','0Harmony.dll','MonoMod.Utils.dll'){
                [void][Reflection.Assembly]::LoadFrom((Join-Path $game $file))
            }
            foreach($file in 'MoonSharp.Interpreter.dll',"LuaCsForBarotraumaPlugin$side.dll"){
                [void][Reflection.Assembly]::LoadFrom((Join-Path $lua $file))
            }
            $dll=[Reflection.Assembly]::LoadFrom("$root\bin\$side\QualityUnbound.dll")
            $fixture=[Reflection.Assembly]::LoadFrom("$root\.work\build\$side\InternalsAwareAssembly.dll")
            $report="$folder\$side.json"
            try {
                $checks=$fixture.GetType('NativeTests').GetMethod('RunSync').Invoke($null,@($dll,[string]$root,[string]$folder))
                $checks | ConvertTo-Json | Set-Content -LiteralPath $report
                "$side passed $($checks.Count) checks"
            } catch {
                $problem=$_.Exception.GetBaseException().ToString()
                $problem | Set-Content -LiteralPath "$folder\$side-error.txt"
                throw $problem
            }
        }
    }
    # Allow slow machines to finish the real 30-second peer timeout and repeated updates.
    $null=Wait-Job -Job $jobs -Timeout 150
    foreach($job in $jobs){Receive-Job -Job $job -ErrorAction Continue}
    if(@($jobs | Where-Object State -ne 'Completed').Count){throw "Two-process sync test failed. See $folder"}
    "Both shipped DLLs passed using native game messages and a simulated transport. Reports in $folder"
} finally {
    $jobs | Remove-Job -Force
}
