@echo off
setlocal enabledelayedexpansion

echo ========================================
echo MSFS Popout Panel Manager Release Builder
echo ========================================
echo.

REM Set script directory and project root
cd /d "%~dp0"
set PROJECT_ROOT=%CD%
set BUILD_DIR=%PROJECT_ROOT%\Release-Build
set PUBLISH_DIR=%PROJECT_ROOT%\Release-Publish

REM Get version from VERSION.md if it exists
set VERSION=unknown
if exist "%PROJECT_ROOT%\VERSION.md" (
    for /f "tokens=3" %%i in ('findstr "## Version" "%PROJECT_ROOT%\VERSION.md"') do (
        set VERSION=%%i
        goto :version_found
    )
)
:version_found

echo Project Root: %PROJECT_ROOT%
echo Version: %VERSION%
echo Build Directory: %BUILD_DIR%
echo Publish Directory: %PUBLISH_DIR%
echo.

REM Clean previous builds
echo Cleaning previous builds...
if exist "%BUILD_DIR%" (
    echo Removing %BUILD_DIR%
    rmdir /s /q "%BUILD_DIR%" >nul 2>&1
)
if exist "%PUBLISH_DIR%" (
    echo Removing %PUBLISH_DIR%
    rmdir /s /q "%PUBLISH_DIR%" >nul 2>&1
)

REM Create build directories
echo Creating build directories...
mkdir "%BUILD_DIR%" >nul 2>&1
mkdir "%PUBLISH_DIR%" >nul 2>&1

echo.
echo ========================================
echo Building Release Configuration
echo ========================================
echo.

REM Build the solution in Release mode
echo Building solution in Release configuration...
dotnet build --configuration Release --verbosity quiet

if %ERRORLEVEL% NEQ 0 (
    echo.
    echo ERROR: Build failed!
    echo Check the build output above for errors.
    pause
    exit /b 1
)

echo Build completed successfully!
echo.

echo ========================================
echo Publishing Single-File Executables
echo ========================================
echo.

REM Set common publish parameters
set COMMON_PARAMS=--configuration Release --self-contained true --verbosity quiet

REM Publish for Windows x64 (main target)
echo Publishing Windows x64 single-file executable...
dotnet publish MainApp\MainApp.csproj %COMMON_PARAMS% --runtime win-x64 --output "%PUBLISH_DIR%\win-x64" /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:PublishTrimmed=false

if %ERRORLEVEL% NEQ 0 (
    echo ERROR: Windows x64 publish failed!
    pause
    exit /b 1
)

REM Publish for Windows x86 (compatibility)
echo Publishing Windows x86 single-file executable...
dotnet publish MainApp\MainApp.csproj %COMMON_PARAMS% --runtime win-x86 --output "%PUBLISH_DIR%\win-x86" /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:PublishTrimmed=false

if %ERRORLEVEL% NEQ 0 (
    echo ERROR: Windows x86 publish failed!
    pause
    exit /b 1
)

REM Publish for Windows ARM64 (future compatibility)
echo Publishing Windows ARM64 single-file executable...
dotnet publish MainApp\MainApp.csproj %COMMON_PARAMS% --runtime win-arm64 --output "%PUBLISH_DIR%\win-arm64" /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:PublishTrimmed=false

if %ERRORLEVEL% NEQ 0 (
    echo WARNING: Windows ARM64 publish failed (this is optional)
)

echo.
echo ========================================
echo Creating Release Packages
echo ========================================
echo.

REM Create timestamped release folder
for /f "tokens=2 delims==" %%a in ('wmic OS Get localdatetime /value') do set "dt=%%a"
set "YYYY=%dt:~0,4%"
set "MM=%dt:~4,2%"
set "DD=%dt:~6,2%"
set "HH=%dt:~8,2%"
set "Min=%dt:~10,2%"
set "TIMESTAMP=%YYYY%-%MM%-%DD%_%HH%-%Min%"

set RELEASE_FOLDER=%BUILD_DIR%\MSFSPopoutPanelManager-v%VERSION%-%TIMESTAMP%
mkdir "%RELEASE_FOLDER%" >nul 2>&1

echo Creating release package: %RELEASE_FOLDER%

REM Copy executables with descriptive names
echo Copying executables...
copy "%PUBLISH_DIR%\win-x64\MSFSPopoutPanelManager.exe" "%RELEASE_FOLDER%\MSFSPopoutPanelManager-x64.exe" >nul
copy "%PUBLISH_DIR%\win-x86\MSFSPopoutPanelManager.exe" "%RELEASE_FOLDER%\MSFSPopoutPanelManager-x86.exe" >nul
if exist "%PUBLISH_DIR%\win-arm64\MSFSPopoutPanelManager.exe" (
    copy "%PUBLISH_DIR%\win-arm64\MSFSPopoutPanelManager.exe" "%RELEASE_FOLDER%\MSFSPopoutPanelManager-arm64.exe" >nul
)

