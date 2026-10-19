@echo off
setlocal
set GAME=C:\Program Files (x86)\Hooligansgame
dotnet build -c Release
if errorlevel 1 ( echo BUILD FAILED & pause & exit /b 1 )
copy /Y bin\Release\net472\HooligansBot.dll "%GAME%\BepInEx\plugins\"
echo.
echo Copied to BepInEx\plugins. Launch the game.
pause