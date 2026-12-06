# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build ICU 77.1 for win-x86 as uno.icu builds its win-x64 and win-arm64 libraries: the official source release
# (hash checked), every project switched to the static CRT, "common" and "stubdata" only. uno.icu-win has no x86
# libraries; Uno loads icuuc77.dll by name and supplies the ICU data itself (icudt.dat), so the stub icudt77.dll is
# enough. Writes icuuc77.dll and icudt77.dll into OUT_DIR.
# usage: build-icu.ps1 -OutDir DIR [-SourceZip FILE]   (SourceZip: an already downloaded icu4c-77_1-src.zip)
param(
    [Parameter(Mandatory)][string]$OutDir,
    [string]$SourceZip
)
$ErrorActionPreference = 'Stop'
$url = 'https://github.com/unicode-org/icu/releases/download/release-77-1/icu4c-77_1-src.zip'
$sha512 = '9b0f82cccb557d7ccfc0145a897b1d3a7b15b6e425635ecf12587056c06d73f9f2ee197af1acfbce3551ab35927d58fbdf43841569db90cccbaef483f1a96334'

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$work = Join-Path $OutDir 'icu-work'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null
if (-not $SourceZip) {
    $SourceZip = Join-Path $work 'icu4c-77_1-src.zip'
    Invoke-WebRequest -Uri $url -OutFile $SourceZip -UseBasicParsing
}
$hash = (Get-FileHash $SourceZip -Algorithm SHA512).Hash.ToLowerInvariant()
if ($hash -ne $sha512) { throw "ICU source hash mismatch: $hash" }
Expand-Archive $SourceZip -DestinationPath (Join-Path $work 'src')
$source = Join-Path $work 'src\icu\source'
if (-not (Test-Path (Join-Path $source 'allinone\allinone.sln'))) { throw "no allinone.sln under $source" }

# the static CRT (/MT): no msvcp140/vcruntime140 next to the libraries
Get-ChildItem $source -Recurse -Filter *.vcxproj | ForEach-Object {
    $text = [IO.File]::ReadAllText($_.FullName)
    $patched = $text.Replace('MultiThreadedDLL', 'MultiThreaded')
    if ($patched -ne $text) { [IO.File]::WriteAllText($_.FullName, $patched) }
}

$msbuild = (Get-Command msbuild -ErrorAction SilentlyContinue).Source
if (-not $msbuild) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
    $msbuild = Join-Path $vs 'MSBuild\Current\Bin\amd64\MSBuild.exe'
}
& $msbuild (Join-Path $source 'allinone\allinone.sln') /nologo /v:m /m /p:Configuration=Release /p:Platform=Win32 `
    /p:SkipUWP=true /p:WindowsTargetPlatformVersion=10.0.26100.0 '/t:common;stubdata'
if ($LASTEXITCODE -ne 0) { throw 'ICU build failed' }
foreach ($name in 'icuuc77.dll', 'icudt77.dll') {
    $built = Join-Path $work "src\icu\bin\$name"
    if (-not (Test-Path $built)) { throw "ICU build wrote no $name" }
    Copy-Item $built $OutDir
}
Remove-Item $work -Recurse -Force
Get-ChildItem $OutDir -Filter 'icu*77.dll' | ForEach-Object { "$($_.Name) $($_.Length)" }
