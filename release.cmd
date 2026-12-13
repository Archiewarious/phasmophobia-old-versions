@echo off
rem Prepares a release: builds the exe, runs the tests, puts PhasmoLauncher.exe and PhasmoLauncher.exe.sha256 into dist\.
rem It publishes nothing: the tag and the GitHub release are made by hand with the commands it prints at the end.
rem The launcher's updater downloads both files from the latest release and compares the hash before replacing itself.
rem Arguments go to the tests (for example --table and --save-source).
setlocal enabledelayedexpansion
chcp 65001 >nul
cd /d "%~dp0"
call tests\run-tests.cmd %* || (
  echo Тесты не прошли, релиз не готовится.
  exit /b 1
)
rem absolute paths from here: after the tests the shell may stand in tests\
if not exist "%~dp0dist" mkdir "%~dp0dist"
call "%~dp0build.cmd" "%~dp0dist\PhasmoLauncher.exe" || exit /b 1
set "HASH="
for /f "skip=1 delims=" %%h in ('certutil -hashfile "%~dp0dist\PhasmoLauncher.exe" SHA256') do if not defined HASH set "HASH=%%h"
set "HASH=!HASH: =!"
if not "!HASH:~63,1!"=="" if "!HASH:~64,1!"=="" goto hashok
echo Не удалось посчитать SHA-256: !HASH!
exit /b 1
:hashok
call :lower
> "%~dp0dist\PhasmoLauncher.exe.sha256" echo !HASH!  PhasmoLauncher.exe
for /f "tokens=2 delims=()" %%v in ('findstr /c:"AssemblyInformationalVersion" "%~dp0src\Program.cs"') do set "VER=%%~v"
echo.
echo Готово: dist\PhasmoLauncher.exe и dist\PhasmoLauncher.exe.sha256 (версия !VER!)
echo SHA-256: !HASH!
echo.
echo Дальше вручную:
echo   git tag v!VER!
echo   git push origin main v!VER!
echo   gh release create v!VER! dist\PhasmoLauncher.exe dist\PhasmoLauncher.exe.sha256 --title "v!VER!" --notes-file ^<файл с описанием^>
exit /b 0

:lower
for %%c in (a b c d e f) do set "HASH=!HASH:%%c=%%c!"
exit /b 0
