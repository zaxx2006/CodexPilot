@echo off
setlocal
cd /d "%~dp0"
set "fx=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fx%\csc.exe" set "fx=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%fx%\csc.exe" exit /b 2
set "opts=/nologo /codepage:65001 /optimize+ /platform:anycpu /r:System.Security.dll,Microsoft.CSharp.dll,System.Xaml.dll,System.Web.Extensions.dll,System.Windows.Forms.dll,System.Drawing.dll,System.Net.Http.dll /r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll /resource:src\Main.xaml,Main.xaml /resource:src\relay-payment.jpg,RelayPayment.jpg"
if /i "%1"=="test" goto test
if /i "%1"=="check" goto check
"%fx%\csc.exe" %opts% /lib:"%fx%\WPF" /target:winexe /main:CodexPilot.Program /out:CodexPilot.exe /win32icon:src\pilot.ico /win32manifest:src\app.manifest src\*.cs tools\Check.cs
exit /b %errorlevel%
:check
"%fx%\csc.exe" %opts% /lib:"%fx%\WPF" /target:exe /main:CodexPilot.CheckApp /out:Check.exe src\*.cs tools\Check.cs
exit /b %errorlevel%
:test
"%fx%\csc.exe" %opts% /lib:"%fx%\WPF" /target:exe /main:CodexPilot.Tests /out:tests\Checks.exe src\*.cs tools\Check.cs tests\Checks.cs
if errorlevel 1 exit /b 1
tests\Checks.exe %2 %3
exit /b %errorlevel%
