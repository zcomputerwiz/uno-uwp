# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# pwsh 7: the public runtime classes of Windows.UI.Xaml (Windows SDK metadata) that Uno has and the shim does not offer;
# with -Prefix Microsoft.UI.Xaml. and -WinMd winui2\build\merged\Microsoft.UI.Xaml.winmd those of WinUI 2;
# with -Prefix Windows.UI.Composition. -UnoPrefix Microsoft.UI.Composition. and Uno.UI.Composition.dll those of composition
param([Parameter(Mandatory)][string]$UnoDll,
      [string]$WinMd = 'C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd', [Parameter(Mandatory)][string]$Out,
      [string]$Prefix = 'Windows.UI.Xaml.', [string]$UnoPrefix = 'Microsoft.UI.Xaml.')
function Read-Types([string]$File, [string]$Prefix) {
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($File))
    $r = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    foreach ($h in $r.TypeDefinitions) {
        $t = $r.GetTypeDefinition($h)
        $ns = $r.GetString($t.Namespace)
        if (-not "$ns.".StartsWith($Prefix)) { continue }
        $a = [int]$t.Attributes
        $base = if ($t.BaseType.IsNil) { '' } elseif ($t.BaseType.Kind -eq 'TypeReference') { $b = $r.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$t.BaseType); $r.GetString($b.Namespace) + '.' + $r.GetString($b.Name) } else { 'local' }
        $attrs = foreach ($c in $t.GetCustomAttributes()) {
            $k = $r.GetCustomAttribute($c).Constructor
            if ($k.Kind -eq 'MemberReference') { $p = $r.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$k).Parent; if ($p.Kind -eq 'TypeReference') { $r.GetString($r.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$p).Name) } }
            elseif ($k.Kind -eq 'MethodDefinition') { $r.GetString($r.GetTypeDefinition($r.GetMethodDefinition([Reflection.Metadata.MethodDefinitionHandle]$k).GetDeclaringType()).Name) }
        }
        [pscustomobject]@{ Name = "$ns." + $r.GetString($t.Name); Public = ($a -band 7) -eq 1; Interface = ($a -band 0x20) -ne 0; Base = $base; Attrs = @($attrs) }
    }
    $pe.Dispose()
}
$win = Read-Types $WinMd $Prefix | Where-Object { $_.Public -and -not $_.Interface -and $_.Base -notin 'System.Enum', 'System.ValueType', 'System.MulticastDelegate', 'System.Attribute' }
$uno = @{}; Read-Types $UnoDll $UnoPrefix | Where-Object Public | ForEach-Object { $uno[$_.Name] = $_ }
$have = Get-Content "$PSScriptRoot\classes.txt" | Where-Object { $_ -like "$Prefix*" }
$rows = foreach ($c in $win) {
    if ($c.Name -in $have) { continue }
    $u = $uno[$UnoPrefix + $c.Name.Substring($Prefix.Length)]
    $made = [bool]($c.Attrs -match 'ActivatableAttribute|StaticAttribute|ComposableAttribute')
    "$(if (-not $u) { 'not-in-uno' } elseif ($u.Attrs -contains 'NotImplementedAttribute') { 'uno-stub' } else { 'uno-has' })`t$(if ($made) { 'made-by-app' } else { 'given-only' })`t$($c.Name)"
}
$rows | Sort-Object | Set-Content $Out
"Windows classes $($win.Count), offered $(@($win | Where-Object Name -in $have).Count), missing $($rows.Count)"
$rows | Group-Object { ($_ -split "`t")[0, 1] -join ' ' } | Sort-Object Name | ForEach-Object { "$($_.Count) $($_.Name)" }
