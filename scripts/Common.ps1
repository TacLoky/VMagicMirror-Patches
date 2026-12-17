function Get-AppLayout([string]$Directory) {
    $root = (Get-Item -LiteralPath $Directory -ErrorAction Stop).FullName.TrimEnd('\')
    foreach ($process in Get-Process -Name VMagicMirror,VMagicMirrorConfig -ErrorAction SilentlyContinue) {
        if (!$process.Path -or $process.Path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "Close VMagicMirror and VMagicMirrorConfig before changing $root."
        }
    }
    $managed = @(Get-ChildItem -LiteralPath $root -Directory -Filter '*_Data' |
        ForEach-Object { Join-Path $_.FullName 'Managed' } |
        Where-Object { Test-Path -LiteralPath "$_\Assembly-CSharp.dll" -PathType Leaf })
    if ($managed.Count -ne 1) { throw 'Expected exactly one *_Data\Managed\Assembly-CSharp.dll.' }
    [pscustomobject]@{
        Root = $root
        Managed = $managed[0]
        App = "$($managed[0])\Assembly-CSharp.dll"
        Config = "$root\ConfigApp\VMagicMirrorConfig.dll"
        Ui = "$root\ConfigApp\VmmPatches.ConfigUi.dll"
        Runtime = "$($managed[0])\VmmPatches.Runtime.dll"
        Settings = "$root\VmmPatches"
    }
}

function Get-UiReferences([string]$Config) {
    'System.Private.CoreLib','System.Runtime','System.Text.Json','PresentationFramework',
    'WindowsBase','PresentationCore','System.Xaml','System.Memory','System.ComponentModel','System.ComponentModel.Primitives',
    'System.ComponentModel.TypeConverter','System.ObjectModel','System.Collections','System.Linq',
    'System.Diagnostics.Process','System.Reflection.Metadata','System.Collections.Immutable',
    'System.Private.Uri','System.Console','System.Threading','System.Runtime.Extensions' |
        ForEach-Object { "$Config\$_.dll" }
}

function Get-Compiler {
    foreach ($framework in 'Framework64','Framework') {
        $compiler = "$env:WINDIR\Microsoft.NET\$framework\v4.0.30319\csc.exe"
        if (Test-Path -LiteralPath $compiler) { return $compiler }
    }
    throw 'Install .NET Framework 4.8 with the C# compiler.'
}

function Get-Cecil([string]$Override, [string]$Cache) {
    if ($Override) { return (Get-Item -LiteralPath $Override).FullName }
    $dll = "$Cache\Mono.Cecil.dll"
    if (Test-Path -LiteralPath $dll) { return $dll }
    $package = "$Cache\Mono.Cecil.0.11.6.nupkg"
    $url = 'https://api.nuget.org/v3-flatcontainer/mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $package
    if ((Get-FileHash -LiteralPath $package).Hash -ne 'D2A23832AAA948BA9A01ACC42B5726E34C5F995958F1B30D45C0E7C70B3A72D5') {
        throw 'Mono.Cecil package checksum mismatch.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('lib/net40/Mono.Cecil.dll'), $dll) }
    finally { $zip.Dispose() }
    return $dll
}
