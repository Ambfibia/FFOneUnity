@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if not exist ".\FFOne.exe" (
    echo Place this file next to FFOne.exe.
    pause
    exit /b 1
)
start "" ".\FFOne.exe" -force-vulkan
exit /b %errorlevel%
