@echo off
taskkill /im EchoAwake.exe /f >nul 2>&1
reg delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v EchoAwake /f >nul 2>&1
rem The exe may stay locked for a moment after taskkill.
timeout /t 1 /nobreak >nul
rmdir /s /q "%LOCALAPPDATA%\Programs\EchoAwake"
echo EchoAwake removed.
