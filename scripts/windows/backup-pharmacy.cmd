@echo off
rem Double-click this file to write a backup of the pharmacy database.
rem The backup lands in C:\PharmacyManagementSystem\backups unless -BackupDirectory says otherwise.
setlocal
set "HERE=%~dp0"

net session >nul 2>&1
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -ArgumentList '%*' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install-pharmacy.ps1" -Backup %*
set "CODE=%ERRORLEVEL%"

echo.
echo Copy the backup file to a USB stick or another computer as well.
echo Press any key to close this window.
pause >nul
exit /b %CODE%
