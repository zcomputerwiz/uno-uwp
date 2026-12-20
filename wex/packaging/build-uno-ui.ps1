# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build the modified Uno.UI.dll that XamlShim ships in place of the Uno.WinUI package's: Uno.UI (net10.0) from this
# repository's branch wex/uno-ui-VERSION (Uno's release commit plus WINEEXPLORER-CHANGES.md), in a temporary
# worktree. Built once per pin: the result goes into the cache as CACHE\COMMIT\Uno.UI.dll, and its SHA-256 goes into
# uno-ui.pin.props with the commit. The XamlShim build takes the dll from the cache and fails if its hash or the
# package version differs from the pin (XamlShim.csproj, target WexUnoUi).
# The commit is built twice, one build after the other in a fresh worktree at the same path, deterministically
# (Deterministic, PathMap mapping the worktree to /_/, ContinuousIntegrationBuild): the dll goes into the cache only when
# both builds give the same bytes (build.txt then says "reproduced 2 builds"), since the pin is a hash. The same path,
# because the dll depends on it whatever PathMap says: Uno's XAML generator names its generated members after a hash
# of each XAML file's full path (XamlFileDefinition.UniqueID), and the debug directory names the PDB by its full path. When they differ, both dlls are kept in
# CACHE\COMMIT.mismatch\a and \b for a metadata and IL diff, nothing is cached, and the script fails.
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

# the package's version strings
$info = "$version+$base-release-stable-$($version.Substring(0, $version.LastIndexOf('.')))." + $base
$dir = Join-Path $Cache $Commit
$mismatch = "$dir.mismatch"
$built = @{}
foreach ($n in 'a', 'b') {
    $work = Join-Path ([IO.Path]::GetTempPath()) "wex-uno-ui-$($Commit.Substring(0, 12))"
    if (Test-Path $work) { git -C $repo worktree remove --force $work; if (Test-Path $work) { Remove-Item $work -Recurse -Force } }
    git -C $repo worktree add --detach $work $Commit
    if ($LASTEXITCODE -ne 0) { throw 'git worktree add failed' }
    try {
        # deterministic; PathMap maps the compiler's source paths, not the XAML generator's names or the PDB path (above)
        dotnet build (Join-Path $work 'src\Uno.UI\Uno.UI.csproj') -c Release -nologo -v q `
            -p:UnoTargetFrameworkOverride=net10.0 -p:UnoDisableNetAnalyzers=true -p:ContinuousIntegrationBuild=true `
            -p:Deterministic=true "-p:PathMap=$work=/_/" `
            -p:IncludeSourceRevisionInInformationalVersion=false "-p:InformationalVersion=$info"
        if ($LASTEXITCODE -ne 0) { throw "Uno.UI build $n failed" }
        $dll = Join-Path $work 'src\Uno.UI\bin\Uno.UI\Release\net10.0\Uno.UI.dll'
        if (-not (Test-Path $dll)) { throw "build $n wrote no $dll" }
        $keep = Join-Path ([IO.Path]::GetTempPath()) "wex-uno-ui-$($Commit.Substring(0, 12))-$n.dll"
        Copy-Item $dll $keep -Force
        $built[$n] = $keep
    }
    finally {
        git -C $repo worktree remove --force $work
    }
}
$shaA = (Get-FileHash $built.a -Algorithm SHA256).Hash.ToLowerInvariant()
$shaB = (Get-FileHash $built.b -Algorithm SHA256).Hash.ToLowerInvariant()
if ($shaA -ne $shaB) {
    foreach ($n in 'a', 'b') { New-Item -ItemType Directory -Force -Path "$mismatch\$n" | Out-Null; Move-Item $built[$n] "$mismatch\$n\Uno.UI.dll" -Force }
    throw "the two builds of $Commit differ (a $shaA, b $shaB): both kept in $mismatch, nothing cached"
}
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Move-Item $built.a (Join-Path $dir 'Uno.UI.dll') -Force
Remove-Item $built.b -Force
$sha = $shaA
# the SDK that built it, for the release notes; "reproduced": publish-uno-ui.ps1 publishes only such a build
$sdk = (dotnet --version).Trim()
[IO.File]::WriteAllText((Join-Path $dir 'build.txt'), "commit $Commit`nsdk $sdk`nsha256 $sha`nreproduced 2 builds, sha256 $sha`n")
"Uno.UI.dll $((Get-Item (Join-Path $dir 'Uno.UI.dll')).Length) bytes, SHA-256 $sha (2 builds), in $dir"
if ($sha -ne $props.WexUnoUiSha256) {
    "The pin (uno-ui.pin.props) has $($props.WexUnoUiSha256) for $($props.WexUnoUiCommit): set WexUnoUiCommit $Commit and WexUnoUiSha256 $sha to use this build."
}
