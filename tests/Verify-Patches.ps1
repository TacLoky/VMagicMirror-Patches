[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SourceAppDir,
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
$ui = "$config\VmmPatches.ConfigUi.dll"
$settings = "$temp\VmmPatches\vmm-patches.json"
$compiler = Get-Compiler
function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Hash([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash }
function Assert-Unpatched([string]$Directory, [string]$Flag) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = "$temp\Verify.exe"
    $info.Arguments = '"' + $Directory + '" ' + $Flag + ' --verify'
    $info.UseShellExecute = $false
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $message = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        Assert ($process.ExitCode -eq 1 -and $message -match 'Missing or incorrect patch' -and
            (Hash "$Directory\ConfigApp\VMagicMirrorConfig.dll") -eq $original[1]) "Unsafe verify-only behavior: $Flag"
    } finally { $process.Dispose() }
}
function Apply([string]$Selection, [int]$Delay = 8) {
    $extra = @()
    if ($CecilPath) { $extra = @('-CecilPath', $CecilPath) }
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$repo\scripts\Apply-Patches.ps1" `
        -AppDir $temp -Modules $Selection -IpcDelayMs $Delay @extra
    Assert ($LASTEXITCODE -eq 0) 'Apply failed'
}

function Test-Tab([string]$Mode) {
    # v5.3.0 dereferences a null device service even in design mode. Stub just
    # this view-model constructor in a throwaway assembly, never the window or its XAML.
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule($configDll)
    try {
        $vm = $module.GetType('Baku.VMagicMirrorConfig.ViewModel.HandTrackingViewModel')
        $ctor = $vm.Methods | Where-Object { $_.IsConstructor -and $_.Parameters.Count -eq 3 }
        $baseCall = $ctor.Body.Instructions | Where-Object { "$($_.Operand)" -like '*SettingViewModelBase::.ctor()' }
        $ctor.Body.GetILProcessor().InsertAfter($baseCall, [Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ret))
        $module.Write("$temp\VMagicMirrorConfig.dll")
    } finally { $module.Dispose() }
    Copy-Item -LiteralPath $configDll -Destination "$temp\before-probe.dll" -Force
    try {
        Copy-Item -LiteralPath "$temp\TabProbe.exe" -Destination $configDll -Force
        & "$config\VMagicMirrorConfig.exe" "$temp\VMagicMirrorConfig.dll" $settings $Mode | Out-Host
        if ($Mode -ne 'missing' -and (Test-Path "$config\ConfigTab.log")) { Get-Content "$config\ConfigTab.log" }
        Assert ($LASTEXITCODE -eq 0) 'STA tab probe failed'
    } finally {
        Copy-Item -LiteralPath "$temp\before-probe.dll" -Destination $configDll -Force
    }
}

