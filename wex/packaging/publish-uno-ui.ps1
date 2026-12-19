# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
#
# Publishes the pinned modified Uno.UI.dll (uno-ui.pin.props) from the cache as a release of this fork, so that CI
# (wex-xamlshim-release.yml) can download it: tag wex-uno-ui-<Uno version>-<first 8 of the commit>, at the fork commit
# it is built from. Assets: Uno.UI.dll, and from that commit Uno's License.md and THIRD-PARTY-NOTICES.md and
# WINEEXPLORER-CHANGES.md (the changes, Apache 2.0 section 4(b)), plus SHA256SUMS. Only a reviewed build is published;
# a published tag is never replaced (the pin's SHA-256 guards every download).
# Needs gh, signed in with write access to the fork. -DryRun prepares the files and prints what it would publish.
param([string]$Cache, [string]$Repo = 'zcomputerwiz/uno-uwp', [switch]$DryRun)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$pin = ([xml](Get-Content -Raw "$here\uno-ui.pin.props")).Project.PropertyGroup
if (-not $Cache) { $Cache = if ($env:WEX_UNO_UI_CACHE) { $env:WEX_UNO_UI_CACHE } else { 'D:\WSL\wex-iso\component-cache\uno-ui' } }
$commit = $pin.WexUnoUiCommit
$tag = "wex-uno-ui-$($pin.WexUnoUiVersion)-$($commit.Substring(0, 8))"
$dll = Join-Path $Cache "$commit\Uno.UI.dll"
if (-not (Test-Path $dll)) { throw "no Uno.UI.dll at ${dll}: build it with build-uno-ui.ps1" }
$sha = (Get-FileHash -Algorithm SHA256 $dll).Hash.ToLowerInvariant()
if ($sha -ne $pin.WexUnoUiSha256) { throw "$dll has SHA-256 $sha, the pin $($pin.WexUnoUiSha256)" }

$out = Join-Path ([IO.Path]::GetTempPath()) "wex-uno-ui-$commit"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory $out | Out-Null
Copy-Item $dll "$out\Uno.UI.dll"
git -C $here fetch -q origin $commit
if ($LASTEXITCODE) { throw "commit $commit not on origin" }
foreach ($f in 'License.md', 'THIRD-PARTY-NOTICES.md', 'WINEEXPLORER-CHANGES.md') {
    $text = git -C $here show "${commit}:$f" | Out-String
    if ($LASTEXITCODE) { throw "$f not in $commit" }
    [IO.File]::WriteAllText("$out\$f", $text)
}
$files = 'Uno.UI.dll', 'License.md', 'THIRD-PARTY-NOTICES.md', 'WINEEXPLORER-CHANGES.md'
$sums = $files | ForEach-Object { "$((Get-FileHash -Algorithm SHA256 "$out\$_").Hash.ToLowerInvariant())  $_" }
[IO.File]::WriteAllText("$out\SHA256SUMS", ($sums -join "`n") + "`n")
$notes = @"
Uno.UI.dll of Uno Platform $($pin.WexUnoUiVersion) (release commit $($pin.WexUnoUiBase)), modified by WineExplorer: built
from $Repo commit $commit (branch wex/uno-ui-$($pin.WexUnoUiVersion)) by wex/packaging/build-uno-ui.ps1. The changes are listed in
WINEEXPLORER-CHANGES.md. Apache License 2.0 (License.md). A build input of XamlShim, which checks SHA-256 $sha.
"@
[IO.File]::WriteAllText("$out\notes.md", $notes)
"tag $tag at $commit, Uno.UI.dll $sha, files in $out"
if ($DryRun) { return }
gh release view $tag --repo $Repo 2>$null | Out-Null
if (-not $LASTEXITCODE) { throw "release $tag exists already" }
$assets = ($files + 'SHA256SUMS') | ForEach-Object { "$out\$_" }
gh release create $tag --repo $Repo --target $commit --title "Uno.UI.dll $($pin.WexUnoUiVersion) (WineExplorer, $($commit.Substring(0, 8)))" --notes-file "$out\notes.md" @assets
if ($LASTEXITCODE) { throw "gh release create failed" }
