@echo off
rem Build DiskAnalyzer.exe (WinForms, .NET Framework 4.x, no Visual Studio needed)
setlocal
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe from .NET Framework 4.x not found.
  exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 /warn:4 ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll ^
  /win32manifest:"%~dp0app.manifest" ^
  /out:"%~dp0..\DiskAnalyzer.exe" ^
  "%~dp0Program.cs" "%~dp0Core.cs" "%~dp0Dialogs.cs" "%~dp0MainForm.cs"
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo OK: %~dp0..\DiskAnalyzer.exe
endlocal