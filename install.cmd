@echo off
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (echo The Windows .NET Framework C# compiler was not found. & pause & exit /b 1)
:choose_output
set "OUTPUT=%~dp0dist\source-%RANDOM%-%RANDOM%"
if exist "%OUTPUT%" goto choose_output
mkdir "%OUTPUT%" || exit /b 1
"%CSC%" /nologo /optimize /platform:anycpu /target:winexe /main:EchoAwake /win32manifest:"%~dp0app.manifest" /out:"%OUTPUT%\EchoAwake.exe" "%~dp0EchoAwake.cs" "%~dp0BluetoothResync.cs" "%~dp0ResyncControl.cs" "%~dp0UserStorage.cs" "%~dp0AssemblyInfo.cs"
if errorlevel 1 goto failed
"%CSC%" /nologo /optimize /platform:anycpu /target:winexe /main:EchoAwakeSetup /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /win32manifest:"%~dp0app.manifest" /resource:"%OUTPUT%\EchoAwake.exe",Application /resource:"%~dp0LICENSE",License /out:"%OUTPUT%\EchoAwake-Setup.exe" "%~dp0EchoAwake.cs" "%~dp0BluetoothResync.cs" "%~dp0ResyncControl.cs" "%~dp0UserStorage.cs" "%~dp0Setup.cs" "%~dp0AssemblyInfo.cs"
if errorlevel 1 goto failed
if /I "%~1"=="--build-only" goto build_only
start "" /wait "%OUTPUT%\EchoAwake-Setup.exe" %*
exit /b %errorlevel%
:build_only
echo Built installer: "%OUTPUT%\EchoAwake-Setup.exe"
exit /b 0
:failed
echo Could not build EchoAwake Setup. No installation changes were made.
pause
exit /b 1
