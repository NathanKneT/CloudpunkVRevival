@echo off
rem One-click install of Cloudpunk VRevival: finds Cloudpunk in your Steam libraries, installs BepInEx 6 if needed
rem (it asks before downloading) and copies the mod. Same as running install.ps1.
rem Started from inside the zip, Windows only unpacks this file: the script next to it is missing.
if not exist "%~dp0install.ps1" (
    echo Extract the whole zip first, then double-click this file in the extracted folder.
    echo.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
