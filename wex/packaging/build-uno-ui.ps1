# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build the modified libraries of Uno that XamlShim ships in place of the Uno.WinUI package's (the list WexUnoDll in
# uno-ui.pin.props: Uno.UI.dll and Uno.UI.Composition.dll): Uno.UI (net10.0), which builds the other on the way, from this
# repository's branch wex/uno-ui-VERSION (Uno's release commit plus WINEEXPLORER-CHANGES.md), in a git worktree.
# Built once per pin: the results go into the cache as CACHE\COMMIT\NAME, and their SHA-256 go into
# uno-ui.pin.props with the commit. The XamlShim build takes them from the cache and fails if a hash or the
# package version differs from the pin (XamlShim.csproj, target WexUnoUi).
# Before anything is cached: every member of the package's library that another assembly can use is still there
# (check-members.ps1: the package's other libraries use Uno's internals), and every file that Uno has and the commit
# changes carries the notice of it (Apache License 2.0, section 4(b)).
#
# Reproduced, since the pin is a hash: the commit is built twice, cold, one build after the other in a fresh worktree
# at the same fixed path, ROOT\wex-uno-ui-<first 12 of the commit>. Cold: the build servers (the compiler server, which
# runs the source generators, and the MSBuild nodes) are shut down before each build and not used by it, because Uno's
# XAML generator keeps process-wide caches (parsed files, resources) that would carry build a's work into build b.
# Deterministic, with PathMap mapping the worktree to /_/ and ContinuousIntegrationBuild. The same fixed path, because
# the dll depends on it whatever PathMap says: Uno's XAML generator names its generated members after a hash of each
# XAML file's full path (XamlFileDefinition.UniqueID), and the debug directory names the PDB by its full path. So a
# build reproduces another only at the same ROOT; build.txt records it ("path").
# The libraries go into the cache only when both builds give the same bytes for each; build.txt then says so in a line for
# each (publish-uno-ui.ps1 publishes only such a build). When one differs, those of both builds are kept in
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
$names = @($pin.Project.ItemGroup.WexUnoDll.Include)
if ($names.Count -ne 2) { throw "uno-ui.pin.props lists $($names.Count) libraries" }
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
# the notice in every changed file of Uno's
$changed = @(git -C $repo diff --name-status --diff-filter=MR $base $Commit -- src | ForEach-Object { ($_ -split "`t")[-1] })   # a file that was renamed and changed is an R
if ($LASTEXITCODE -ne 0 -or -not $changed) { throw "git names no changed files between $base and $Commit" }
$bare = @(foreach ($f in $changed) {
    $text = git -C $repo show "${Commit}:$f"
    if ($LASTEXITCODE -ne 0) { throw "git cannot show $f at $Commit" }
    if (-not ($text | Select-String -Pattern 'odified by WineExplorer' -Quiet)) { $f }
})
if ($bare) { throw "changed files without the notice of it: $($bare -join ', ')" }
"$($changed.Count) changed files of Uno's, each with the notice"
$package = Join-Path $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }) "uno.winui\$version\lib\net10.0"
foreach ($n in $names) { if (-not (Test-Path (Join-Path $package $n))) { throw "no $n of the package in $package (restore XamlShim once)" } }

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
            $keep = Join-Path $Root "wex-uno-ui-$($Commit.Substring(0, 12))-$n"
            if (Test-Path -LiteralPath $keep) { Remove-Item -LiteralPath $keep -Recurse -Force }
            New-Item -ItemType Directory -Force -Path $keep | Out-Null
            $built[$n] = $keep
            foreach ($name in $names) {
                $project = [IO.Path]::GetFileNameWithoutExtension($name)
                $dll = Join-Path $work "src\$project\bin\$project\Release\net10.0\$name"
                if (-not (Test-Path -LiteralPath $dll)) { throw "build $n wrote no $dll" }
                Copy-Item -LiteralPath $dll -Destination $keep -Force
            }
        }
        finally {
            dotnet build-server shutdown 2>&1 | Out-Null
            Remove-Worktree
        }
    }
    $sha = @{}
    foreach ($name in $names) {
        $a, $b = 'a', 'b' | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $built[$_] $name) -Algorithm SHA256).Hash.ToLowerInvariant() }
        if ($a -ne $b) {
            $mismatch = "$dir.mismatch-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
            foreach ($n in 'a', 'b') {
                New-Item -ItemType Directory -Force -Path "$mismatch\$n" | Out-Null
                foreach ($k in $names) { Copy-Item -LiteralPath (Join-Path $built[$n] $k) -Destination "$mismatch\$n" -Force }
            }
            throw "the two builds of $Commit differ in $name (a $a, b $b): both kept in $mismatch, nothing cached"
        }
        $sha[$name] = $a
        & (Join-Path $PSScriptRoot 'check-members.ps1') -Package (Join-Path $package $name) -Own (Join-Path $built.a $name)
        if ($LASTEXITCODE -ne 0) { throw "$name lacks members of the package's: nothing cached" }
    }
    # into the cache: build.txt first out, the libraries through a temporary folder, build.txt last (a cross-drive move is a
    # copy and a delete, so a half-written entry must never look complete)
    $info2 = Join-Path $dir 'build.txt'
    if (Test-Path -LiteralPath $info2) { Remove-Item -LiteralPath $info2 -Force }
    $tmp = "$dir.tmp"
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $built.a $name) -Destination $tmp -Force }
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    Rename-Item -LiteralPath $tmp -NewName (Split-Path -Leaf $dir)
    foreach ($name in $names) {
        if ((Get-FileHash -LiteralPath (Join-Path $dir $name) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha[$name]) { throw "the cached copy of $name is not $($sha[$name])" }
    }
    # earlier mismatches of this commit are stale now
    Get-ChildItem -LiteralPath $Cache -Directory -Filter "$Commit.mismatch*" | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    # the SDK that built them, for the release notes; "reproduced": publish-uno-ui.ps1 publishes only such a build
    $sdk = (dotnet --version).Trim()
    [IO.File]::WriteAllText($info2, "commit $Commit`nsdk $sdk`npath $work`nbuild servers off`n" + (($names | ForEach-Object { "reproduced 2 builds, sha256 $($sha[$_]) $_`n" }) -join ''))
}
finally {
    foreach ($k in $built.Values) { if (Test-Path -LiteralPath $k) { Remove-Item -LiteralPath $k -Recurse -Force } }
}
"2 cold builds at $work, in ${dir}:"
$names | ForEach-Object { "$_ $((Get-Item -LiteralPath (Join-Path $dir $_)).Length) bytes, SHA-256 $($sha[$_])" }
if ($Commit -ne $props.WexUnoUiCommit -or @($pin.Project.ItemGroup.WexUnoDll | Where-Object { $_.Sha256 -ne $sha[$_.Include] })) {
    "The pin (uno-ui.pin.props) names other files: set WexUnoUiCommit $Commit and these SHA-256 to use this build."
}
