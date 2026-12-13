@echo off
setlocal
pushd "%~dp0"
set "compiler=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%compiler%" /nologo /target:winexe /optimize+ /codepage:65001 /out:CodexMeter.exe /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll Quota.cs Meter.cs Usage.cs
if errorlevel 1 (popd & exit /b 1)
"%compiler%" /nologo /target:winexe /optimize+ /codepage:65001 /out:CodexMeter-Setup.exe /resource:CodexMeter.exe,CodexMeter.exe /r:Microsoft.CSharp.dll /r:System.Windows.Forms.dll Setup.cs
set "rc=%errorlevel%"
popd
exit /b %rc%
