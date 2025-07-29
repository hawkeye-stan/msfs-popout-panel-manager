@echo off
echo ========================================
echo Quick Build - MSFS Popout Panel Manager
echo ========================================
echo.

REM Quick build for development and testing
cd /d "%~dp0"

echo Building in Release configuration...
dotnet build --configuration Release

if %ERRORLEVEL% NEQ 0 (
    echo.
    echo ERROR: Build failed!
    pause
    exit /b 1
)

echo.
echo Build completed successfully!
echo.
echo Output location: MainApp\bin\x64\Release\net7.0-windows\
echo.

REM Check if executable exists and show its size
set EXE_PATH=MainApp\bin\x64\Release\net7.0-windows\MSFSPopoutPanelManager.exe
if exist "%EXE_PATH%" (
    for %%F in ("%EXE_PATH%") do (
        set /a "SIZE_MB=%%~zF / 1048576"
        echo Executable size: %SIZE_MB% MB
    )
    echo.
    echo To run: "%EXE_PATH%"
) else (
    echo Warning: Executable not found at expected location
)

echo.
echo For production release, use: build-release.bat
echo.
pause
