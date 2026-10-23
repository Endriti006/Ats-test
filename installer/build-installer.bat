@echo off
setlocal EnableExtensions
set "ROOT=%~dp0.."
for %%I in ("%ROOT%") do set "ROOT=%%~fI"
set "INSTALLER=%ROOT%\installer"
set "WORK=%INSTALLER%\work"
set "SKINPREVIEW_PROJECT=%ROOT%\..\skinpreview\SkinPreview.csproj"
set "SKINPREVIEW_DLL=%ROOT%\..\skinpreview\bin\Release\net472\SkinPreview.dll"
set "SKINPREVIEW_STAGE=%INSTALLER%\staging\SkinPreview.dll"
set "OUTPUT=%ROOT%\dist"
set "ISCC="
if not defined GAME_DIR set "GAME_DIR=C:\Program Files (x86)\Hooligansgame"

if not exist "%INSTALLER%\redist\BepInEx\core\BepInEx.dll" (
    call "%INSTALLER%\prepare-redist.bat"
    if errorlevel 1 goto :fail
)

if not exist "%INSTALLER%\tools\ConfuserEx\Confuser.CLI.exe" (
    call "%INSTALLER%\prepare-obfuscator.bat"
    if errorlevel 1 goto :fail
)

if exist "%WORK%" powershell.exe -NoProfile -Command "Remove-Item -LiteralPath '%WORK%' -Recurse -Force"
if errorlevel 1 goto :fail
if exist "%INSTALLER%\obfuscated" powershell.exe -NoProfile -Command "Remove-Item -LiteralPath '%INSTALLER%\obfuscated' -Recurse -Force"
if errorlevel 1 goto :fail
if not exist "%OUTPUT%" mkdir "%OUTPUT%"

dotnet build "%ROOT%\HooligansBot.csproj" -c Release -p:DefineConstants=LICENSE -p:GameDir="%GAME_DIR%" -p:OutputPath="%WORK%\bin\\" -p:BaseIntermediateOutputPath="%WORK%\obj\\" -p:MSBuildProjectExtensionsPath="%WORK%\obj\\"
if errorlevel 1 goto :fail

if not exist "%SKINPREVIEW_PROJECT%" (
    echo ERROR: SkinPreview project was not found at "%SKINPREVIEW_PROJECT%".
    goto :fail
)

dotnet build "%SKINPREVIEW_PROJECT%" -c Release -p:DefineConstants=LICENSE -p:GameDir="%GAME_DIR%"
if errorlevel 1 goto :fail
if not exist "%SKINPREVIEW_DLL%" (
    echo ERROR: SkinPreview build did not produce "%SKINPREVIEW_DLL%".
    goto :fail
)

if not exist "%INSTALLER%\staging" mkdir "%INSTALLER%\staging"
copy /Y "%SKINPREVIEW_DLL%" "%SKINPREVIEW_STAGE%" >nul
if errorlevel 1 goto :fail

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%INSTALLER%\prepare-references.ps1"
if errorlevel 1 goto :fail

pushd "%INSTALLER%"
tools\ConfuserEx\Confuser.CLI.exe HooligansBot.crproj
if errorlevel 1 (
    popd
    goto :fail
)
tools\ConfuserEx\Confuser.CLI.exe SkinPreview.crproj
if errorlevel 1 (
    popd
    goto :fail
)
popd

if not exist "%INSTALLER%\obfuscated\HooligansBot.dll" (
    echo ERROR: ConfuserEx did not produce HooligansBot.dll.
    goto :fail
)
if not exist "%INSTALLER%\obfuscated\SkinPreview.dll" (
    echo ERROR: ConfuserEx did not produce SkinPreview.dll.
    goto :fail
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%INSTALLER%\verify-obfuscated.ps1" -HooligansBotPath "%INSTALLER%\obfuscated\HooligansBot.dll" -SkinPreviewPath "%INSTALLER%\obfuscated\SkinPreview.dll"
if errorlevel 1 goto :fail

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command ^
  "$files = Get-ChildItem -LiteralPath '%INSTALLER%\obfuscated' -File -Recurse; $bad = $false; foreach ($file in $files) { $bytes = [IO.File]::ReadAllBytes($file.FullName); $text = [Text.Encoding]::ASCII.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes); if ($text -match '-----BEGIN (RSA )?PRIVATE KEY-----|<RSAKeyValue>[\s\S]{0,20000}<D>|PRIVATE_KEY_XML|PADDLE_(API_KEY|WEBHOOK_SECRET)|JWT_SECRET') { Write-Error ('Potential private key or server secret found in ' + $file.Name); $bad = $true } }; if ($bad) { exit 1 }"
if errorlevel 1 goto :fail

if defined INNO_SETUP_DIR if exist "%INNO_SETUP_DIR%\ISCC.exe" set "ISCC=%INNO_SETUP_DIR%\ISCC.exe"
for %%I in ("%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" "%ProgramFiles%\Inno Setup 6\ISCC.exe") do (
    if defined ISCC goto :iscc_found
    if exist "%%~I" set "ISCC=%%~I"
)
:iscc_found
if not defined ISCC (
    for %%I in (ISCC.exe) do set "ISCC=%%~$PATH:I"
)
if not defined ISCC (
    echo ERROR: Inno Setup 6 ISCC.exe is required to build the installer.
    goto :fail
)

"%ISCC%" "%INSTALLER%\HooligansBot.iss"
if errorlevel 1 goto :fail
if not exist "%OUTPUT%\HooligansBot-Setup.exe" (
    echo ERROR: Inno Setup did not create dist\HooligansBot-Setup.exe.
    goto :fail
)

if defined SIGN_PFX (
    if not defined SIGN_PASS (
        echo ERROR: SIGN_PFX is set but SIGN_PASS is missing.
        goto :fail
    )
    where signtool.exe >nul 2>nul
    if errorlevel 1 (
        echo ERROR: SIGN_PFX is set but signtool.exe is unavailable.
        goto :fail
    )
    signtool.exe sign /fd SHA256 /f "%SIGN_PFX%" /p "%SIGN_PASS%" /tr http://timestamp.digicert.com /td SHA256 "%OUTPUT%\HooligansBot-Setup.exe"
    if errorlevel 1 goto :fail
    signtool.exe verify /pa /v "%OUTPUT%\HooligansBot-Setup.exe"
    if errorlevel 1 goto :fail
)

echo SUCCESS: "%OUTPUT%\HooligansBot-Setup.exe" was created.
exit /b 0

:fail
echo BUILD FAILED. Review the error above; no unsigned or partial installer is accepted.
exit /b 1
