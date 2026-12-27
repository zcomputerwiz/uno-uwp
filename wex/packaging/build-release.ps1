# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# Build a XamlShim release (win-x64 and win-x86) from this checkout: generate the ABI, publish the component
# self-contained for each architecture, and write into OUT_DIR the release assets
#   xamlshim-VERSION-win-x64.zip  the component for 64-bit applications (no debug symbols) with classes.txt,
#                                 LICENSE.txt, NOTICE.txt, README.txt
#   xamlshim-VERSION-win-x86.zip  the same for 32-bit applications, with ICU 77.1 built from source (build-icu.ps1)
#   TERMS.txt                     the Apache License 2.0 and the third-party licences, the text WineExplorer setup shows
#   LICENSE.txt, NOTICE.txt
#   SHA256SUMS, notes.md          hashes, and the release description (NOTES_FILE, if given, then sizes and hashes)
# The managed libraries carry machine code beside their IL (ReadyToRun, the SDK's own compiler): an application starts faster.
# usage: build-release.ps1 -Version 0.2.0 -OutDir DIR [-Commit SHA] [-NotesFile FILE] [-WinMd PATH] [-IcuSourceZip FILE]
# Used by .github/workflows/wex-xamlshim-release.yml; runs the same on a developer's machine (Windows, .NET 10 SDK,
# Windows SDK 10.0.26100, Visual Studio 2022 C++ build tools for ICU, Python 3). Needs the modified libraries of Uno of
# uno-ui.pin.props in the cache (build-uno-ui.ps1; WexUnoUiCache or WEX_UNO_UI_CACHE names it); fails without it,
# and if a build ships others. The .NET SDK and runtime and the generated ABI are pinned (tools.pin.props):
# the build stops with another SDK, another runtime in the output or another Abi.g.cs. Each architecture's component
# runs its self-test (XamlShim.exe --selftest) before it is packed; a failed check stops the build. notes.md says
# what the build was made with.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutDir,
    [string]$Commit,
    [string]$NotesFile,
    [string]$WinMd,
    [string]$IcuSourceZip
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "version must be MAJOR.MINOR.PATCH: $Version" }
$wex = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $wex
if (-not $Commit) { $Commit = (git -C $repo rev-parse HEAD).Trim() }
$utf8 = New-Object System.Text.UTF8Encoding($false)
function Write-Text([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text.Replace("`r`n", "`n"), $utf8) }
function Read-Text([string]$Path) { [IO.File]::ReadAllText($Path).Replace("`r`n", "`n").Trim() }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$work = Join-Path $OutDir 'work'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$rids = 'win-x64', 'win-x86'
# the pinned tools: global.json selects the SDK for a dotnet started below wex\, so everything here runs from there
$tools = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'tools.pin.props'))).Project.PropertyGroup
$globalSdk = (Get-Content -Raw (Join-Path $wex 'global.json') | ConvertFrom-Json).sdk.version
if ($globalSdk -ne $tools.WexDotnetSdk) { throw "global.json names the .NET SDK $globalSdk, tools.pin.props $($tools.WexDotnetSdk)" }
$origin = (Get-Location).Path
trap { Set-Location $origin; break }   # a failed build leaves the caller's shell where it was
Set-Location $wex
$sdk = "$(dotnet --version 2>$null | Select-Object -Last 1)".Trim()
if ($LASTEXITCODE -ne 0 -or -not $sdk -or $sdk -ne $tools.WexDotnetSdk) { throw "the .NET SDK here is '$sdk', the pin $($tools.WexDotnetSdk) (install it; global.json allows no other)" }
$selftests = @{}

