@echo off
cd /d "%~dp0"
if not exist app mkdir app
if not exist test mkdir test
set cc=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%cc%" set cc=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set opt=/nologo /optimize+ /codepage:65001 /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
if /I "%1"=="test" goto test
"%cc%" %opt% /target:winexe /platform:x64 /win32icon:app.ico /win32manifest:manifest.xml /out:app\NovelLite.exe lib\*.cs src\*.cs
exit /b %errorlevel%
:test
"%cc%" %opt% /main:Tests /out:test\Tests.exe lib\*.cs src\*.cs test\*.cs
exit /b %errorlevel%