REM Copy documentation and assets
echo Copying documentation...
if exist "%PROJECT_ROOT%\README.md" copy "%PROJECT_ROOT%\README.md" "%RELEASE_FOLDER%\" >nul
if exist "%PROJECT_ROOT%\LICENSE" copy "%PROJECT_ROOT%\LICENSE" "%RELEASE_FOLDER%\" >nul
if exist "%PROJECT_ROOT%\RELEASENOTES.md" copy "%PROJECT_ROOT%\RELEASENOTES.md" "%RELEASE_FOLDER%\" >nul
if exist "%PROJECT_ROOT%\GETTING_STARTED.md" copy "%PROJECT_ROOT%\GETTING_STARTED.md" "%RELEASE_FOLDER%\" >nul
if exist "%PROJECT_ROOT%\VERSION.md" copy "%PROJECT_ROOT%\VERSION.md" "%RELEASE_FOLDER%\" >nul

REM Copy assets if they exist
if exist "%PROJECT_ROOT%\assets" (
    echo Copying assets...
    xcopy "%PROJECT_ROOT%\assets" "%RELEASE_FOLDER%\assets" /E /I /Q >nul 2>&1
)

REM Create release info file
echo Creating release info...
(
echo MSFS Popout Panel Manager - Release v%VERSION%
echo Build Date: %YYYY%-%MM%-%DD% %HH%:%Min%
echo.
echo Files included:
echo - MSFSPopoutPanelManager-x64.exe   ^(Windows 64-bit - Recommended^)
echo - MSFSPopoutPanelManager-x86.exe   ^(Windows 32-bit - Compatibility^)
if exist "%RELEASE_FOLDER%\MSFSPopoutPanelManager-arm64.exe" echo - MSFSPopoutPanelManager-arm64.exe ^(Windows ARM64 - Future compatibility^)
echo.
echo Features in this release:
echo - RTSP streaming support for panel streaming
echo - MJPEG streaming for VLC compatibility
echo - Enhanced panel popout automation
echo - Improved error handling and logging
echo.
echo Installation:
echo 1. Choose the appropriate executable for your system
echo 2. Run the executable directly - no installation required
echo 3. All dependencies are included in the single file
echo.
echo For help and documentation, see the included files:
echo - README.md - General information and setup
echo - GETTING_STARTED.md - Quick start guide
echo - RELEASENOTES.md - Version history and changes
echo.
echo System Requirements:
echo - Windows 10/11
echo - Microsoft Flight Simulator 2020 or 2024
echo - .NET 7.0 Runtime ^(included in executable^)
) > "%RELEASE_FOLDER%\RELEASE_INFO.txt"

echo.
echo ========================================
echo Creating Archive
echo ========================================
echo.

REM Create ZIP archive using PowerShell
set ZIP_FILE=%BUILD_DIR%\MSFSPopoutPanelManager-v%VERSION%-%TIMESTAMP%.zip
echo Creating ZIP archive: %ZIP_FILE%

powershell -command "Compress-Archive -Path '%RELEASE_FOLDER%\*' -DestinationPath '%ZIP_FILE%' -CompressionLevel Optimal" >nul 2>&1

if %ERRORLEVEL% NEQ 0 (
    echo WARNING: ZIP creation failed. Manual archive creation may be required.
) else (
    echo ZIP archive created successfully!
)

echo.
echo ========================================
echo File Size Analysis
echo ========================================
echo.

echo Analyzing file sizes...
for %%f in ("%RELEASE_FOLDER%\*.exe") do (
    set "filename=%%~nxf"
    set "filesize=%%~zf"
    
    REM Convert bytes to MB
    set /a "filesize_mb=!filesize! / 1048576"
    echo !filename! - !filesize_mb! MB ^(!filesize! bytes^)
)

if exist "%ZIP_FILE%" (
    for %%f in ("%ZIP_FILE%") do (
        set "zipsize=%%~zf"
        set /a "zipsize_mb=!zipsize! / 1048576"
        echo ZIP Archive - !zipsize_mb! MB ^(!zipsize! bytes^)
    )
)

echo.
echo ========================================
echo Release Build Complete!
echo ========================================
echo.
echo Release folder: %RELEASE_FOLDER%
if exist "%ZIP_FILE%" echo ZIP archive: %ZIP_FILE%
echo.
echo Files ready for distribution:
dir "%RELEASE_FOLDER%\*.exe" /b
echo.
echo To distribute:
echo 1. Share the ZIP file for easy download
echo 2. Or share individual executables from the release folder
echo 3. Include the documentation files for user reference
echo.

REM Open release folder in explorer
echo Opening release folder...
explorer "%RELEASE_FOLDER%"

echo.
echo Press any key to exit...
pause >nul
