@echo off
rem Loads the owner's item file (.csv) into the catalogue.
rem   - double-click and type the file path when asked, or
rem   - drag the .csv file onto this file, or
rem   - run: import-stock.cmd "C:\path\stock.csv"
setlocal
set "HERE=%~dp0"

net session >nul 2>&1
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -ArgumentList '%*' -Verb RunAs"
    exit /b
)

set "FILE=%~1"
if "%FILE%"=="" (
    echo Type the full path of the item file, then press Enter.
    echo For example: C:\Users\Owner\Desktop\stock.csv
    set /p FILE="Item file: "
)

if "%FILE%"=="" (
    echo No file given. Nothing was imported.
    pause
    exit /b 1
)

echo.
echo Importing: %FILE%
powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%install-pharmacy.ps1" -Import "%FILE%"
set "CODE=%ERRORLEVEL%"

echo.
if not "%CODE%"=="0" (
    echo The import stopped with code %CODE%. Read the message above.
) else (
    echo The import finished. Open the pharmacy program and look in the medicines list.
)
echo Press any key to close this window.
pause >nul
exit /b %CODE%
