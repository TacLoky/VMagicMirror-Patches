[CmdletBinding()]
param(
    [string]$SourceAppDir = 'D:\Program Files (x86)\VMagicMirror',
    [string]$CecilPath
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\Common.ps1"
$repo = Split-Path $PSScriptRoot -Parent
$temp = Join-Path ([IO.Path]::GetTempPath()) "vmm-test-$([guid]::NewGuid())"
$managed = "$temp\VMagicMirror_Data\Managed"
$config = "$temp\ConfigApp"
$appDll = "$managed\Assembly-CSharp.dll"
$configDll = "$config\VMagicMirrorConfig.dll"
$runtime = "$managed\VmmPatches.Runtime.dll"
$settings = "$temp\VmmPatches\vmm-patches.json"
$compiler = Get-Compiler
function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Hash([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash }
function Apply([string]$Selection, [int]$Delay = 8) {
    $extra = @()
    if ($CecilPath) { $extra = @('-CecilPath', $CecilPath) }
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$repo\scripts\Apply-Patches.ps1" `
        -AppDir $temp -Modules $Selection -IpcDelayMs $Delay @extra
    Assert ($LASTEXITCODE -eq 0) 'Apply failed'
}

$null = New-Item -ItemType Directory -Path "$temp\VMagicMirror_Data"
try {
    Copy-Item -LiteralPath "$SourceAppDir\VMagicMirror_Data\Managed" -Destination $managed -Recurse
    Copy-Item -LiteralPath "$SourceAppDir\ConfigApp" -Destination $config -Recurse
    foreach ($file in $runtime,"$appDll.vmm-patches.bak","$configDll.vmm-patches.bak") {
        Assert (!(Test-Path -LiteralPath $file)) 'Use an unpatched source without leftover backups.'
    }
    $original = @(Hash $appDll; Hash $configDll)
    # Confirm that verify-only rejects a pristine target without silently installing a patch.
    $cache = "$repo\.cache"
    $null = New-Item -ItemType Directory -Path $cache -Force
    Copy-Item -LiteralPath (Get-Cecil $CecilPath $cache) -Destination "$temp\Mono.Cecil.dll"
    & $compiler /nologo "/out:$temp\Verify.exe" "/r:$temp\Mono.Cecil.dll" "$repo\src\VmmPatches.Patcher\Program.cs"
    Assert ($LASTEXITCODE -eq 0) 'Verifier compilation failed'
    $unpatched = Start-Process -FilePath "$temp\Verify.exe" -ArgumentList ('"' + $temp + '" --config-exit-fix --verify') `
        -Wait -NoNewWindow -PassThru -RedirectStandardError "$temp\verify.err"
    Assert ($unpatched.ExitCode -eq 1 -and (Hash $configDll) -eq $original[1] -and
        (Get-Content -LiteralPath "$temp\verify.err" -Raw) -match 'Missing or incorrect patch') 'Unsafe verify-only behavior'
    Write-Output 'PASS verify-only rejects pristine IL without writing'
    Apply All
    Assert ((Hash "$appDll.vmm-patches.bak") -eq $original[0] -and
            (Hash "$configDll.vmm-patches.bak") -eq $original[1]) 'Backup mismatch'
    Assert ((Hash $appDll) -ne $original[0] -and (Hash $configDll) -ne $original[1]) 'Expected both targets to change'
    Write-Output 'PASS fresh install and backups'
    $json = (Get-Content -LiteralPath $settings -Raw).Replace('"logging": false','"logging": true')
    [IO.File]::WriteAllText($settings, $json)
    $files = @($appDll,$configDll,$runtime,$settings,"$appDll.vmm-patches.bak","$configDll.vmm-patches.bak")
    $hashes = @($files | ForEach-Object { Hash $_ })
    Apply All
    for ($i = 0; $i -lt $files.Count; $i++) {
        Assert ((Hash $files[$i]) -eq $hashes[$i]) "Second apply changed $($files[$i])"
    }
    Write-Output 'PASS idempotency: all six hashes unchanged'

    # Use the copy's self-contained apphost, never the installed executable.
    & $compiler /nologo /target:exe "/out:$temp\ConfigProbe.exe" "$PSScriptRoot\ConfigProbe.cs"
    Assert ($LASTEXITCODE -eq 0) 'Config probe compilation failed'
    Move-Item -LiteralPath $configDll -Destination "$temp\patched.dll"
    try {
        Copy-Item -LiteralPath "$temp\ConfigProbe.exe" -Destination $configDll
        foreach ($case in @(@("$configDll.vmm-patches.bak",23),@("$temp\patched.dll",0))) {
            $info = New-Object Diagnostics.ProcessStartInfo
            $info.FileName = "$config\VMagicMirrorConfig.exe"
            $info.WorkingDirectory = $config
            $info.Arguments = '"' + $case[0] + '"'
            $info.UseShellExecute = $false
            $info.RedirectStandardOutput = $true
            $info.RedirectStandardError = $true
            $process = [Diagnostics.Process]::Start($info)
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            if (!$process.WaitForExit(15000)) { $process.Kill(); $process.WaitForExit(); throw 'Config probe timed out' }
            $process.WaitForExit()
            $stdout.Result.Trim()
            if ($stderr.Result) { Write-Output $stderr.Result }
            Assert ($process.ExitCode -eq $case[1]) "Unexpected Config probe exit: $($process.ExitCode)"
            Write-Output "Config probe exit: $($process.ExitCode)"
            $process.Dispose()
        }
    } finally {
        Copy-Item -LiteralPath "$temp\patched.dll" -Destination $configDll -Force
    }
    Write-Output 'PASS cancellation baseline and patched async completion'

    & $compiler /nologo /noconfig /nostdlib+ /nowarn:1701 "/out:$temp\RuntimeProbe.exe" `
        "/r:$managed\mscorlib.dll" "/r:$managed\System.dll" "/r:$managed\System.Core.dll" `
        "/r:$managed\netstandard.dll" "/r:$managed\Newtonsoft.Json.dll" "/r:$managed\VRM10.dll" `
        "/r:$managed\UnityEngine.CoreModule.dll" "/r:$runtime" "$PSScriptRoot\RuntimeProbe.cs"
    Assert ($LASTEXITCODE -eq 0) 'Runtime probe compilation failed'
    try {
        Copy-Item -LiteralPath "$temp\RuntimeProbe.exe" -Destination $configDll -Force
        & "$config\VMagicMirrorConfig.exe" $managed "$repo\configs\bone-motion.example.json" | Out-Host
        Assert ($LASTEXITCODE -eq 0) 'Runtime probe failed'
    } finally {
        Copy-Item -LiteralPath "$temp\patched.dll" -Destination $configDll -Force
    }
    Apply IpcDelay 16
    $retuned = Hash $appDll
    Assert ($retuned -ne $hashes[0] -and (Hash $configDll) -eq $hashes[1]) 'IPC subset mismatch'
    Apply IpcDelay 16
    Assert ((Hash $appDll) -eq $retuned) 'Retuned IPC not idempotent'
    Write-Output 'PASS IPC subset and retuning'

    & "$repo\scripts\Restore-Backup.ps1" -AppDir $temp
    Assert ((Hash $appDll) -eq $original[0] -and (Hash $configDll) -eq $original[1]) 'Restore mismatch'
    Assert (!(Test-Path -LiteralPath $runtime) -and (Hash $settings) -eq $hashes[3]) 'Restore cleanup mismatch'
    Write-Output "PASS restored SHA-256: $original"
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
    if (Test-Path -LiteralPath $temp) { throw 'Temporary directory remains' }
    Write-Output 'Temporary copy removed'
}
Write-Output 'ALL TESTS PASSED'
