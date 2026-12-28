@echo off
REM PoE2PerfFix  Copyright (C) 2026  Alexhcx
REM     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
REM     This is free software, and you are welcome to redistribute it
REM     under certain conditions.

setlocal
set "ROOT=%~dp0"
set "GAMEDIR=D:\SteamLibrary\steamapps\common\Pillars of Eternity II"
set "UNITYREF=%GAMEDIR%\PillarsOfEternityII_Data\Managed"
set "BEPCORE=%ROOT%vendor\BepInEx\BepInEx\core"
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if not exist "%ROOT%dist" mkdir "%ROOT%dist"

"%CSC%" /nologo /target:library /optimize+ /warn:4 ^
  /out:"%ROOT%dist\PoE2PerfFix.dll" ^
  /r:"%BEPCORE%\BepInEx.dll" ^
  /r:"%BEPCORE%\0Harmony.dll" ^
  /r:"%UNITYREF%\Assembly-CSharp.dll" ^
  /r:"%UNITYREF%\OEIFormats.dll" ^
  /r:"%UNITYREF%\UnityEngine.dll" ^
  /r:"%UNITYREF%\UnityEngine.CoreModule.dll" ^
  /r:"%UNITYREF%\UnityEngine.IMGUIModule.dll" ^
  /r:"%UNITYREF%\UnityEngine.InputLegacyModule.dll" ^
  /r:"%UNITYREF%\UnityEngine.TextRenderingModule.dll" ^
  "%ROOT%src\MonoGcNative.cs" ^
  "%ROOT%src\GameReflector.cs" ^
  "%ROOT%src\WeakRegistry.cs" ^
  "%ROOT%src\PerfPatches.cs" ^
  "%ROOT%src\HotPathPatches.cs" ^
  "%ROOT%src\UiAndAbilityPatches.cs" ^
  "%ROOT%src\OnyxProfiler.cs" ^
  "%ROOT%src\SelectionCircleToggle.cs" ^
  "%ROOT%src\VisualFixes.cs" ^
  "%ROOT%src\InputFilter.cs" ^
  "%ROOT%src\InactivePartyXpFix.cs" ^
  "%ROOT%src\TelemetryCsv.cs" ^
  "%ROOT%src\TelemetryMonitor.cs" ^
  "%ROOT%src\Plugin.cs"

if errorlevel 1 (
  echo [ERRO] Falha na compilacao.
  exit /b 1
)
echo [OK] Compilado: %ROOT%dist\PoE2PerfFix.dll
endlocal
