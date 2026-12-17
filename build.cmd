@echo off
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
  echo System C# compiler was not found.
  exit /b 1
)

"%CSC%" /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ ^
  /win32manifest:app.manifest ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Management.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Security.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:System.Web.Extensions.dll ^
  /out:ShadowDesk.exe ShadowDesk.cs Glpi.cs

if errorlevel 1 exit /b 1
start "" /wait ShadowDesk.exe --self-test
if errorlevel 1 (
  echo Self-test failed.
  exit /b 1
)
echo Built and tested: ShadowDesk.exe
