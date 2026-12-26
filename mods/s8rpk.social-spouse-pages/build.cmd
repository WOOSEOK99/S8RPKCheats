@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
set "BUILD_RESULT=%ERRORLEVEL%"
echo.
if "%BUILD_RESULT%"=="0" (
    echo Build succeeded.
    echo Output: "%~dp0dist\s8rpk.social-spouse-pages"
) else (
    echo Build failed. Exit code: %BUILD_RESULT%
)
pause
exit /b %BUILD_RESULT%
