# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build the modified Uno.UI.dll that XamlShim ships in place of the Uno.WinUI package's: Uno.UI (net10.0) from this
# repository's branch wex/uno-ui-VERSION (Uno's release commit plus WINEEXPLORER-CHANGES.md), in a temporary
# worktree. Built once per pin: the result goes into the cache as CACHE\COMMIT\Uno.UI.dll, and its SHA-256 goes into
# uno-ui.pin.props with the commit. The XamlShim build takes the dll from the cache and fails if its hash or the
# package version differs from the pin (XamlShim.csproj, target WexUnoUi).
# usage: build-uno-ui.ps1 [-Commit SHA] [-Cache DIR]
#   Commit: default, the pin's WexUnoUiCommit. Cache: default, WEX_UNO_UI_CACHE or D:\WSL\wex-iso\component-cache\uno-ui
# Needs the .NET 10 SDK; Uno.UI is AnyCPU (MSIL), one build serves win-x64 and win-x86.
param(
    [string]$Commit,
    [string]$Cache
)
$ErrorActionPreference = 'Stop'
$wex = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $wex
$pin = [xml](Get-Content -Raw (Join-Path $PSScriptRoot 'uno-ui.pin.props'))
$props = $pin.Project.PropertyGroup
if (-not $Commit) { $Commit = $props.WexUnoUiCommit }
if (-not $Cache) { $Cache = if ($env:WEX_UNO_UI_CACHE) { $env:WEX_UNO_UI_CACHE } else { 'D:\WSL\wex-iso\component-cache\uno-ui' } }
$Commit = (git -C $repo rev-parse --verify "$Commit^{commit}").Trim()
if ($LASTEXITCODE -ne 0) { throw "no commit $Commit in $repo" }
$version = $props.WexUnoUiVersion
# the base: the commit the package was built from, named in the package's nuspec
$base = $props.WexUnoUiBase
git -C $repo merge-base --is-ancestor $base $Commit
if ($LASTEXITCODE -ne 0) { throw "$Commit is not based on Uno $version's commit $base" }

$work = Join-Path ([IO.Path]::GetTempPath()) "wex-uno-ui-$($Commit.Substring(0, 12))"
if (Test-Path $work) { git -C $repo worktree remove --force $work; if (Test-Path $work) { Remove-Item $work -Recurse -Force } }
git -C $repo worktree add --detach $work $Commit
if ($LASTEXITCODE -ne 0) { throw 'git worktree add failed' }
try {
    # the package's version strings; ContinuousIntegrationBuild maps the source paths, so the same commit gives the same dll
    $info = "$version+$base-release-stable-$($version.Substring(0, $version.LastIndexOf('.')))." + $base
    dotnet build (Join-Path $work 'src\Uno.UI\Uno.UI.csproj') -c Release -nologo -v q `
        -p:UnoTargetFrameworkOverride=net10.0 -p:UnoDisableNetAnalyzers=true -p:ContinuousIntegrationBuild=true `
        -p:IncludeSourceRevisionInInformationalVersion=false "-p:InformationalVersion=$info"
    if ($LASTEXITCODE -ne 0) { throw 'Uno.UI build failed' }
    $built = Join-Path $work 'src\Uno.UI\bin\Uno.UI\Release\net10.0\Uno.UI.dll'
    if (-not (Test-Path $built)) { throw "the build wrote no $built" }
    $dir = Join-Path $Cache $Commit
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item $built $dir -Force
    $sha = (Get-FileHash (Join-Path $dir 'Uno.UI.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    # the SDK that built it, for the release notes (publish-uno-ui.ps1)
    $sdk = (dotnet --version).Trim()
    [IO.File]::WriteAllText((Join-Path $dir 'build.txt'), "commit $Commit`nsdk $sdk`nsha256 $sha`n")
    "Uno.UI.dll $((Get-Item (Join-Path $dir 'Uno.UI.dll')).Length) bytes, SHA-256 $sha, in $dir"
    if ($sha -ne $props.WexUnoUiSha256) {
        "The pin (uno-ui.pin.props) has $($props.WexUnoUiSha256) for $($props.WexUnoUiCommit): set WexUnoUiCommit $Commit and WexUnoUiSha256 $sha to use this build."
    }
}
finally {
    git -C $repo worktree remove --force $work
}
