@echo off
setlocal
if exist "%LOCALAPPDATA%\Programs\EchoAwake\EchoAwake-Setup.exe" (
    start "" /wait "%LOCALAPPDATA%\Programs\EchoAwake\EchoAwake-Setup.exe" --uninstall
    exit /b
)
call "%~dp0install.cmd" --uninstall
exit /b %errorlevel%
