@echo off
setlocal
rem Builds EchoAwake from source with the C# compiler included in Windows and starts it at sign-in.
rem Extra arguments (for example --device "Kitchen") are passed to EchoAwake on every start.
set "DIR=%LOCALAPPDATA%\Programs\EchoAwake"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (echo The C# compiler from .NET Framework 4 was not found. & exit /b 1)

taskkill /im EchoAwake.exe /f >nul 2>&1
if not exist "%DIR%" mkdir "%DIR%"
"%CSC%" /nologo /optimize /target:winexe /out:"%DIR%\EchoAwake.exe" "%~dp0EchoAwake.cs" || (echo Build failed. & exit /b 1)

"%DIR%\EchoAwake.exe" --list %* | more
reg add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v EchoAwake /d "\"%DIR%\EchoAwake.exe\" --log %*" /f >nul || exit /b 1
start "" "%DIR%\EchoAwake.exe" --log %*
echo EchoAwake installed in %DIR% and running. It starts automatically when you sign in.
