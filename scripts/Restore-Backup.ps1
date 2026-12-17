[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppDir, [switch]$RemoveConfig)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Common.ps1"
$layout = Get-AppLayout $AppDir
if ((Test-Path -LiteralPath $layout.Ui) -and !(Test-Path -LiteralPath "$($layout.Config).vmm-patches.bak")) {
    throw 'Missing ConfigApp backup. Reinstall the original app before removing its editor.'
}
if ((Test-Path -LiteralPath $layout.Runtime) -and !(Test-Path -LiteralPath "$($layout.App).vmm-patches.bak")) {
    throw 'Missing Assembly-CSharp backup. Reinstall the original app before removing its runtime.'
}
foreach ($file in $layout.App,$layout.Config) {
    $backup = "$file.vmm-patches.bak"
    if (Test-Path -LiteralPath $backup) {
        Copy-Item -LiteralPath $backup -Destination $file -Force
        if ((Get-FileHash -LiteralPath $backup).Hash -ne (Get-FileHash -LiteralPath $file).Hash) {
            throw "Restore checksum failed: $file"
        }
        Write-Output "Restored $(Split-Path $file -Leaf)"
    }
}
if (Test-Path -LiteralPath $layout.Runtime) { Remove-Item -LiteralPath $layout.Runtime }
if (Test-Path -LiteralPath $layout.Ui) { Remove-Item -LiteralPath $layout.Ui }
if ($RemoveConfig -and (Test-Path -LiteralPath $layout.Settings)) {
    Remove-Item -LiteralPath $layout.Settings -Recurse -Force
}
