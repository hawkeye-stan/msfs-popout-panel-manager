# RTSP Frame Capture Test

This simplified test application validates the core frame capture and processing functionality used in the RTSP plugin without the complexity of network streaming.

## Purpose

The test application focuses on:
- Frame capture using the same Graphics.CopyFromScreen approach as the main app
- JPEG encoding with quality settings
- Performance monitoring (FPS, frame size, processing time)
- Dynamic content generation for visual validation
- File output for manual inspection

## How to Use

### Building and Running

1. **Using the batch script (recommended):**
   ```
   build-and-run.bat
   ```

2. **Manual build:**
   ```
   dotnet build --configuration Release
   dotnet run --configuration Release
   ```

### Controls

- **'s' or 'S'**: Start/Stop frame capture
- **'f' or 'F'**: Save current frame to JPEG file
- **'q' or 'Q'**: Quit the application

### What to Expect

When capture is active, you should see:
- Console output showing frame processing statistics every 5 seconds
- Real-time FPS monitoring
- Frame size information
- Timestamp updates

The test generates animated content including:
- Changing background colors based on time
- Moving circular animation
- Real-time timestamp display
- Frame counter information
- Grid pattern for visual validation
- Quality indicator

## Frame Output

Press 'f' to save the current frame as a JPEG file. This allows you to:
- Verify frame capture is working correctly
- Check image quality and compression
- Validate dynamic content generation
- Inspect pixel-perfect capture quality

Files are saved as: `test_frame_YYYYMMDD_HHMMSS.jpg`

## Performance Validation

The test measures:
- **Frame Rate**: Target 30 FPS, shows actual achieved FPS
- **Frame Size**: JPEG compression effectiveness
- **Processing Time**: How fast frames are captured and encoded
- **Memory Usage**: Monitor for leaks during long runs

## What This Tests vs VLC Streaming

This simplified test focuses on the core functionality that matters for the RTSP plugin:

✅ **Frame Capture Pipeline** - Same Graphics.CopyFromScreen as main app  
✅ **JPEG Encoding** - Quality settings and compression  
✅ **Performance Characteristics** - FPS, processing time, memory  
✅ **Dynamic Content** - Validates capture of changing content  
✅ **Error Handling** - Capture failures, encoding issues  

**Note:** This test doesn't implement RTSP/RTP networking, which eliminates the complexity of video streaming protocols while validating the core frame processing that the RTSP plugin depends on.

## Quality Settings

| Quality | Resolution | FPS | JPEG Quality |
|---------|------------|-----|--------------|
| Low     | 640x480    | 15  | 60%          |
| Medium  | 1280x720   | 30  | 75%          |
| High    | 1920x1080  | 60  | 85%          |
| Ultra   | 2560x1440  | 60  | 95%          |

## Troubleshooting

### Build Issues
- Ensure .NET 7.0 SDK is installed
- Check that System.Drawing.Common package is accessible
- Verify PowerShell execution policy allows script execution

### Runtime Issues
- If frame capture fails, check console for error messages
- Verify graphics subsystem is available (GDI+)
- Ensure sufficient memory for bitmap operations

### Performance Testing
- Monitor frame processing times in console output
- Check for memory leaks during long-running tests
- Verify frame rate matches quality settings

## Integration with Main Application

This test validates the core RTSP functionality that will be used in:
- `MainApp/RTSPPlugin/RTSPStreamService.cs`
- `DomainModel/Profile/RTSPConfig.cs` 
- Panel popout streaming features

If this test runs successfully, the RTSP plugin implementation should work correctly when integrated with the main popup manager application.
