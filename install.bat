@echo off
setlocal
set "ROOT=%~dp0"
set "GAMEDIR=D:\SteamLibrary\steamapps\common\Pillars of Eternity II"
set "BOOTCFG=%GAMEDIR%\PillarsOfEternityII_Data\boot.config"
set "BOOTBAK=%GAMEDIR%\PillarsOfEternityII_Data\boot.config.bak"

if not exist "%GAMEDIR%\PillarsOfEternityII.exe" (
  echo [ERRO] Pasta do jogo nao encontrada em: %GAMEDIR%
  pause
  exit /b 1
)

if not exist "%ROOT%dist\PoE2PerfFix.dll" (
  echo [ERRO] dist\PoE2PerfFix.dll nao encontrado. Execute build.bat primeiro.
  pause
  exit /b 1
)

echo [1/3] Instalando BepInEx 5.4.23.2 x64 em "%GAMEDIR%"...
xcopy /E /I /Y "%ROOT%vendor\BepInEx\*" "%GAMEDIR%\" >nul
if errorlevel 1 (
  echo [ERRO] Falha ao copiar arquivos do BepInEx.
  pause
  exit /b 1
)

echo [2/3] Instalando PoE2PerfFix.dll em BepInEx\plugins...
if not exist "%GAMEDIR%\BepInEx\plugins" mkdir "%GAMEDIR%\BepInEx\plugins"
copy /Y "%ROOT%dist\PoE2PerfFix.dll" "%GAMEDIR%\BepInEx\plugins\PoE2PerfFix.dll" >nul

echo [3/3] Configurando GC incremental (gc-max-time-slice=3) em boot.config...
if not exist "%BOOTBAK%" (
  copy /Y "%BOOTCFG%" "%BOOTBAK%" >nul
  echo      Backup criado: boot.config.bak
)
findstr /I /C:"gc-max-time-slice=" "%BOOTCFG%" >nul
if errorlevel 1 (
  echo gc-max-time-slice=3>>"%BOOTCFG%"
  echo      Adicionado gc-max-time-slice=3 ao boot.config.
) else (
  echo      gc-max-time-slice ja configurado no boot.config.
)

echo.
echo [OK] Instalacao concluida!
echo      - Abra o jogo normalmente pela Steam.
echo      - Pressione F9 para mostrar/ocultar o HUD de telemetria.
echo      - Pressione F10 para executar limpeza manual + GC sob demanda.
echo      - Configuracao gerada apos o 1o launch em:
echo        %GAMEDIR%\BepInEx\config\com.poe2.perffix.cfg
echo      - Log CSV gerado em:
echo        %GAMEDIR%\BepInEx\PoE2PerfFix_telemetry.csv
pause
endlocal
