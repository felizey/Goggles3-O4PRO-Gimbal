@echo off
setlocal
set "compiler=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "target=%~dp0..\SbusMonitor.exe"
if not "%~1"=="" set "target=%~1"
"%compiler%" /nologo /codepage:65001 /target:winexe /optimize+ /out:"%target%" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "%~dp0MonitorForm.cs" "%~dp0Protocol.cs" "%~dp0PoseView.cs" "%~dp0Theme.cs" "%~dp0UiPreferences.cs" "%~dp0MonitorIo.cs"
exit /b %errorlevel%
