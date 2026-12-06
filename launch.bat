@echo off
setlocal EnableExtensions DisableDelayedExpansion
powershell.exe -NoProfile -STA -ExecutionPolicy RemoteSigned -File "%~dp0tools\ClientLauncher.ps1" -ClientPath "%~1"
if not "%ERRORLEVEL%"=="0" (
    echo.
    echo Could not open the client settings window. See the error above.
    if not defined CUO_NO_PAUSE pause
    endlocal & exit /b 1
)
endlocal & exit /b 0