# 1. the ABI from the Windows SDK metadata, ICU for x86, then the component for each architecture
if ($WinMd) { & (Join-Path $wex 'generate.ps1') -WinMd $WinMd } else { & (Join-Path $wex 'generate.ps1') }
$icu = Join-Path $work 'icu-x86'
if ($IcuSourceZip) { & (Join-Path $PSScriptRoot 'build-icu.ps1') -OutDir $icu -SourceZip $IcuSourceZip }
else { & (Join-Path $PSScriptRoot 'build-icu.ps1') -OutDir $icu }
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
# the modified libraries of Uno (build-uno-ui.ps1): XamlShim.csproj takes them from the cache and checks them against the pin
$unoPin = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'uno-ui.pin.props'))).Project
$unoUi = $unoPin.PropertyGroup
$unoDlls = @($unoPin.ItemGroup.WexUnoDll)
if ($unoDlls.Count -ne 2) { throw "uno-ui.pin.props lists $($unoDlls.Count) libraries" }
$unoUiCache = Join-Path $(if ($env:WexUnoUiCache) { $env:WexUnoUiCache } elseif ($env:WEX_UNO_UI_CACHE) { $env:WEX_UNO_UI_CACHE } else { 'D:\WSL\wex-iso\component-cache\uno-ui' }) $unoUi.WexUnoUiCommit
$unoUiLine = "$($unoDlls.Include -join ' and ') are modified: Uno Platform $($unoUi.WexUnoUiVersion) with WineExplorer's changes, built from https://github.com/zcomputerwiz/uno-uwp commit $($unoUi.WexUnoUiCommit) (WINEEXPLORER-CHANGES.md there lists them); the other Uno assemblies are the Uno.WinUI $($unoUi.WexUnoUiVersion) package's."
$notice = Join-Path $OutDir 'NOTICE.txt'
foreach ($rid in $rids) {
    $dir = Join-Path $work "$rid\XamlShim"   # zipdir.py names the entries after this directory: XamlShim/...
    $obj = Join-Path $wex "XamlShim\obj\Release\net10.0-desktop\$rid"
    if (Test-Path "$obj\R2R") { Remove-Item "$obj\R2R" -Recurse -Force }   # none of an earlier build
    dotnet publish (Join-Path $wex 'XamlShim') -c Release -f net10.0-desktop -r $rid --self-contained -p:WexPrecompile=true -o $dir -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $rid failed" }
    Get-ChildItem $dir -Recurse -Filter *.pdb | Remove-Item
    # the runtime in the output is the pinned one (the SDK decides it; this reads what was shipped)
    $deps = Get-Content -Raw (Join-Path $dir 'XamlShim.deps.json')
    $pack = "runtimepack.Microsoft.NETCore.App.Runtime.$rid/$($tools.WexDotnetRuntime)`""
    if (-not $deps.Contains($pack)) { throw "the $rid build does not carry the pinned .NET runtime $($tools.WexDotnetRuntime) (XamlShim.deps.json)" }
    # each modified library: the build took the pinned one, the compiler made its output from it now, and that is what is shipped
    foreach ($u in $unoDlls) {
        $taken = (Get-FileHash (Join-Path $wex "XamlShim\bin\Release\net10.0-desktop\$rid\$($u.Include)") -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($taken -ne $u.Sha256) { throw "the $rid build took $($u.Include) $taken, not the pinned modified one $($u.Sha256)" }
        $compiled = Join-Path $obj "R2R\$($u.Include)"
        if (-not (Test-Path $compiled)) { throw "no precompiled $($u.Include) for $rid" }
        if ((Get-FileHash $compiled -Algorithm SHA256).Hash -ne (Get-FileHash (Join-Path $dir $u.Include) -Algorithm SHA256).Hash) { throw "the $rid build ships another $($u.Include) than the one it compiled" }
    }
    python -I (Join-Path $PSScriptRoot 'check_precompiled.py') $dir @($unoDlls | ForEach-Object { Join-Path $unoUiCache $_.Include })
    if ($LASTEXITCODE -ne 0) { throw "the $rid build is not precompiled as a whole" }
    # uno.icu-win has win-x64 and win-arm64 libraries only
    if ($rid -eq 'win-x86') { Copy-Item (Join-Path $icu 'icuuc77.dll'), (Join-Path $icu 'icudt77.dll') $dir }
    # NOTICE.txt from the packages of this build (the same packages for both; written once, from the first restore)
    if (-not (Test-Path $notice)) {
        python -I (Join-Path $PSScriptRoot 'collect_notices.py') (Join-Path $wex 'XamlShim\obj\project.assets.json') $nuget $notice
        if ($LASTEXITCODE -ne 0) { throw 'collect_notices failed' }
    }
    # the classes the component serves, written by the component itself (the host runs both architectures)
    $list = Join-Path $dir 'classes.txt'
    $p = Start-Process -FilePath (Join-Path $dir 'XamlShim.exe') -ArgumentList '--classes', "`"$list`"" -Wait -PassThru -NoNewWindow
    if ($p.ExitCode -ne 0 -or -not (Test-Path $list)) { throw "XamlShim --classes failed ($rid)" }
    # the self-test of what is about to be packed; its result file stays outside the component
    $test = Join-Path $work "selftest-$rid.txt"
    $before = @{}
    Get-ChildItem $dir -Recurse -File | ForEach-Object { $before[$_.FullName] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    $p = Start-Process -FilePath (Join-Path $dir 'XamlShim.exe') -ArgumentList '--selftest', "`"$test`"" -Wait -PassThru -NoNewWindow
    if (-not (Test-Path $test)) { throw "XamlShim --selftest wrote no result ($rid, exit code $($p.ExitCode))" }
    $result = Get-Content $test | Select-Object -Last 1
    if ($p.ExitCode -ne 0 -or $result -notmatch '^[1-9]\d* ok, 0 failed$') {
        Get-Content $test | Where-Object { $_ -notmatch '^ok ' } | Select-Object -First 40 | ForEach-Object { Write-Host $_ }
        throw "XamlShim --selftest failed ($rid, exit code $($p.ExitCode)): $result"
    }
    # the test must leave the component as it was: no file added, removed or changed
    $after = @{}
    Get-ChildItem $dir -Recurse -File | ForEach-Object { $after[$_.FullName] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    $touched = @($after.Keys | Where-Object { $before[$_] -ne $after[$_] }) + @($before.Keys | Where-Object { -not $after.ContainsKey($_) })
    if ($touched) { throw "the self-test added, removed or changed files of the component ($rid): $($touched -join ', ')" }
    $selftests[$rid] = $result
}
$classes = Read-Text (Join-Path $work 'win-x64\XamlShim\classes.txt')
if ($classes -ne (Read-Text (Join-Path $work 'win-x86\XamlShim\classes.txt'))) { throw 'the architectures serve different classes' }

# 2. licences: Apache-2.0 for XamlShim, NOTICE.txt (above) for the third-party software
$license = Join-Path $OutDir 'LICENSE.txt'
Write-Text $license ((Read-Text (Join-Path $repo 'License.md')) + "`n")
Write-Text (Join-Path $OutDir 'TERMS.txt') ((@(
    "Terms of XamlShim $Version (UWP XAML support for WineExplorer): the Apache License 2.0, under which XamlShim is distributed, followed by the licences of the third-party software it contains.",
    '',
    (Read-Text $license),
    '',
    (Read-Text $notice)
) -join "`n") + "`n")

# 3. the archives: standard '/' entry names, fixed timestamps
$zips = @()
foreach ($rid in $rids) {
    $dir = Join-Path $work "$rid\XamlShim"
    Copy-Item $license (Join-Path $dir 'LICENSE.txt')
    Copy-Item $notice (Join-Path $dir 'NOTICE.txt')
    $bits = if ($rid -eq 'win-x86') { '32-bit' } else { '64-bit' }
    $view = if ($rid -eq 'win-x86') { 'the 32-bit registry view (Wow6432Node)' } else { 'the 64-bit registry view' }
    $icuLine = if ($rid -eq 'win-x86') { 'ICU 77.1 (icuuc77.dll, icudt77.dll): built from the official source release with packaging/build-icu.ps1.' } else { $null }
    Write-Text (Join-Path $dir 'README.txt') ((@(
        "XamlShim $Version ($rid): Windows.UI.Xaml on the Uno Platform, for $bits UWP applications on Wine (WineExplorer).",
        '',
        "Source: https://github.com/zcomputerwiz/uno-uwp, commit $Commit, folder wex/",
        'Licence: Apache License 2.0 (LICENSE.txt); third-party software and its licences: NOTICE.txt.',
        $unoUiLine
    ) + @($icuLine | Where-Object { $_ }) + @(
        '',
        "Wine's windows.ui.xaml.dll loads this directory when HKLM\Software\Wine\Xaml ComponentPath, in $view, names it,",
        'for the classes in classes.txt registered to windows.ui.xaml.dll. WineExplorer setup installs and registers it.'
    ) -join "`n") + "`n")
    $zipName = "xamlshim-$Version-$rid.zip"
    $zip = Join-Path $OutDir $zipName
    if (Test-Path $zip) { Remove-Item $zip }
    python -I (Join-Path $PSScriptRoot 'zipdir.py') $dir $zip
    if ($LASTEXITCODE -ne 0) { throw "zip $rid failed" }
    $zips += $zipName
}

# 4. hashes and the release description
$assets = $zips + @('TERMS.txt', 'LICENSE.txt', 'NOTICE.txt')
$sums = @()
$table = @('| File | Size (bytes) | SHA-256 |', '|---|---|---|')
foreach ($name in $assets) {
    $path = Join-Path $OutDir $name
    $sha = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums += "$sha  $name"
    $table += "| $name | $((Get-Item $path).Length) | $sha |"
}
Write-Text (Join-Path $OutDir 'SHA256SUMS') (($sums -join "`n") + "`n")
$intro = if ($NotesFile -and (Test-Path $NotesFile) -and (Read-Text $NotesFile)) { Read-Text $NotesFile } else {
    "XamlShim $Version (win-x64, win-x86): ``Windows.UI.Xaml`` on the Uno Platform, for UWP applications on Wine (WineExplorer)." }
Write-Text (Join-Path $OutDir 'notes.md') ((@(
    $intro,
    '',
    "Source: folder ``wex/`` at commit $Commit. The win-x86 archive carries ICU 77.1 built from the official source",
    'release (`wex/packaging/build-icu.ps1`), as uno.icu builds its win-x64 libraries.',
    '',
    $unoUiLine,
    '',
    'The managed libraries are precompiled (ReadyToRun) from the assemblies named here, with the .NET SDK''s compiler; the IL is unchanged.',
    "Built with the .NET SDK $sdk, runtime $($tools.WexDotnetRuntime); generated ABI ``Abi.g.cs`` SHA-256 $($tools.WexAbiSha256)",
    "(``wex/packaging/tools.pin.props``). Self-test of the packed components: win-x64 $($selftests['win-x64']); win-x86 $($selftests['win-x86']).",
    '',
    'Licence: Apache License 2.0 (`LICENSE.txt`); third-party software and its licences, including the .NET runtime,',
    'SkiaSharp, HarfBuzz and ICU: `NOTICE.txt`. WineExplorer setup shows `TERMS.txt` before it downloads the component.',
    ''
) + $table -join "`n") + "`n")
foreach ($rid in $rids) { "${rid}: self-test $($selftests[$rid])" }
foreach ($rid in $rids) { "${rid}: classes $((Get-Content (Join-Path $work "$rid\XamlShim\classes.txt")).Count), files $((Get-ChildItem (Join-Path $work "$rid\XamlShim") -Recurse -File).Count)" }
Remove-Item $work -Recurse -Force
Get-Content (Join-Path $OutDir 'SHA256SUMS')
Set-Location $origin
