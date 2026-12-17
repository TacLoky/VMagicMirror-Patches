[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDir,
    [string[]]$Modules = @('All'),
    [ValidateRange(1,16)][int]$IpcDelayMs = 8,
    [string]$CecilPath
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Common.ps1"
$layout = Get-AppLayout $AppDir
$repo = Split-Path $PSScriptRoot -Parent
$names = [ordered]@{
    BoneMotion = '--bone-motion'; WindFilter = '--wind-filter'
    JawResponse = '--jaw-response'; AntiAlias = '--anti-alias'
    IpcDelay = '--ipc-delay'; ConfigExitFix = '--config-exit-fix'
    ConfigTab = '--config-tab'
}
$chosen = @($Modules -split ',' | ForEach-Object { $_.Trim() } | Select-Object -Unique)
foreach ($name in $chosen) {
    if ($name -ne 'All' -and !$names.Contains($name)) { throw "Unknown module: $name" }
}
if ($chosen -contains 'All') { $chosen = @($names.Keys) }
if (!$chosen.Count) { throw 'Select at least one module.' }
$flags = @()
foreach ($name in $chosen) {
    $flags += $names[$name]
    if ($name -eq 'IpcDelay') { $flags += "$IpcDelayMs" }
}
$runtime = @($chosen | Where-Object { $_ -notin 'ConfigTab','ConfigExitFix' }).Count -gt 0
$ui = $chosen -contains 'ConfigTab'
$targets = @()
if ($runtime) { $targets += $layout.App }
if ($ui -or $chosen -contains 'ConfigExitFix') { $targets += $layout.Config }
$cache = "$repo\.cache"
$work = "$cache\$([guid]::NewGuid())"
$null = New-Item -ItemType Directory -Path $work -Force
try {
    $compiler = Get-Compiler
    $cecil = Get-Cecil $CecilPath $cache
    Copy-Item -LiteralPath $cecil -Destination "$work\Mono.Cecil.dll"
    $patcher = "$work\VmmPatches.Patcher.exe"
    & $compiler /nologo /optimize+ "/out:$patcher" "/r:$work\Mono.Cecil.dll" "$repo\src\VmmPatches.Patcher\Program.cs"
    if ($LASTEXITCODE) { throw 'Patcher compilation failed.' }

    $builds = @{}
    $previous = @{}
    $helpers = @()
    if ($runtime) { $helpers += $layout.Runtime }
    if ($ui) { $helpers += $layout.Ui }
    foreach ($destination in $helpers) {
        $name = [IO.Path]::GetFileNameWithoutExtension($destination)
        $sources = @(Get-ChildItem -LiteralPath "$repo\src\$name" -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
        if ($destination -eq $layout.Ui) {
            $refs = @(Get-UiReferences (Split-Path $layout.Config))
        } else {
            $refs = @('mscorlib','System','System.Core','netstandard','UnityEngine.CoreModule',
            'Unity.RenderPipelines.Core.Runtime','Unity.RenderPipelines.Universal.Runtime',
            'Unity.RenderPipelines.GPUDriven.Runtime','Unity.Mathematics','VRM10','UniGLTF',
            'Newtonsoft.Json','SpringBoneJobs','FastSpringBone10') | ForEach-Object { "$($layout.Managed)\$_.dll" }
        }
        # Framework csc generates a fresh MVID on every build. Reuse identical inputs.
        $inputHashes = (Get-FileHash -LiteralPath ($sources + $refs + $compiler)).Hash -join ''
        $key = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash(
            [Text.Encoding]::ASCII.GetBytes($inputHashes))).Replace('-','')
        $build = "$cache\$key\$name.dll"
        if (!(Test-Path -LiteralPath $build)) {
            $options = @($refs | ForEach-Object { "/r:$_" })
            & $compiler /nologo /noconfig /nostdlib+ /codepage:65001 /nowarn:1701 /optimize+ /target:library "/out:$work\$name.dll" @options @sources
            if ($LASTEXITCODE) { throw "$name compilation failed." }
            $null = New-Item -ItemType Directory -Path (Split-Path $build) -Force
            Move-Item -LiteralPath "$work\$name.dll" -Destination $build
        }
        $builds[$destination] = $build
        if (Test-Path -LiteralPath $destination) {
            $previous[$destination] = "$work\$name.old"
            Copy-Item -LiteralPath $destination -Destination $previous[$destination]
        }
    }

    # Keep the first originals for uninstall and a separate per-run snapshot for failure recovery.
    foreach ($file in $targets) {
        if (!(Test-Path -LiteralPath "$file.vmm-patches.bak")) {
            [IO.File]::Copy($file, "$file.vmm-patches.bak")
        }
        Copy-Item -LiteralPath $file -Destination $work
    }
    try {
        foreach ($file in $builds.Keys) {
            if (!$previous[$file] -or (Get-FileHash -LiteralPath $file).Hash -ne (Get-FileHash -LiteralPath $builds[$file]).Hash) {
                Copy-Item -LiteralPath $builds[$file] -Destination $file -Force
            }
        }
        & $patcher $layout.Root @flags
        if ($LASTEXITCODE) { throw 'Patch failed. Check the app version and selected modules.' }
        & $patcher $layout.Root @flags --verify
        if ($LASTEXITCODE) { throw 'IL verification failed.' }
        $settings = "$($layout.Settings)\vmm-patches.json"
        if (!(Test-Path -LiteralPath $settings)) {
            $null = New-Item -ItemType Directory -Path $layout.Settings -Force
            [IO.File]::Copy("$repo\configs\vmm-patches.example.json", $settings)
        }
    } catch {
        foreach ($file in $targets) {
            Copy-Item -LiteralPath "$work\$(Split-Path $file -Leaf)" -Destination $file -Force
        }
        foreach ($file in $builds.Keys) {
            if ($previous[$file]) { Copy-Item -LiteralPath $previous[$file] -Destination $file -Force }
            elseif (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
        }
        throw
    }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
