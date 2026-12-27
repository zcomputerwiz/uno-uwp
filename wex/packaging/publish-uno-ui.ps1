# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
#
# Publishes the pinned modified libraries of Uno (the list in uno-ui.pin.props) from the cache as a release of this fork, so that CI
# (wex-xamlshim-release.yml) can download it: tag wex-uno-ui-<Uno version>-<first 8 of the commit>, at the fork commit
# they are built from. Assets: the libraries, and from that commit Uno's License.md and THIRD-PARTY-NOTICES.md and
# WINEEXPLORER-CHANGES.md (the changes, Apache 2.0 section 4(b)), plus SHA256SUMS. Only a reviewed build is published;
# a published tag is never replaced (the pin's SHA-256 guards every download).
# The microsoft-ui-xaml licence goes along too: WrapGridLayout ports its rules (MIT). The release asset is the canonical
# build: CI and setups take it, never a rebuild. The notes name the .NET SDK that built it (build.txt in the cache).
# Needs PowerShell 7 (a native command's stderr must not stop the script) and gh, signed in with write access to the
# fork. -DryRun prepares the files and prints what it would publish.
#Requires -Version 7
param([string]$Cache, [string]$Repo = 'zcomputerwiz/uno-uwp', [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
$project = ([xml](Get-Content -Raw "$here\uno-ui.pin.props")).Project
$pin = $project.PropertyGroup
$dlls = @($project.ItemGroup.WexUnoDll)
if ($dlls.Count -ne 2) { throw "uno-ui.pin.props lists $($dlls.Count) libraries" }
$names = @($dlls.Include)
if (-not $Cache) { $Cache = if ($env:WEX_UNO_UI_CACHE) { $env:WEX_UNO_UI_CACHE } else { 'D:\WSL\wex-iso\component-cache\uno-ui' } }
$commit = $pin.WexUnoUiCommit
$tag = "wex-uno-ui-$($pin.WexUnoUiVersion)-$($commit.Substring(0, 8))"
foreach ($d in $dlls) {
    $dll = Join-Path $Cache "$commit\$($d.Include)"
    if (-not (Test-Path $dll)) { throw "no $($d.Include) at ${dll}: build it with build-uno-ui.ps1" }
    $sha = (Get-FileHash -Algorithm SHA256 $dll).Hash.ToLowerInvariant()
    if ($sha -ne $d.Sha256) { throw "$dll has SHA-256 $sha, the pin $($d.Sha256)" }
}

$out = Join-Path ([IO.Path]::GetTempPath()) "wex-uno-ui-$commit"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory $out | Out-Null
foreach ($name in $names) { Copy-Item (Join-Path $Cache "$commit\$name") "$out\$name" }
git -C $here fetch -q origin $commit
if ($LASTEXITCODE) { throw "commit $commit not on origin" }
git -C $here merge-base --is-ancestor $pin.WexUnoUiBase $commit
if ($LASTEXITCODE) { throw "$commit is not based on Uno $($pin.WexUnoUiVersion)'s commit $($pin.WexUnoUiBase)" }
foreach ($f in 'License.md', 'THIRD-PARTY-NOTICES.md', 'WINEEXPLORER-CHANGES.md') {
    $text = git -C $here show "${commit}:$f" | Out-String
    if ($LASTEXITCODE) { throw "$f not in $commit" }
    [IO.File]::WriteAllText("$out\$f", $text)
}
Copy-Item "$here\extra-licenses\microsoft-ui-xaml-LICENSE.txt" "$out\microsoft-ui-xaml-LICENSE.txt"
$buildInfo = Join-Path $Cache "$commit\build.txt"
$sdk = if (Test-Path $buildInfo) { (Select-String -Path $buildInfo -Pattern '^sdk (.+)$').Matches[0].Groups[1].Value } else { $null }
if (-not $sdk) { throw "no SDK version in ${buildInfo}: rebuild with build-uno-ui.ps1" }
# only a build that two builds reproduced byte for byte, each library (build-uno-ui.ps1); the cached ones are those the pin names and
# the tests used, never a rebuild
foreach ($d in $dlls) {
    if (-not (Select-String -Path $buildInfo -Pattern "^reproduced ([2-9]|\d{2,}) builds, sha256 $($d.Sha256) $([regex]::Escape($d.Include))`$" -Quiet)) {
        throw "$buildInfo does not say that two builds gave $($d.Include) $($d.Sha256): rebuild with build-uno-ui.ps1"
    }
}
# the worktree path they were built at: the dll depends on it (build-uno-ui.ps1), so a rebuild matches only there
$path = (Select-String -Path $buildInfo -Pattern '^path (.+)$').Matches
if (-not $path) { throw "no build path in ${buildInfo}: rebuild with build-uno-ui.ps1" }
$path = $path[0].Groups[1].Value
$files = $names + 'License.md', 'THIRD-PARTY-NOTICES.md', 'WINEEXPLORER-CHANGES.md', 'microsoft-ui-xaml-LICENSE.txt'
$sums = $files | ForEach-Object { "$((Get-FileHash -Algorithm SHA256 "$out\$_").Hash.ToLowerInvariant())  $_" }
[IO.File]::WriteAllText("$out\SHA256SUMS", ($sums -join "`n") + "`n")
$notes = @"
$($names -join ' and ') of Uno Platform $($pin.WexUnoUiVersion) (release commit $($pin.WexUnoUiBase)), modified by WineExplorer: built
from $Repo commit $commit by wex/packaging/build-uno-ui.ps1 with the .NET SDK $sdk.
The changes are listed in WINEEXPLORER-CHANGES.md. Apache License 2.0 (License.md); WrapGridLayout ports layout rules
from microsoft-ui-xaml, MIT License (microsoft-ui-xaml-LICENSE.txt). These assets are the canonical build of that commit
(XamlShim's CI and releases take them, not a rebuild); XamlShim checks their SHA-256: $(($dlls | ForEach-Object { "$($_.Include) $($_.Sha256)" }) -join ', ').
Built twice, cold, with the same bytes, in a worktree at $path (Uno's XAML generator names depend on the build path,
so a rebuild gives these bytes only there).
"@
[IO.File]::WriteAllText("$out\notes.md", $notes)
"tag $tag at $commit, $(($dlls | ForEach-Object { "$($_.Include) $($_.Sha256)" }) -join ', '), files in $out"
if ($DryRun) { return }
gh release view $tag --repo $Repo 2>$null | Out-Null
if (-not $LASTEXITCODE) { throw "release $tag exists already" }
$assets = ($files + 'SHA256SUMS') | ForEach-Object { "$out\$_" }
gh release create $tag --repo $Repo --target $commit --title "$($names -join ', ') $($pin.WexUnoUiVersion) (WineExplorer, $($commit.Substring(0, 8)))" --notes-file "$out\notes.md" @assets
if ($LASTEXITCODE) { throw "gh release create failed" }
