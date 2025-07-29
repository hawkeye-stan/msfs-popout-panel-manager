@echo off
echo Building RTSP Plugin Test Application...
echo =====================================

cd /d "%~dp0"

if exist "bin" (
    echo Cleaning previous build...
    rmdir /s /q "bin" >nul 2>&1
)

if exist "obj" (
    rmdir /s /q "obj" >nul 2>&1
)

echo Building application...
dotnet build --configuration Release

if %ERRORLEVEL% NEQ 0 (
    echo Build failed!
    pause
    exit /b 1
)

echo Build successful!
echo.
echo Starting MJPEG streaming test...
echo Use 's' to start/stop streaming, 'q' to quit
echo Connect VLC to: http://localhost:8080/stream
echo.

dotnet run --configuration Release

pause
