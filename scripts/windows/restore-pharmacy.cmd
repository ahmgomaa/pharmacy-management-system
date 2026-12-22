@echo off
rem Double-click this file to put a backup back. It asks which backup file to restore.
rem Close the pharmacy program first: the restore replaces every table.
setlocal
set "HERE=%~dp0"

net session >nul 2>&1
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -ArgumentList '%*' -Verb RunAs"
    exit /b
)

set "FILE=%~1"
if "%FILE%"=="" (
    echo Type the full path of the backup file to restore, then press Enter.
    echo For example: C:\PharmacyManagementSystem\backups\pms-20261222-1930.dump
    set /p FILE="Backup file: "
)

if "%FILE%"=="" (
    echo No file given. Nothing was restored.
    pause
    exit /b 1
)

echo.
echo Restoring from: %FILE%
powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install-pharmacy.ps1" -Restore "%FILE%"
set "CODE=%ERRORLEVEL%"

echo.
if not "%CODE%"=="0" (
    echo The restore stopped with code %CODE%. The database was not changed.
) else (
    echo The restore finished. Open the pharmacy program.
)
echo Press any key to close this window.
pause >nul
exit /b %CODE%
