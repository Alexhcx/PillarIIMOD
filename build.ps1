# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Pillars of Eternity II",
    [string]$UnityRefDir = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$bepCore = Join-Path $root "vendor\BepInEx\BepInEx\core"
if (-not (Test-Path (Join-Path $bepCore "BepInEx.dll"))) {
    throw "BepInEx core DLLs not found at $bepCore"
}

if ([string]::IsNullOrEmpty($UnityRefDir)) {
    $UnityRefDir = Join-Path $GameDir "PillarsOfEternityII_Data\Managed"
}

$outDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outDll = Join-Path $outDir "PoE2PerfFix.dll"

$srcFiles = @(
    (Join-Path $root "src\MonoGcNative.cs"),
    (Join-Path $root "src\GameReflector.cs"),
    (Join-Path $root "src\WeakRegistry.cs"),
    (Join-Path $root "src\PerfPatches.cs"),
    (Join-Path $root "src\HotPathPatches.cs"),
    (Join-Path $root "src\UiAndAbilityPatches.cs"),
    (Join-Path $root "src\OnyxProfiler.cs"),
    (Join-Path $root "src\SelectionCircleToggle.cs"),
    (Join-Path $root "src\VisualFixes.cs"),
    (Join-Path $root "src\InputFilter.cs"),
    (Join-Path $root "src\InactivePartyXpFix.cs"),
    (Join-Path $root "src\TelemetryCsv.cs"),
    (Join-Path $root "src\TelemetryMonitor.cs"),
    (Join-Path $root "src\Plugin.cs")
)

$argsList = @(
    "/nologo",
    "/target:library",
    "/optimize+",
    "/warn:4",
    "/out:$outDll",
    "/r:$bepCore\BepInEx.dll",
    "/r:$bepCore\0Harmony.dll",
    "/r:$UnityRefDir\Assembly-CSharp.dll",
    "/r:$UnityRefDir\OEIFormats.dll",
    "/r:$UnityRefDir\UnityEngine.dll",
    "/r:$UnityRefDir\UnityEngine.CoreModule.dll",
    "/r:$UnityRefDir\UnityEngine.IMGUIModule.dll",
    "/r:$UnityRefDir\UnityEngine.InputLegacyModule.dll",
    "/r:$UnityRefDir\UnityEngine.TextRenderingModule.dll"
) + $srcFiles

Write-Host "Building $outDll ..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outDll
Write-Host "SUCCESS: $($info.FullName) ($($info.Length) bytes)"
