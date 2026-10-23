@echo off
setlocal
set "SCRIPT_DIR=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%prepare-redist.ps1"
if errorlevel 1 (
    echo ERROR: Could not prepare the BepInEx redistributable files.
    exit /b 1
)
exit /b 0
