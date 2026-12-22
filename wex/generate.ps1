# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Builds WinmdGen and writes XamlShim\Abi.g.cs for the classes in WinmdGen\classes.txt, from the Windows SDK metadata
# and WinUI 2's metadata (built from its MIT-licensed interface definitions by winui2\build-metadata.ps1). The file
# must have the SHA-256 pinned in packaging\tools.pin.props: other metadata, or another generator, stops here.
# usage: generate.ps1 [-WinMd PATH] [-WinUI2 PATH] [-UpdatePin]
#   -WinMd      Windows.winmd (default: that of the Windows SDK 10.0.26100.0)
#   -WinUI2     Microsoft.UI.Xaml.winmd (default: built by winui2\build-metadata.ps1)
#   -UpdatePin  write the new file's SHA-256 into packaging\tools.pin.props instead of checking it (after a deliberate
#               change of the generator, of classes.txt or of the metadata; commit the pin with that change)
param([string]$WinMd = (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd'),
      [string]$WinUI2, [switch]$UpdatePin)
$ErrorActionPreference = 'Stop'
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
if (-not (Test-Path $WinMd)) { throw "Windows SDK metadata not found: $WinMd" }
if (-not $WinUI2) { $WinUI2 = & (Join-Path $PSScriptRoot 'winui2\build-metadata.ps1') | Select-Object -Last 1 }
if (-not (Test-Path $WinUI2)) { throw "WinUI 2 metadata not found: $WinUI2" }
$abi = Join-Path $PSScriptRoot 'XamlShim\Abi.g.cs'
$pinFile = Join-Path $PSScriptRoot 'packaging\tools.pin.props'
# global.json selects the pinned .NET SDK for a dotnet started below this folder
Push-Location $PSScriptRoot
try {
    dotnet build (Join-Path $PSScriptRoot 'WinmdGen') -c Release -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw 'WinmdGen build failed' }
    $classes = Get-Content (Join-Path $PSScriptRoot 'WinmdGen\classes.txt')
    dotnet (Join-Path $PSScriptRoot 'WinmdGen\bin\Release\net10.0\WinmdGen.dll') "$WinMd;$WinUI2" $abi XamlShim.Abi @classes
    if ($LASTEXITCODE -ne 0) { throw 'WinmdGen failed' }
} finally { Pop-Location }
$sha = (Get-FileHash $abi -Algorithm SHA256).Hash.ToLowerInvariant()
$text = [IO.File]::ReadAllText($pinFile)
$found = [regex]::Match($text, '<WexAbiSha256>([0-9a-f]{64})</WexAbiSha256>')
if (-not $found.Success) { throw "no WexAbiSha256 in $pinFile" }
$pin = $found.Groups[1].Value
if ($sha -eq $pin) { Write-Host "Abi.g.cs $sha (the pin)" }
elseif ($UpdatePin) {
    [IO.File]::WriteAllText($pinFile, $text.Replace("<WexAbiSha256>$pin</WexAbiSha256>", "<WexAbiSha256>$sha</WexAbiSha256>"))
    Write-Host "Abi.g.cs ${sha}: pin updated (was $pin)"
}
else {
    $inputs = "Windows.winmd $((Get-FileHash $WinMd -Algorithm SHA256).Hash.ToLowerInvariant()), Microsoft.UI.Xaml.winmd $((Get-FileHash $WinUI2 -Algorithm SHA256).Hash.ToLowerInvariant())"
    throw "Abi.g.cs has SHA-256 $sha, the pin (packaging\tools.pin.props) $pin. Metadata of this machine: $inputs. After a deliberate change: generate.ps1 -UpdatePin."
}
