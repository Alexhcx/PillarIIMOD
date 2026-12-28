# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Pillars of Eternity II"
)

# Run in a fresh PowerShell process after build.ps1. No Unity player or save required.
$ErrorActionPreference = "Stop"
$managed = Join-Path $GameDir "PillarsOfEternityII_Data\Managed"
$null = [Reflection.Assembly]::LoadFrom((Join-Path $managed "Assembly-CSharp.dll"))
$plugin = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot "..\dist\PoE2PerfFix.dll"))
$cleanup = $plugin.GetType("PoE2PerfFix.WeakRegistry", $true)
$registry = [Onyx.OnyxObject].GetField("s_allObjects", "NonPublic,Static").GetValue($null)
$purge = $cleanup.GetMethod("Purge", [type[]]@($registry.GetType()))
$tracked = [Collections.Generic.List[WeakReference]]::new()
$compact = $cleanup.GetMethod("Purge", [type[]]@($tracked.GetType()))

function Add-TemporaryObjects {
    param([int]$Count)
    for ($i = 0; $i -lt $Count; $i++) {
        $obj = [Onyx.OnyxObject]::new()
        $tracked.Add([WeakReference]::new($obj))
    }
}

$first = [Onyx.OnyxObject]::new()
$firstId = $first.GetUniqueID()
$tracked.Add([WeakReference]::new($first))
Add-TemporaryObjects 10000
$last = [Onyx.OnyxObject]::new()
$last.ChangeUniqueID([guid]::NewGuid())
$lastId = $last.GetUniqueID()
$tracked.Add([WeakReference]::new($last))

[GC]::Collect()
[GC]::WaitForPendingFinalizers()
$before = $registry.Count
$removed = $purge.Invoke($null, (, $registry))
$compacted = $compact.Invoke($null, (, $tracked))
if ($removed -ne ($before - 2) -or $registry.Count -ne 2 -or $compacted -ne 10000) {
    throw "Unexpected counts: before=$before removed=$removed remaining=$($registry.Count) compacted=$compacted"
}
if ([Onyx.OnyxObject]::FindObjectByID($firstId) -ne $first -or
    [Onyx.OnyxObject]::FindObjectByID($lastId) -ne $last -or
    $tracked.Count -ne 2 -or $tracked[0].Target -ne $first -or $tracked[1].Target -ne $last) {
    throw "Live object identity or manager order changed."
}
if ($purge.Invoke($null, (, $registry)) -ne 0 -or $compact.Invoke($null, (, $tracked)) -ne 0) {
    throw "Second sweep must have no effect."
}
Write-Host "PASS: Onyx IDs before=$before removed=$removed live=$($registry.Count); manager references removed=$compacted"
