# Build System Documentation

This directory contains scripts and configuration files for building and releasing MSFS Popout Panel Manager.

## Quick Reference

### Development Builds
```batch
# Quick build for testing
quick-build.bat
```

### Production Releases
```batch
# Full release build (Batch script)
build-release.bat

# Full release build (PowerShell script - Recommended)
build-release.ps1
```

## Build Scripts

### `quick-build.bat`
**Purpose**: Fast development builds for testing
- Builds in Release configuration
- Shows output location and file size
- No packaging or publishing

### `build-release.bat`
**Purpose**: Complete production release builds (Windows Batch)
- Cleans previous builds
- Builds solution in Release configuration
- Publishes single-file executables for multiple platforms
- Creates organized release folder with documentation
- Generates ZIP archive
- Provides detailed file size analysis

**Features**:
- Windows x64, x86, and ARM64 support
- Single-file executable deployment
- Automatic version detection from `VERSION.md`
- Comprehensive release documentation
- Timestamped release folders

### `build-release.ps1`
**Purpose**: Advanced production release builds (PowerShell)
- All features of batch script plus:
- Enhanced error handling and logging
- Colored console output
- Flexible parameter support
- Better cross-platform compatibility
- Configuration file support

**Parameters**:
```powershell
# Custom version
.\build-release.ps1 -Version "1.0.5"

# Skip build step (use existing build)
.\build-release.ps1 -SkipBuild

# Skip archive creation
.\build-release.ps1 -SkipArchive

# Custom output directory
.\build-release.ps1 -OutputDir "C:\Releases"
```

## Configuration

### `build-config.ini`
Configuration file for customizing build behavior:
- Target platforms to build
- Documentation files to include
- Archive and installer options
- Code signing configuration
- Upload and distribution settings

### `VERSION.md`
Contains the current version number used by build scripts.

## Output Structure

### Development Builds
```
MainApp\bin\x64\Release\net7.0-windows\
├── MSFSPopoutPanelManager.exe
├── Dependencies...
└── Resources...
```

### Production Releases
```
Release-Build\
└── MSFSPopoutPanelManager-v{version}-{timestamp}\
    ├── MSFSPopoutPanelManager-win-x64.exe
    ├── MSFSPopoutPanelManager-win-x86.exe
    ├── MSFSPopoutPanelManager-win-arm64.exe (optional)
    ├── README.md
    ├── LICENSE
    ├── RELEASENOTES.md
    ├── GETTING_STARTED.md
    ├── RELEASE_INFO.txt
    └── assets\
```

## Single-File Deployment

The build system creates self-contained, single-file executables with these benefits:

### ✅ **User Benefits**
- **No Installation Required** - Just run the .exe file
- **No Dependencies** - All required libraries included
- **Portable** - Can run from any location
- **No Registry Changes** - Clean and reversible

### ✅ **Distribution Benefits**
- **Simple Deployment** - One file to distribute
- **Version Control** - Each executable is complete
- **Platform Specific** - Optimized for target architecture
- **Reduced Support** - Fewer dependency issues

### ✅ **Technical Features**
- **Native Libraries Included** - Windows API dependencies embedded
- **Compression Enabled** - Smaller file sizes
- **Fast Startup** - Optimized extraction
- **Framework Included** - .NET 7.0 runtime embedded

## Platform Support

| Platform | Status | Notes |
|----------|--------|-------|
| Windows x64 | ✅ Primary | Recommended for most users |
| Windows x86 | ✅ Compatibility | For older 32-bit systems |
| Windows ARM64 | ⚠️ Optional | For ARM-based Windows devices |

## Usage Examples

### Standard Release Build
```batch
# Create a complete release
build-release.bat
```

### PowerShell with Custom Options
```powershell
# Build with specific version and skip archive
.\build-release.ps1 -Version "1.0.5-beta" -SkipArchive

# Build to custom location
.\build-release.ps1 -OutputDir "D:\MyReleases"
```

### Development Workflow
```batch
# Quick build for testing
quick-build.bat

# Test the application
MainApp\bin\x64\Release\net7.0-windows\MSFSPopoutPanelManager.exe

# When ready for release
build-release.ps1
```

## Troubleshooting

### Common Issues

**Build Fails**: 
- Ensure .NET 7.0 SDK is installed
- Check project compiles in Visual Studio
- Verify all dependencies are restored

**Missing Executables**:
- Check build output for errors
- Ensure MainApp project builds successfully
- Verify publish targets are supported

**Large File Sizes**:
- Single-file executables include entire .NET runtime
- Typical size: 150-200 MB per executable
- This is normal for self-contained deployment

**Permission Errors**:
- Run as Administrator if needed
- Check antivirus isn't blocking file operations
- Ensure output directories are writable

### Performance Tips

**Faster Builds**:
- Use `quick-build.bat` for development
- Use `-SkipBuild` if solution already built
- Build on SSD for faster I/O

**Smaller Archives**:
- Use `build-release.ps1 -SkipArchive` if not needed
- Exclude ARM64 build if not required
- Remove unnecessary documentation files

## Integration with CI/CD

The build scripts can be integrated with continuous integration:

### GitHub Actions Example
```yaml
- name: Build Release
  run: |
    .\build-release.ps1 -Version ${{ github.ref_name }}
```

### Azure DevOps Example
```yaml
- script: |
    build-release.bat
  displayName: 'Create Release Build'
```

## Customization

### Adding New Platforms
1. Add runtime identifier to `$Runtimes` array in PowerShell script
2. Update batch script with new publish commands
3. Test on target platform

### Custom Documentation
1. Add files to `$DocumentationFiles` array
2. Update `build-config.ini` if using configuration
3. Modify release info template if needed

### Code Signing
1. Configure certificate in `build-config.ini`
2. Implement signing in PowerShell script
3. Test with your certificate authority

This build system provides a complete solution for creating professional, distributable releases of MSFS Popout Panel Manager with minimal manual effort.
