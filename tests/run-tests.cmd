@echo off
rem Builds and runs the tests. They don't touch the game save or registry: they work on a copy and on HKCU\Software\PhasmoLauncherTest.
rem Arguments go to Tests.exe: --work <folder>  --screenshots <folder>  --only <part of a test name>
setlocal
chcp 65001 >nul
cd /d "%~dp0"
if not exist bin mkdir bin
rem own exe copy right in bin: PhasmoLauncher.exe in the launcher folder may be locked by an open window
call ..\build.cmd "%~dp0bin\PhasmoLauncher.exe" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
"%CSC%" /nologo /target:exe /platform:anycpu /warn:4 /warnaserror+ /codepage:65001 /out:bin\Tests.exe ^
  /r:bin\PhasmoLauncher.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  Tests.cs TestsSave.cs TestsVoice.cs TestsSteam.cs TestsProfile.cs
if errorlevel 1 exit /b 1
rem two game stubs (no window) for the end-to-end session and shim tests
if not exist bin\stub-old mkdir bin\stub-old
if not exist bin\stub-cur mkdir bin\stub-cur
"%CSC%" /nologo /target:winexe /warnaserror+ /codepage:65001 /out:bin\stub-old\Phasmophobia.exe Stub.cs || exit /b 1
copy /y bin\stub-old\Phasmophobia.exe bin\stub-cur\ >nul
bin\Tests.exe %*
