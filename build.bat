@echo off
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /out:NightDim.exe /resource:donate_qr.png,donate_qr.png /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll NightDim.cs
if errorlevel 1 (echo build failed & pause & exit /b 1)
echo build ok: NightDim.exe
pause
