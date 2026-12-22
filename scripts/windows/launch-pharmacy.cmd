@echo off
rem Opens the pharmacy program. Extra arguments are passed through to it, which is how the
rem build on the runner asks it for screenshots.
setlocal
if "%PMS_ROOT%"=="" set "PMS_ROOT=C:\PharmacyManagementSystem"

if not exist "%PMS_ROOT%\app\Pharmacy.Desktop.exe" (
    echo The pharmacy program is not installed at %PMS_ROOT%.
    echo Run install-pharmacy.cmd first.
    pause
    exit /b 1
)

"%PMS_ROOT%\app\Pharmacy.Desktop.exe" %*
exit /b %ERRORLEVEL%
