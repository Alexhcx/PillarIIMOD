@echo off
REM PoE2PerfFix  Copyright (C) 2026  Alexhcx
REM     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
REM     This is free software, and you are welcome to redistribute it
REM     under certain conditions.

setlocal
set "GAMEDIR=D:\SteamLibrary\steamapps\common\Pillars of Eternity II"
set "BOOTCFG=%GAMEDIR%\PillarsOfEternityII_Data\boot.config"
set "BOOTBAK=%GAMEDIR%\PillarsOfEternityII_Data\boot.config.bak"

echo Removendo PoE2PerfFix e BepInEx de "%GAMEDIR%"...
if exist "%GAMEDIR%\BepInEx" rmdir /S /Q "%GAMEDIR%\BepInEx"
if exist "%GAMEDIR%\winhttp.dll" del /F /Q "%GAMEDIR%\winhttp.dll"
if exist "%GAMEDIR%\doorstop_config.ini" del /F /Q "%GAMEDIR%\doorstop_config.ini"
if exist "%GAMEDIR%\.doorstop_version" del /F /Q "%GAMEDIR%\.doorstop_version"
if exist "%GAMEDIR%\changelog.txt" del /F /Q "%GAMEDIR%\changelog.txt"

if exist "%BOOTBAK%" (
  copy /Y "%BOOTBAK%" "%BOOTCFG%" >nul
  del /F /Q "%BOOTBAK%"
  echo [OK] boot.config restaurado a partir do backup original.
)

echo [OK] Desinstalacao concluida.
pause
endlocal
