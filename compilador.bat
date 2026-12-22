@echo off
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /target:winexe /out:CleanWinBar.exe /win32icon:app.ico /resource:tray.png,tray.png /lib:"%FW%\WPF" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:Microsoft.CSharp.dll CleanWinBar.cs
if exist CleanWinBar.exe (echo.& echo Pronto! Abra o CleanWinBar.exe) else (echo.& echo Erro na compilacao)
pause
