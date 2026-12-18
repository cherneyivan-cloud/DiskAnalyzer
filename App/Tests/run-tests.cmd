@echo off
rem Run DiskAnalyzer duplicate-comparison tests (size + CRC32 + byte-by-byte check).
rem Compiles Core.cs and Tests\TestDuplicateComparison.cs into a temporary exe and runs it.
setlocal
chcp 65001 >nul
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe from .NET Framework 4.x not found.
  exit /b 1
)
set OUT=%TEMP%\DiskAnalyzerDuplicateTests-%RANDOM%.exe
"%CSC%" /nologo /target:exe /optimize+ /platform:anycpu /codepage:65001 ^
  /r:System.dll /r:System.Core.dll /r:Microsoft.VisualBasic.dll ^
  /out:"%OUT%" "%~dp0TestDuplicateComparison.cs" "%~dp0..\Core.cs"
if errorlevel 1 (
  echo Build of tests failed.
  exit /b 1
)
"%OUT%"
set RC=%ERRORLEVEL%
del "%OUT%" >nul 2>&1
exit /b %RC%
