@echo off
rem Double-click this file to install the pharmacy program.
rem It asks Windows for administrator rights, then runs install-pharmacy.ps1.
setlocal
set "HERE=%~dp0"

net session >nul 2>&1
if errorlevel 1 (
    echo Asking Windows for administrator rights...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -ArgumentList '%*' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install-pharmacy.ps1" %*
set "CODE=%ERRORLEVEL%"

echo.
if not "%CODE%"=="0" (
    echo The install stopped with code %CODE%. Read the message above.
) else (
    echo The install finished.
)
echo Press any key to close this window.
pause >nul
exit /b %CODE%
