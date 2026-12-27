# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
# check-members.ps1 -Package DLL -Own DLL: every member of the package's library that another assembly can use (public, protected and internal types,
# methods and fields, by name and signature) is still in our build of it. The package's other libraries use Uno's internals and stay the package's own:
# a member that is gone or has another signature would show only at run time, as a MissingMethodException. Lists what is missing; exit code 1 then.
# Names that the compiler (anything with '<') and Uno's XAML generator make (they carry a hash of the build's path) are left out: nobody outside refers to
# them. Needs PowerShell 7.
#Requires -Version 7
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Own)
$ErrorActionPreference = 'Stop'
Add-Type -ReferencedAssemblies System.Reflection.Metadata, System.Collections.Immutable, System.Collections, System.Runtime, System.Linq, System.Reflection.Primitives -TypeDefinition @'
using System; using System.Collections.Generic; using System.Collections.Immutable; using System.IO; using System.Linq; using System.Reflection; using System.Reflection.Metadata; using System.Reflection.PortableExecutable;
public sealed class WexNames : ISignatureTypeProvider<string, object>
{
    public string GetArrayType(string e, ArrayShape s) => e + "[" + s.Rank + "]";
    public string GetByReferenceType(string e) => e + "&";
    public string GetFunctionPointerType(MethodSignature<string> s) => "fn(" + string.Join(",", s.ParameterTypes) + ")" + s.ReturnType;
    public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
    public string GetGenericMethodParameter(object c, int i) => "!!" + i;
    public string GetGenericTypeParameter(object c, int i) => "!" + i;
    public string GetModifiedType(string m, string t, bool r) => t + (r ? " modreq " : " modopt ") + m;
    public string GetPinnedType(string e) => e;
    public string GetPointerType(string e) => e + "*";
    public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
    public string GetSZArrayType(string e) => e + "[]";
    public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => r.GetTypeSpecification(h).DecodeSignature(this, c);
    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k)
    {
        var t = r.GetTypeDefinition(h); var o = t.GetDeclaringType();
        return o.IsNil ? Full(r.GetString(t.Namespace), r.GetString(t.Name)) : GetTypeFromDefinition(r, o, k) + "/" + r.GetString(t.Name);
    }
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k)
    {
        var t = r.GetTypeReference(h);
        return t.ResolutionScope.Kind == HandleKind.TypeReference ? GetTypeFromReference(r, (TypeReferenceHandle)t.ResolutionScope, k) + "/" + r.GetString(t.Name) : Full(r.GetString(t.Namespace), r.GetString(t.Name));
    }
    static string Full(string n, string t) => n.Length == 0 ? t : n + "." + t;

    public static HashSet<string> Members(string file)
    {
        using var pe = new PEReader(File.OpenRead(file)); var r = pe.GetMetadataReader(); var n = new WexNames(); var all = new HashSet<string>();
        foreach (var h in r.TypeDefinitions)
        {
            var type = n.GetTypeFromDefinition(r, h, 0); var t = r.GetTypeDefinition(h);
            if (type.Contains('<') || (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPrivate) continue;
            all.Add("type " + type);
            foreach (var m in t.GetMethods())
            {
                var d = r.GetMethodDefinition(m); var name = r.GetString(d.Name); var access = d.Attributes & MethodAttributes.MemberAccessMask;
                if (name.Contains('<') || access <= MethodAttributes.Private) continue;
                var s = d.DecodeSignature(n, null);
                all.Add((d.Attributes.HasFlag(MethodAttributes.Static) ? "static " : "") + s.ReturnType + " " + type + "::" + name + (s.GenericParameterCount > 0 ? "`" + s.GenericParameterCount : "") + "(" + string.Join(",", s.ParameterTypes) + ")");
            }
            foreach (var f in t.GetFields())
            {
                var d = r.GetFieldDefinition(f); var name = r.GetString(d.Name); var access = d.Attributes & FieldAttributes.FieldAccessMask;
                if (name.Contains('<') || access <= FieldAttributes.Private) continue;
                all.Add((d.Attributes.HasFlag(FieldAttributes.Static) ? "static " : "") + d.DecodeSignature(n, null) + " " + type + "::" + name);
            }
        }
        return all;
    }
}
'@
$theirs = [WexNames]::Members((Resolve-Path -LiteralPath $Package).Path); $ours = [WexNames]::Members((Resolve-Path -LiteralPath $Own).Path)
if ($theirs.Count -lt 100) { throw "$Package has only $($theirs.Count) members: it was not read" }
$missing = @($theirs | Where-Object { -not $ours.Contains($_) -and $_ -notmatch '_[0-9a-f]{32}' } | Sort-Object)
"$(Split-Path -Leaf $Own): $($theirs.Count) members of the package's library, $($missing.Count) missing in ours, $(@($ours | Where-Object { -not $theirs.Contains($_) }).Count) added"
if ($missing) { $missing | Select-Object -First 20 | ForEach-Object { "  missing: $($_.Substring(0, [Math]::Min(200, $_.Length)))" }; exit 1 }
exit 0