$null = New-Item -ItemType Directory -Path "$temp\VMagicMirror_Data"
try {
    Copy-Item -LiteralPath "$SourceAppDir\VMagicMirror_Data\Managed" -Destination $managed -Recurse
    Copy-Item -LiteralPath "$SourceAppDir\ConfigApp" -Destination $config -Recurse
    foreach ($file in $runtime,$ui,"$appDll.vmm-patches.bak","$configDll.vmm-patches.bak") {
        Assert (!(Test-Path -LiteralPath $file)) 'Use an unpatched source without leftover backups.'
    }
    $original = @(Hash $appDll; Hash $configDll)
    # Confirm that verify-only rejects a pristine target without silently installing a patch.
    $cache = "$repo\.cache"
    $null = New-Item -ItemType Directory -Path $cache -Force
    Copy-Item -LiteralPath (Get-Cecil $CecilPath $cache) -Destination "$temp\Mono.Cecil.dll"
    $null = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$temp\Mono.Cecil.dll"))
    & $compiler /nologo "/out:$temp\Verify.exe" "/r:$temp\Mono.Cecil.dll" "$repo\src\VmmPatches.Patcher\Program.cs"
    Assert ($LASTEXITCODE -eq 0) 'Verifier compilation failed'
    Assert-Unpatched $temp '--config-exit-fix'
    Write-Output 'PASS verify-only rejects pristine IL without writing'
    Apply All
    Assert ((Hash "$appDll.vmm-patches.bak") -eq $original[0] -and
            (Hash "$configDll.vmm-patches.bak") -eq $original[1]) 'Backup mismatch'
    Assert ((Hash $appDll) -ne $original[0] -and (Hash $configDll) -ne $original[1]) 'Expected both targets to change'
    Write-Output 'PASS fresh install and backups'
    $json = (Get-Content -LiteralPath $settings -Raw).Replace('"logging": false','"logging": true')
    [IO.File]::WriteAllText($settings, $json)
    $files = @($appDll,$configDll,$runtime,$settings,"$appDll.vmm-patches.bak","$configDll.vmm-patches.bak",$ui)
    $hashes = @($files | ForEach-Object { Hash $_ })
    Apply All
    for ($i = 0; $i -lt $files.Count; $i++) {
        Assert ((Hash $files[$i]) -eq $hashes[$i]) "Second apply changed $($files[$i])"
    }
    Write-Output 'PASS idempotency: all seven hashes unchanged'
    $null = New-Item -ItemType Directory -Path "$temp\pristine\ConfigApp"
    Copy-Item $ui "$temp\pristine\ConfigApp"
    Copy-Item "$configDll.vmm-patches.bak" "$temp\pristine\ConfigApp\VMagicMirrorConfig.dll"
    Assert-Unpatched "$temp\pristine" '--config-tab'
    Write-Output 'PASS ConfigTab verify-only rejects unhooked MainWindow without writing'
    $refs = Get-UiReferences $config | ForEach-Object { "/r:$_" }
    & $compiler /nologo /noconfig /nostdlib+ /target:exe "/out:$temp\TabProbe.exe" @refs "$PSScriptRoot\TabProbe.cs"
    Assert ($LASTEXITCODE -eq 0) 'Tab probe compilation failed'
    Test-Tab all
    Move-Item -LiteralPath $ui -Destination "$temp\hidden.dll"
    try { Test-Tab missing }
    finally { Move-Item -LiteralPath "$temp\hidden.dll" -Destination $ui }
    Remove-Item -LiteralPath "$config\ConfigTab.log"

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
        [IO.File]::WriteAllText($settings, $json.Replace('"ipcDelay": { "enabled": true','"ipcDelay": { "enabled": false'))
        & "$config\VMagicMirrorConfig.exe" $managed "$repo\configs\bone-motion.example.json" disabled | Out-Host
        Assert ($LASTEXITCODE -eq 0) 'Disabled delay probe failed'
        [IO.File]::WriteAllText($settings, $json)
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
    Assert (!(Test-Path $ui)) 'UI cleanup mismatch'
    Apply ConfigTab
    Assert ((Hash $appDll) -eq $original[0] -and !(Test-Path $runtime)) 'UI-only touched Unity'
    Test-Tab alone
    & "$repo\scripts\Restore-Backup.ps1" -AppDir $temp
    Apply IpcDelay 6
    Assert ((Hash $configDll) -eq $original[1] -and !(Test-Path $ui) -and (Test-Path $runtime)) 'IPC-only dependencies'
    # Recreate the old literal-only layout, then migrate without reseeding user JSON.
    $reader = New-Object Mono.Cecil.ReaderParameters
    $reader.AssemblyResolver = New-Object Mono.Cecil.DefaultAssemblyResolver
    $reader.AssemblyResolver.AddSearchDirectory($managed)
    $legacy = [Mono.Cecil.ModuleDefinition]::ReadModule($appDll, $reader)
    try {
        $sites = @($legacy.GetTypes() | Where-Object { $_.Name -match '^<(RewindAsync|WaitReadReadyAsync)>' } |
            ForEach-Object { $_.Methods } | Where-Object { $_.Name -eq 'MoveNext' } |
            ForEach-Object {
                $method = $_
                $method.Body.Instructions | Where-Object { "$($_.Operand)" -match 'PatchConfig::PollDelay' } |
                    ForEach-Object { [pscustomobject]@{ Method = $method; Call = $_ } }
            })
        Assert ($sites.Count -eq 3) 'Expected three runtime polling hooks'
        foreach ($site in $sites) {
            Assert ($site.Call.Previous.Operand -eq 6) 'Installed IPC literal mismatch'
            $site.Method.Body.GetILProcessor().Remove($site.Call)
        }
        $legacy.Write("$temp\legacy.dll")
    } finally { $legacy.Dispose(); $reader.AssemblyResolver.Dispose() }
    Copy-Item "$temp\legacy.dll" $appDll -Force
    Remove-Item $runtime
    Apply IpcDelay 6
    Assert ((Test-Path $runtime) -and (Hash $appDll) -ne (Hash "$temp\legacy.dll")) 'IPC upgrade failed'
    Write-Output 'PASS constant-only IPC migration at 6 ms'
    & "$repo\scripts\Restore-Backup.ps1" -AppDir $temp
    Assert ((Hash $appDll) -eq $original[0] -and (Hash $configDll) -eq $original[1] -and
        !(Test-Path $runtime) -and !(Test-Path $ui) -and (Hash $settings) -eq $hashes[3]) 'Subset cleanup'
    Write-Output 'PASS independent ConfigTab and IPC install/restore'
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
    if (Test-Path -LiteralPath $temp) { throw 'Temporary directory remains' }
    Write-Output 'Temporary copy removed'
}
Write-Output 'ALL TESTS PASSED'
