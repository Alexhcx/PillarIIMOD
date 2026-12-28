# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

# Exercise the compiled writer without starting Unity or touching a player's logs.
$ErrorActionPreference = "Stop"
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot "..\dist\PoE2PerfFix.dll"))
$method = $assembly.GetType("PoE2PerfFix.TelemetryCsv", $true).GetMethod("Append")
$append = $method.CreateDelegate([Action[string,string,long]])
$folder = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())))
$path = Join-Path $folder.FullName "test.csv"
$previous = Join-Path $folder.FullName "test.previous.csv"

function Write-Sample([string]$row, [long]$limit) {
    $append.Invoke($path, "$row`r`n", $limit)
}

try {
    Write-Sample "first" 4096
    $header = [IO.File]::ReadAllLines($path)[0]
    if ($header.Split(',').Length -ne 44) { throw "Unexpected telemetry columns" }
    $limit = (Get-Item $path).Length + [Text.Encoding]::UTF8.GetByteCount("São`r`n")
    Write-Sample "São" $limit
    if ((Get-Item $path).Length -ne $limit -or (Test-Path $previous)) { throw "Early rotation" }

    Write-Sample "third" $limit
    if ([IO.File]::ReadAllText($previous) -ne "$header`r`nfirst`r`nSão`r`n") { throw "Lost prior rows" }
    Write-Sample "fourth" $limit
    if ([IO.File]::ReadAllText($previous) -ne "$header`r`nthird`r`n" -or
        [IO.File]::ReadAllText($path) -ne "$header`r`nfourth`r`n") { throw "Unexpected rotated contents" }

    [IO.File]::WriteAllText($path, "x" * 8192)
    Write-Sample "new" $limit
    if ((Get-Item $previous).Length -ne 8192) { throw "Oversized legacy log not preserved" }
    [IO.File]::Delete($path)
    Write-Sample "last" $limit
    if ([IO.File]::ReadAllText($path) -ne "$header`r`nlast`r`n" -or
        $folder.GetFiles().Count -ne 2) { throw "Missing header or extra files" }
    Write-Host "PASS: UTF-8 byte limit, repeated rotation, previous log, legacy upgrade and header recovery"
} finally {
    $folder.Delete($true)
}
