# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build the modified Uno.UI.dll that XamlShim ships in place of the Uno.WinUI package's: Uno.UI (net10.0) from this
# repository's branch wex/uno-ui-VERSION (Uno's release commit plus WINEEXPLORER-CHANGES.md), in a git worktree.
# Built once per pin: the result goes into the cache as CACHE\COMMIT\Uno.UI.dll, and its SHA-256 goes into
# uno-ui.pin.props with the commit. The XamlShim build takes the dll from the cache and fails if its hash or the
# package version differs from the pin (XamlShim.csproj, target WexUnoUi).
#
# Reproduced, since the pin is a hash: the commit is built twice, cold, one build after the other in a fresh worktree
# at the same fixed path, ROOT\wex-uno-ui-<first 12 of the commit>. Cold: the build servers (the compiler server, which
# runs the source generators, and the MSBuild nodes) are shut down before each build and not used by it, because Uno's
# XAML generator keeps process-wide caches (parsed files, resources) that would carry build a's work into build b.
# Deterministic, with PathMap mapping the worktree to /_/ and ContinuousIntegrationBuild. The same fixed path, because
# the dll depends on it whatever PathMap says: Uno's XAML generator names its generated members after a hash of each
# XAML file's full path (XamlFileDefinition.UniqueID), and the debug directory names the PDB by its full path. So a
# build reproduces another only at the same ROOT; build.txt records it ("path").
# The dll goes into the cache only when both builds give the same bytes; build.txt then says "reproduced 2 builds"
# (publish-uno-ui.ps1 publishes only such a build). When they differ, both dlls are kept in
# CACHE\COMMIT.mismatch-<time>\a and \b for a metadata and IL diff, nothing is cached, and the script fails.
# usage: build-uno-ui.ps1 [-Commit SHA] [-Cache DIR] [-Root DIR]
#   Commit: default, the pin's WexUnoUiCommit. Cache: default, WEX_UNO_UI_CACHE or D:\WSL\wex-iso\component-cache\uno-ui
#   Root: default, WEX_UNO_UI_BUILD_ROOT or D:\WSL\wex-iso\uno-ui-build; a full path, short, without 8.3 names or
#   ',' '=' ';' (PathMap's separators)
# Needs PowerShell 7 (native stderr must not stop the script) and the .NET 10 SDK; Uno.UI is AnyCPU (MSIL), one build
# serves win-x64 and win-x86.
#Requires -Version 7
param(
    [string]$Commit,
    [string]$Cache,
    [string]$Root
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$wex = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $wex
$pin = [xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'uno-ui.pin.props'))
$props = $pin.Project.PropertyGroup
if (-not $Commit) { $Commit = $props.WexUnoUiCommit }
if (-not $Cache) { $Cache = if ($env:WEX_UNO_UI_CACHE) { $env:WEX_UNO_UI_CACHE } else { 'D:\WSL\wex-iso\component-cache\uno-ui' } }
if (-not $Root) { $Root = if ($env:WEX_UNO_UI_BUILD_ROOT) { $env:WEX_UNO_UI_BUILD_ROOT } else { 'D:\WSL\wex-iso\uno-ui-build' } }
if (-not [IO.Path]::IsPathFullyQualified($Root)) { throw "the build root $Root is not a full path" }
if ($Root -match '[,=;~]') { throw "the build root $Root has ',', '=', ';' or '~' (PathMap separators, 8.3 names)" }
$Root = $Root.TrimEnd('\')
if ($Root.Length -gt 60) { throw "the build root $Root is longer than 60 characters (Uno's deepest paths are near the 260 limit)" }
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
$work = Join-Path $Root "wex-uno-ui-$($Commit.Substring(0, 12))"
New-Item -ItemType Directory -Force -Path $Root | Out-Null

function Remove-Worktree {
    # unconditional; the folder goes too if git no longer knows it (never "worktree prune")
    git -C $repo worktree remove --force $work 2>$null | Out-Null
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}

$built = @{}
try {
    foreach ($n in 'a', 'b') {
        # cold: no compiler server or MSBuild node left from an earlier build (also frees obj\ for the removal)
        dotnet build-server shutdown 2>&1 | Out-Null
        Remove-Worktree
        git -C $repo worktree add -f --detach $work $Commit
        if ($LASTEXITCODE -ne 0) { throw 'git worktree add failed' }
        try {
            # deterministic; PathMap maps the compiler's source paths, not the XAML generator's names or the PDB path
            dotnet build (Join-Path $work 'src\Uno.UI\Uno.UI.csproj') -c Release -nologo -v q --disable-build-servers `
                -p:UnoTargetFrameworkOverride=net10.0 -p:UnoDisableNetAnalyzers=true -p:ContinuousIntegrationBuild=true `
                -p:Deterministic=true "-p:PathMap=$work=/_/" `
                -p:IncludeSourceRevisionInInformationalVersion=false "-p:InformationalVersion=$info"
            if ($LASTEXITCODE -ne 0) { throw "Uno.UI build $n failed" }
            $dll = Join-Path $work 'src\Uno.UI\bin\Uno.UI\Release\net10.0\Uno.UI.dll'
            if (-not (Test-Path -LiteralPath $dll)) { throw "build $n wrote no $dll" }
            $keep = Join-Path $Root "wex-uno-ui-$($Commit.Substring(0, 12))-$n.dll"
            Copy-Item -LiteralPath $dll -Destination $keep -Force
            $built[$n] = $keep
        }
        finally {
            dotnet build-server shutdown 2>&1 | Out-Null
            Remove-Worktree
        }
    }
    $shaA = (Get-FileHash -LiteralPath $built.a -Algorithm SHA256).Hash.ToLowerInvariant()
    $shaB = (Get-FileHash -LiteralPath $built.b -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($shaA -ne $shaB) {
        $mismatch = "$dir.mismatch-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        foreach ($n in 'a', 'b') {
            New-Item -ItemType Directory -Force -Path "$mismatch\$n" | Out-Null
            Copy-Item -LiteralPath $built[$n] -Destination "$mismatch\$n\Uno.UI.dll" -Force
        }
        throw "the two builds of $Commit differ (a $shaA, b $shaB): both kept in $mismatch, nothing cached"
    }
    $sha = $shaA
    # into the cache: build.txt first out, the dll through a temporary folder, build.txt last (a cross-drive move is a
    # copy and a delete, so a half-written entry must never look complete)
    $info2 = Join-Path $dir 'build.txt'
    if (Test-Path -LiteralPath $info2) { Remove-Item -LiteralPath $info2 -Force }
    $tmp = "$dir.tmp"
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    Copy-Item -LiteralPath $built.a -Destination (Join-Path $tmp 'Uno.UI.dll') -Force
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    Rename-Item -LiteralPath $tmp -NewName (Split-Path -Leaf $dir)
    if ((Get-FileHash -LiteralPath (Join-Path $dir 'Uno.UI.dll') -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha) { throw "the cached copy of the dll is not $sha" }
    # earlier mismatches of this commit are stale now
    Get-ChildItem -LiteralPath $Cache -Directory -Filter "$Commit.mismatch*" | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    # the SDK that built it, for the release notes; "reproduced": publish-uno-ui.ps1 publishes only such a build
    $sdk = (dotnet --version).Trim()
    [IO.File]::WriteAllText($info2, "commit $Commit`nsdk $sdk`nsha256 $sha`npath $work`nbuild servers off`nreproduced 2 builds, sha256 $sha`n")
}
finally {
    foreach ($k in $built.Values) { if (Test-Path -LiteralPath $k) { Remove-Item -LiteralPath $k -Force } }
}
"Uno.UI.dll $((Get-Item -LiteralPath (Join-Path $dir 'Uno.UI.dll')).Length) bytes, SHA-256 $sha (2 cold builds at $work), in $dir"
if ($sha -ne $props.WexUnoUiSha256) {
    "The pin (uno-ui.pin.props) has $($props.WexUnoUiSha256) for $($props.WexUnoUiCommit): set WexUnoUiCommit $Commit and WexUnoUiSha256 $sha to use this build."
}
