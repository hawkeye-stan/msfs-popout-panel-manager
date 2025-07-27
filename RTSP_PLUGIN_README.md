# RTSP Streaming Plugin for MSFS Popout Panel Manager

## Overview
The RTSP (Real-Time Streaming Protocol) plugin allows you to stream popped-out panels from Microsoft Flight Simulator to remote devices over your network. This enables you to display flight instruments on tablets, secondary computers, or any device that supports RTSP video streaming.

## Features
- **Per-Panel Configuration**: Each panel can be individually configured for RTSP streaming
- **Quality Settings**: Choose from Low, Medium, High, or Ultra quality levels
- **Port Management**: Automatic port assignment with conflict detection
- **Client Limits**: Control how many devices can connect to each stream simultaneously
- **Local Display Options**: Choose whether to show panels locally while streaming
- **Stream Monitoring**: Real-time monitoring of active streams and connected clients

## How to Use

### 1. Enable RTSP for a Panel
1. In the panel configuration, locate the **RTSP Streaming** section
2. Toggle **Enable RTSP Streaming** to ON
3. Configure the following settings:
   - **Port**: The network port for streaming (auto-assigned if left empty)
   - **Quality**: Video quality (Low/Medium/High/Ultra)
   - **Max Clients**: Maximum number of simultaneous connections (1-10)
   - **Stream Local**: Whether to show the panel locally while streaming

### 2. Access the Stream
Once enabled, you can:
- Copy the **Stream URL** using the copy button next to the URL field
- The URL format is: `rtsp://[YOUR_IP]:[PORT]/stream`
- Use this URL in any RTSP-compatible video player

### 3. Monitor Active Streams
- Access the RTSP Plugin Setup window from the main menu
- View all active streams with their status and connected client count
- Refresh the list to see real-time updates

## Supported RTSP Clients
You can view the streams using various applications:
- **VLC Media Player**: Open Network Stream → Enter RTSP URL
- **Windows Media Player**: File → Open URL → Enter RTSP URL
- **Mobile Apps**: Many iOS/Android apps support RTSP streaming
- **Web Browsers**: Some browsers with RTSP plugins
- **Dedicated Flight Sim Apps**: Apps designed for flight simulator displays

## Network Configuration
- Ensure your firewall allows connections on the configured ports
- For access from other devices, use your computer's IP address in the stream URL
- Default port range starts from 8554 and auto-increments for each stream

## Quality Settings Impact
- **Low**: 480p, ~1 Mbps - Good for mobile devices over WiFi
- **Medium**: 720p, ~2 Mbps - Balanced quality and bandwidth
- **High**: 1080p, ~4 Mbps - High quality for wired connections
- **Ultra**: Original resolution, ~8 Mbps - Best quality, requires good network

## Troubleshooting
- If a port is already in use, the system will automatically assign the next available port
- Check Windows Firewall if remote devices cannot connect
- Ensure your router/network allows the configured ports if streaming across subnets
- Higher quality settings require more CPU and network bandwidth

## Technical Details
- Uses H.264 video encoding for broad compatibility
- Frame rate adapts based on panel update frequency
- Automatic client disconnect handling
- Thread-safe stream management
- Integrated with existing panel configuration system

## Integration
The RTSP plugin is fully integrated into the existing MSFS Popout Panel Manager:
- Configurations are saved with your profiles
- RTSP settings persist across application restarts
- Works alongside all existing panel management features
- Uses the same dependency injection and logging systems
