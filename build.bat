@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /out:MouseSarj.exe MouseSarj.cs
if errorlevel 1 (
  echo.
  echo MouseSarj.exe olusturulamadi. ZIP ayiklandi mi? Mouse Sarj acik mi?
  pause
  exit /b 1
)
