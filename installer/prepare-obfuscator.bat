@echo off
setlocal
set "SCRIPT_DIR=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%prepare-obfuscator.ps1"
if errorlevel 1 (
    echo ERROR: Could not prepare ConfuserEx.
    exit /b 1
)
exit /b 0
