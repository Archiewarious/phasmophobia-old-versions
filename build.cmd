@echo off
rem Builds PhasmoLauncher.exe with the compiler that ships with Windows (.NET Framework 4.x, C# 5). Nothing to install.
rem Fonts: *.ttf files in fonts\ (with their *.txt licenses) are embedded in the exe. Without them the window uses system fonts.
rem Optional argument: where to put the exe. Tests build their own copy, since an open window locks PhasmoLauncher.exe.
setlocal enabledelayedexpansion
chcp 65001 >nul
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Не найден %CSC%
  exit /b 1
)
set "OUT=%~1"
if "%OUT%"=="" set "OUT=%~dp0PhasmoLauncher.exe"
set "RES="
for %%f in (fonts\*.ttf fonts\*.txt) do set "RES=!RES! "/resource:%%f,fonts.%%~nxf""
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ /codepage:65001 ^
  /win32manifest:app.manifest /win32icon:app.ico "/out:%OUT%" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.IO.Compression.dll /r:System.Web.Extensions.dll !RES! ^
  src\*.cs
if errorlevel 1 exit /b 1
echo Готово: %OUT%
