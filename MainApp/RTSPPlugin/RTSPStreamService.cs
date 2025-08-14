using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Linq;
using MSFSPopoutPanelManager.DomainModel.Profile;
using MSFSPopoutPanelManager.WindowsAgent;

namespace MSFSPopoutPanelManager.MainApp.RTSPPlugin
{
    public class RTSPStreamService
    {
        // Windows API declarations for direct window capture
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern bool ReleaseDC(IntPtr hWnd, IntPtr hDC);
        
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        
        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hDestDC, int x, int y, int nWidth, int nHeight, 
                                         IntPtr hSrcDC, int xSrc, int ySrc, int dwRop);
        
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        
        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
        
        [DllImport("user32.dll")]
        private static extern bool UpdateWindow(IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        
        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
        
        // Windows Event Hook for capturing panel changes
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, 
                                                    WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, 
                                                    uint dwFlags);
        
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
                                             int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        
        private const int SRCCOPY = 0x00CC0020;
        private const uint WM_PAINT = 0x000F;
        private const int SW_RESTORE = 9;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_SHOWMINIMIZED = 2;
        
        // Windows Events for tracking panel updates
        private const uint EVENT_OBJECT_STATECHANGE = 0x800A;
        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint EVENT_OBJECT_REORDER = 0x8004;
        private const uint EVENT_OBJECT_FOCUS = 0x8005;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_OBJECT_HIDE = 0x8003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
        
        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public System.Drawing.Point ptMinPosition;
            public System.Drawing.Point ptMaxPosition;
            public Rectangle rcNormalPosition;
        }
        private readonly PanelConfig _panelConfig;
        private readonly string _streamPath;
        private TcpListener _rtspListener;
        private UdpClient _rtpClient;
        private IPEndPoint _clientRtpEndpoint;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _streamingTask;
        private volatile bool _isRunning = false;
        private int _clientCount = 0;
        
        // Event-driven capture system
        private IntPtr _winEventHook;
        private WinEventDelegate _winEventDelegate;
        private bool _hasFrameUpdate;
        private readonly object _updateLock = new object();
        private byte[] _cachedFrame;
        private readonly object _frameLock = new object();
        private System.Timers.Timer _fallbackTimer;

        public RTSPStreamService(PanelConfig panelConfig)
        {
            _panelConfig = panelConfig ?? throw new ArgumentNullException(nameof(panelConfig));
            _streamPath = SanitizePanelName(panelConfig.PanelName ?? "panel");
        }

        public string StreamPath => _streamPath;
        public bool IsRunning => _isRunning;
        public int ClientCount => _clientCount;

        private static string SanitizePanelName(string panelName)
        {
            if (string.IsNullOrEmpty(panelName))
                return "panel";
                
            // Replace invalid URL characters with underscores
            var sanitized = panelName.Replace(" ", "_")
                                    .Replace("/", "_")
                                    .Replace("\\", "_")
                                    .Replace("?", "_")
                                    .Replace("#", "_")
                                    .Replace("&", "_")
                                    .Replace("=", "_");
            
            // Remove any other non-alphanumeric characters except underscore and hyphen
            return System.Text.RegularExpressions.Regex.Replace(sanitized, @"[^a-zA-Z0-9_\-]", "");
        }

        public void StartStream()
        {
            if (_isRunning)
                return;

            try
            {
                _cancellationTokenSource = new CancellationTokenSource();
                var globalPort = RTSPConfig.GetGlobalPort();
                _rtspListener = new TcpListener(IPAddress.Any, globalPort);
                _rtspListener.Start();
                _isRunning = true;

                // Handle panel visibility based on StreamLocalPanel setting
                HandlePanelVisibility(true);

                // Setup Windows Event Hook for panel change detection
                SetupPanelEventHook();
                
                // Generate initial frame
                GenerateInitialFrame();

                _streamingTask = Task.Run(() => HandleRTSPClients(_cancellationTokenSource.Token));
            }
            catch (Exception ex)
            {
                _isRunning = false;
                var globalPort = RTSPConfig.GetGlobalPort();
                throw new InvalidOperationException($"Failed to start RTSP server on port {globalPort}: {ex.Message}", ex);
            }
        }

        public void StopStream()
        {
            if (!_isRunning)
                return;

            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            
            // Clean up Windows Event Hook
            CleanupPanelEventHook();
            
            // Restore panel visibility when stopping stream
            HandlePanelVisibility(false);
            
            _rtspListener?.Stop();
            _rtpClient?.Close();
            _rtpClient?.Dispose();
            _rtpClient = null;
            _clientRtpEndpoint = null;

            try
            {
                _streamingTask?.Wait(5000); // Wait up to 5 seconds for clean shutdown
            }
            catch (AggregateException)
            {
                // Task was cancelled, this is expected
            }

            _cancellationTokenSource?.Dispose();
            _rtspListener = null;
            _clientCount = 0;
        }

        private async Task HandleRTSPClients(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var tcpClient = await AcceptTcpClientAsync(_rtspListener, cancellationToken);
                    if (tcpClient != null && _clientCount < _panelConfig.RTSPConfig.MaxClients)
                    {
                        _ = Task.Run(() => HandleClient(tcpClient, cancellationToken));
                    }
                    else
                    {
                        tcpClient?.Close();
                    }
                }
                catch (ObjectDisposedException)
                {
                    break; // Listener was stopped
                }
                catch (Exception)
                {
                    // Log error but continue listening
                }
            }
        }

        private async Task<TcpClient> AcceptTcpClientAsync(TcpListener listener, CancellationToken cancellationToken)
        {
            try
            {
                return await Task.Run(() =>
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        if (listener.Pending())
                        {
                            return listener.AcceptTcpClient();
                        }
                        Thread.Sleep(100);
                    }
                    return null;
                }, cancellationToken);
            }
            catch
            {
                return null;
            }
        }

        private async Task HandleClient(TcpClient client, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _clientCount);
            
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    // Handle RTSP handshake
                    if (!await HandleRTSPHandshake(stream, cancellationToken))
                        return;

                    // Start streaming frames
                    await StreamFrames(stream, cancellationToken);
                }
            }
            catch (Exception)
            {
                // Client disconnected or error occurred
            }
            finally
            {
                Interlocked.Decrement(ref _clientCount);
            }
        }

        private async Task<bool> HandleRTSPHandshake(NetworkStream stream, CancellationToken cancellationToken)
        {
            var buffer = new byte[4096];
            var sessionId = "12345678";

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                    if (bytesRead == 0) return false;

                    string request = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                    var lines = request.Split('\n');
                    
                    if (lines.Length == 0) continue;
                    
                    var requestLine = lines[0].Trim();
                    var cseq = GetHeaderValue(lines, "CSeq") ?? "1";

                    if (requestLine.StartsWith("OPTIONS"))
                    {
                        string response = $"RTSP/1.0 200 OK\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Public: DESCRIBE, SETUP, TEARDOWN, PLAY, PAUSE\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n";
                        
                        await SendResponse(stream, response);
                    }
                    else if (requestLine.StartsWith("DESCRIBE"))
                    {
                        string sdp = GenerateSDP();
                        string response = $"RTSP/1.0 200 OK\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Content-Type: application/sdp\r\n" +
                                        $"Content-Length: {sdp.Length}\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n" +
                                        sdp;
                        
                        await SendResponse(stream, response);
                    }
                    else if (requestLine.StartsWith("SETUP"))
                    {
                        // Parse client RTP port from Transport header
                        var transportHeader = GetHeaderValue(lines, "Transport");
                        var clientPort = ParseClientPort(transportHeader);
                        
                        if (clientPort > 0)
                        {
                            // Store client endpoint for RTP streaming
                            _clientRtpEndpoint = new IPEndPoint(IPAddress.Loopback, clientPort);
                            
                            // Initialize UDP client for RTP if not already done
                            if (_rtpClient == null)
                            {
                                _rtpClient = new UdpClient();
                            }
                        }

                        string response = $"RTSP/1.0 200 OK\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Transport: RTP/AVP;unicast;client_port={clientPort}-{clientPort + 1};server_port=8002-8003\r\n" +
                                        $"Session: {sessionId}\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n";
                        
                        await SendResponse(stream, response);
                    }
                    else if (requestLine.StartsWith("PLAY"))
                    {
                        string response = $"RTSP/1.0 200 OK\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Session: {sessionId}\r\n" +
                                        $"RTP-Info: url=rtsp://localhost:{RTSPConfig.GetGlobalPort()}/{_streamPath};seq=1;rtptime=0\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n";
                        
                        await SendResponse(stream, response);
                        return true; // Start streaming after PLAY
                    }
                    else if (requestLine.StartsWith("TEARDOWN"))
                    {
                        string response = $"RTSP/1.0 200 OK\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Session: {sessionId}\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n";
                        
                        await SendResponse(stream, response);
                        return false; // End session
                    }
                    else
                    {
                        // Unknown request, send 501 Not Implemented
                        string response = $"RTSP/1.0 501 Not Implemented\r\n" +
                                        $"CSeq: {cseq}\r\n" +
                                        $"Server: MSFS-PopOut-RTSP/1.0\r\n\r\n";
                        
                        await SendResponse(stream, response);
                    }
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        private string GetHeaderValue(string[] lines, string headerName)
        {
            foreach (var line in lines)
            {
                if (line.StartsWith(headerName + ":", StringComparison.OrdinalIgnoreCase))
                {
                    var colonIndex = line.IndexOf(':');
                    if (colonIndex >= 0 && colonIndex < line.Length - 1)
                    {
                        return line.Substring(colonIndex + 1).Trim();
                    }
                }
            }
            return null;
        }

        private int ParseClientPort(string transportHeader)
        {
            if (string.IsNullOrEmpty(transportHeader))
                return 8000; // Default port

            // Parse client_port from Transport header like "RTP/AVP;unicast;client_port=8000-8001"
            var parts = transportHeader.Split(';');
            foreach (var part in parts)
            {
                if (part.Trim().StartsWith("client_port="))
                {
                    var portPart = part.Trim().Substring("client_port=".Length);
                    var dashIndex = portPart.IndexOf('-');
                    if (dashIndex > 0)
                    {
                        portPart = portPart.Substring(0, dashIndex);
                    }
                    
                    if (int.TryParse(portPart, out int port))
                    {
                        return port;
                    }
                }
            }
            return 8000; // Default port
        }

        private async Task SendResponse(NetworkStream stream, string response)
        {
            byte[] responseBytes = Encoding.UTF8.GetBytes(response);
            await stream.WriteAsync(responseBytes, 0, responseBytes.Length);
            await stream.FlushAsync();
        }

        private string GenerateSDP()
        {
            var (width, height, fps) = GetQualitySettings();
            var globalPort = RTSPConfig.GetGlobalPort();
            
            return $"v=0\r\n" +
                   $"o=- 0 0 IN IP4 127.0.0.1\r\n" +
                   $"s=Panel Stream - {_panelConfig.PanelName}\r\n" +
                   $"c=IN IP4 0.0.0.0\r\n" +
                   $"t=0 0\r\n" +
                   $"m=video 0 RTP/AVP 26\r\n" +
                   $"a=rtpmap:26 JPEG/90000\r\n" +
                   $"a=framerate:{fps}\r\n" +
                   $"a=framesize:26 {width}-{height}\r\n" +
                   $"a=control:rtsp://localhost:{globalPort}/{_streamPath}\r\n";
        }

        private async Task StreamFrames(NetworkStream stream, CancellationToken cancellationToken)
        {
            var (width, height, fps) = GetQualitySettings();
            int frameDelay = 1000 / fps;
            ushort sequenceNumber = 0;
            uint timestamp = 0;
            uint ssrc = 0x12345678; // Synchronization source identifier

            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    // Use cached frame from event-driven system instead of constant capture
                    var frameData = GetCurrentFrame();
                    
                    if (frameData != null && _rtpClient != null && _clientRtpEndpoint != null)
                    {
                        // Send JPEG frame as RTP packets (may need fragmentation)
                        await SendJpegFrameAsRtp(frameData, sequenceNumber, timestamp, ssrc);
                        
                        sequenceNumber++;
                        timestamp += (uint)(90000 / fps); // 90kHz clock for JPEG
                    }
                    else if (_rtpClient != null && _clientRtpEndpoint != null)
                    {
                        // Send test pattern if no cached frame available
                        var testFrame = CreateTestPattern();
                        await SendJpegFrameAsRtp(testFrame, sequenceNumber, timestamp, ssrc);
                        
                        sequenceNumber++;
                        timestamp += (uint)(90000 / fps);
                    }

                    // Adaptive delay - faster updates when panel changes occur
                    int adaptiveDelay = frameDelay;
                    lock (_updateLock)
                    {
                        if (_hasFrameUpdate)
                        {
                            // Quick response for panel changes
                            adaptiveDelay = frameDelay / 4;
                        }
                    }
                    
                    await Task.Delay(adaptiveDelay, cancellationToken);
                }
                catch
                {
                    break; // Client disconnected or error
                }
            }
        }

        private async Task SendJpegFrameAsRtp(byte[] jpegData, ushort sequenceNumber, uint timestamp, uint ssrc)
        {
            const int maxRtpPayloadSize = 1400; // Safe MTU size for UDP
            var (width, height, fps) = GetQualitySettings();
            
            // Calculate how many fragments we need
            int rtpHeaderSize = 12;
            int jpegHeaderSize = 8;
            int maxJpegDataPerPacket = maxRtpPayloadSize - rtpHeaderSize - jpegHeaderSize;
            
            if (jpegData.Length <= maxJpegDataPerPacket)
            {
                // Single packet
                var packet = CreateRtpJpegPacket(jpegData, sequenceNumber, timestamp, ssrc, 0, false);
                await _rtpClient.SendAsync(packet, packet.Length, _clientRtpEndpoint);
            }
            else
            {
                // Multiple packets (fragmented)
                int offset = 0;
                ushort fragSeq = sequenceNumber;
                
                while (offset < jpegData.Length)
                {
                    int fragmentSize = Math.Min(maxJpegDataPerPacket, jpegData.Length - offset);
                    var fragmentData = new byte[fragmentSize];
                    Array.Copy(jpegData, offset, fragmentData, 0, fragmentSize);
                    
                    bool isLastFragment = (offset + fragmentSize) >= jpegData.Length;
                    var packet = CreateRtpJpegPacket(fragmentData, fragSeq++, timestamp, ssrc, offset, !isLastFragment);
                    
                    await _rtpClient.SendAsync(packet, packet.Length, _clientRtpEndpoint);
                    
                    offset += fragmentSize;
                }
            }
        }

        private byte[] CreateRtpJpegPacket(byte[] jpegData, ushort sequenceNumber, uint timestamp, uint ssrc, int fragmentOffset = 0, bool moreFragments = false)
        {
            var (width, height, fps) = GetQualitySettings();
            
            // RTP Header (12 bytes) + JPEG Header (8 bytes) + JPEG data
            var rtpHeader = new byte[12];
            var jpegHeader = new byte[8];
            
            // RTP Header
            rtpHeader[0] = 0x80; // Version 2, no padding, no extension, no CSRC
            rtpHeader[1] = (byte)(moreFragments ? 26 : (26 | 0x80)); // Payload type 26 for JPEG, marker bit if last fragment
            rtpHeader[2] = (byte)(sequenceNumber >> 8);
            rtpHeader[3] = (byte)(sequenceNumber & 0xFF);
            
            // Timestamp (4 bytes, big-endian)
            rtpHeader[4] = (byte)(timestamp >> 24);
            rtpHeader[5] = (byte)(timestamp >> 16);
            rtpHeader[6] = (byte)(timestamp >> 8);
            rtpHeader[7] = (byte)(timestamp & 0xFF);
            
            // SSRC (4 bytes, big-endian)
            rtpHeader[8] = (byte)(ssrc >> 24);
            rtpHeader[9] = (byte)(ssrc >> 16);
            rtpHeader[10] = (byte)(ssrc >> 8);
            rtpHeader[11] = (byte)(ssrc & 0xFF);
            
            // JPEG Header for RFC 2435
            jpegHeader[0] = 0; // Type-specific
            jpegHeader[1] = (byte)(fragmentOffset >> 16); // Fragment Offset (3 bytes, big-endian)
            jpegHeader[2] = (byte)(fragmentOffset >> 8);
            jpegHeader[3] = (byte)(fragmentOffset & 0xFF);
            jpegHeader[4] = 1; // Type (JPEG type, 1 = YUV422)
            jpegHeader[5] = 80; // Q (Quality factor, 80 for good quality)
            jpegHeader[6] = (byte)(width / 8); // Width / 8
            jpegHeader[7] = (byte)(height / 8); // Height / 8
            
            // Combine all parts
            var packet = new byte[rtpHeader.Length + jpegHeader.Length + jpegData.Length];
            Array.Copy(rtpHeader, 0, packet, 0, rtpHeader.Length);
            Array.Copy(jpegHeader, 0, packet, rtpHeader.Length, jpegHeader.Length);
            Array.Copy(jpegData, 0, packet, rtpHeader.Length + jpegHeader.Length, jpegData.Length);
            
            return packet;
        }

        private byte[] CapturePanel()
        {
            if (_panelConfig.PanelHandle == IntPtr.Zero || _panelConfig.PanelHandle == IntPtr.MaxValue)
            {
                System.Diagnostics.Debug.WriteLine("CapturePanel: Invalid panel handle");
                return null;
            }

            try
            {
                // Check if window still exists
                var caption = WindowActionManager.GetWindowCaption(_panelConfig.PanelHandle);
                if (string.IsNullOrEmpty(caption))
                {
                    System.Diagnostics.Debug.WriteLine("CapturePanel: Window caption is empty - window may be closed");
                    return null;
                }

                var windowRect = WindowActionManager.GetWindowRectangle(_panelConfig.PanelHandle);
                if (windowRect.Width <= 0 || windowRect.Height <= 0)
                {
                    System.Diagnostics.Debug.WriteLine($"CapturePanel: Invalid window dimensions {windowRect.Width}x{windowRect.Height}");
                    return null;
                }

                System.Diagnostics.Debug.WriteLine($"CapturePanel: Capturing panel '{_panelConfig.PanelName}' - Handle: {_panelConfig.PanelHandle:X8}, Size: {windowRect.Width}x{windowRect.Height}");

                // Try direct window capture WITHOUT forcing visibility
                var bitmap = CaptureWindowDirectlyWithoutVisibility(_panelConfig.PanelHandle);
                if (bitmap == null)
                {
                    System.Diagnostics.Debug.WriteLine("CapturePanel: Direct capture failed, trying alternative methods");
                    
                    // Try with minimal visibility setup (but don't force activation)
                    bitmap = CaptureWindowWithMinimalVisibility(_panelConfig.PanelHandle);
                    
                    if (bitmap == null)
                    {
                        System.Diagnostics.Debug.WriteLine("CapturePanel: All capture methods failed");
                        return null;
                    }
                }

                try
                {
                    // Convert to quality settings
                    var (targetWidth, targetHeight, _) = GetQualitySettings();
                    
                    // Ensure we don't upscale beyond original size
                    if (targetWidth > bitmap.Width) targetWidth = bitmap.Width;
                    if (targetHeight > bitmap.Height) targetHeight = bitmap.Height;
                    
                    using (var resizedBitmap = new Bitmap(bitmap, targetWidth, targetHeight))
                    {
                        var jpegData = BitmapToJpeg(resizedBitmap, GetJpegQuality());
                        System.Diagnostics.Debug.WriteLine($"CapturePanel: Successfully captured {jpegData.Length} bytes for panel '{_panelConfig.PanelName}'");
                        return jpegData;
                    }
                }
                finally
                {
                    bitmap?.Dispose();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error capturing panel '{_panelConfig.PanelName}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Captures window content directly without forcing visibility changes
        /// This method attempts to capture the panel content regardless of its current visibility state
        /// </summary>
        private Bitmap CaptureWindowDirectlyWithoutVisibility(IntPtr windowHandle)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"CaptureWindowDirectlyWithoutVisibility: Starting capture for handle {windowHandle:X8}");
                
                // Get window device context without visibility requirements
                var windowDC = GetWindowDC(windowHandle);
                if (windowDC == IntPtr.Zero)
                {
                    System.Diagnostics.Debug.WriteLine("CaptureWindowDirectlyWithoutVisibility: Failed to get window DC");
                    return null;
                }

                try
                {
                    // Get client area dimensions
                    GetClientRect(windowHandle, out var clientRect);
                    var clientWidth = clientRect.Right - clientRect.Left;
                    var clientHeight = clientRect.Bottom - clientRect.Top;
                    
                    System.Diagnostics.Debug.WriteLine($"CaptureWindowDirectlyWithoutVisibility: Client area {clientWidth}x{clientHeight}");
                    
                    if (clientWidth <= 0 || clientHeight <= 0)
                    {
                        System.Diagnostics.Debug.WriteLine("CaptureWindowDirectlyWithoutVisibility: Invalid client dimensions");
                        return null;
                    }

                    // Create bitmap for capture
                    var bitmap = new Bitmap(clientWidth, clientHeight);
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        var hdc = graphics.GetHdc();
                        try
                        {
                            // Attempt direct BitBlt from window DC
                            var success = BitBlt(hdc, 0, 0, clientWidth, clientHeight, 
                                               windowDC, 0, 0, SRCCOPY);
                            
                            if (!success)
                            {
                                System.Diagnostics.Debug.WriteLine("CaptureWindowDirectlyWithoutVisibility: BitBlt failed");
                                bitmap.Dispose();
                                return null;
                            }
                            
                            System.Diagnostics.Debug.WriteLine("CaptureWindowDirectlyWithoutVisibility: BitBlt successful");
                        }
                        finally
                        {
                            graphics.ReleaseHdc(hdc);
                        }
                    }

                    return bitmap;
                }
                finally
                {
                    ReleaseDC(windowHandle, windowDC);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in CaptureWindowDirectlyWithoutVisibility: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Captures window with minimal visibility setup - tries to work with hidden windows
        /// by temporarily showing them without activation
        /// </summary>
        private Bitmap CaptureWindowWithMinimalVisibility(IntPtr windowHandle)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"CaptureWindowWithMinimalVisibility: Attempting minimal visibility capture for handle {windowHandle:X8}");
                
                bool wasVisible = IsWindowVisible(windowHandle);
                bool needsRestore = false;
                
                // If window is not visible, try to show it without activation
                if (!wasVisible)
                {
                    System.Diagnostics.Debug.WriteLine("CaptureWindowWithMinimalVisibility: Window not visible, showing without activation");
                    ShowWindow(windowHandle, SW_SHOWNOACTIVATE);
                    needsRestore = true;
                    
                    // Give it a moment to render
                    Thread.Sleep(50);
                }

                // Force a paint message to update content
                SendMessage(windowHandle, WM_PAINT, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(10);

                // Try capture
                var bitmap = CaptureWindowDirectly(windowHandle);
                
                // Restore original visibility state if we changed it
                if (needsRestore && !wasVisible)
                {
                    System.Diagnostics.Debug.WriteLine("CaptureWindowWithMinimalVisibility: Restoring original visibility state");
                    ShowWindow(windowHandle, 0); // Hide again
                }

                return bitmap;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in CaptureWindowWithMinimalVisibility: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Handles panel visibility based on StreamLocalPanel setting
        /// When streaming starts and StreamLocalPanel is false, hides the panel
        /// When streaming stops or StreamLocalPanel is true, shows the panel
        /// </summary>
        private void HandlePanelVisibility(bool isStreamingStarted)
        {
            try
            {
                if (_panelConfig.PanelHandle == IntPtr.Zero || _panelConfig.PanelHandle == IntPtr.MaxValue)
                {
                    System.Diagnostics.Debug.WriteLine("HandlePanelVisibility: Invalid panel handle, cannot control visibility");
                    return;
                }

                bool shouldShowPanel = !isStreamingStarted || _panelConfig.RTSPConfig.StreamLocalPanel;
                
                System.Diagnostics.Debug.WriteLine($"HandlePanelVisibility: Panel '{_panelConfig.PanelName}' - StreamingStarted: {isStreamingStarted}, StreamLocalPanel: {_panelConfig.RTSPConfig.StreamLocalPanel}, ShouldShow: {shouldShowPanel}");

                if (shouldShowPanel)
                {
                    // Show the panel (restore to normal state)
                    System.Diagnostics.Debug.WriteLine($"HandlePanelVisibility: Showing panel '{_panelConfig.PanelName}'");
                    ShowWindow(_panelConfig.PanelHandle, SW_SHOWNOACTIVATE);
                }
                else
                {
                    // Hide the panel when streaming and StreamLocalPanel is false
                    System.Diagnostics.Debug.WriteLine($"HandlePanelVisibility: Hiding panel '{_panelConfig.PanelName}' for streaming without local display");
                    ShowWindow(_panelConfig.PanelHandle, 0); // SW_HIDE
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"HandlePanelVisibility: Error controlling panel visibility: {ex.Message}");
            }
        }

        /// <summary>
        /// Updates panel visibility when StreamLocalPanel setting changes during active streaming
        /// This allows changing the visibility without restarting the entire stream
        /// </summary>
        public void UpdatePanelVisibility()
        {
            if (_isRunning)
            {
                HandlePanelVisibility(true);
            }
        }

        private Bitmap CaptureWindowDirectly(IntPtr windowHandle)
        {
            try
            {
                // Force window to refresh/update before capture
                ForceWindowUpdate(windowHandle);
                
                // Get window device context
                var windowDC = GetWindowDC(windowHandle);
                if (windowDC == IntPtr.Zero)
                    return null;

                try
                {
                    // Get window dimensions
                    var windowRect = WindowActionManager.GetWindowRectangle(windowHandle);
                    
                    // Get client area dimensions (content without borders/titlebar)
                    GetClientRect(windowHandle, out var clientRect);
                    var clientWidth = clientRect.Right - clientRect.Left;
                    var clientHeight = clientRect.Bottom - clientRect.Top;
                    
                    if (clientWidth <= 0 || clientHeight <= 0)
                        return null;

                    // Create bitmap for capture
                    var bitmap = new Bitmap(clientWidth, clientHeight);
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        var hdc = graphics.GetHdc();
                        try
                        {
                            // Copy window client area directly to bitmap
                            // This captures the rendered content without screen coordinates
                            var success = BitBlt(hdc, 0, 0, clientWidth, clientHeight, 
                                               windowDC, 0, 0, SRCCOPY);
                            
                            if (!success)
                            {
                                bitmap.Dispose();
                                return null;
                            }
                        }
                        finally
                        {
                            graphics.ReleaseHdc(hdc);
                        }
                    }

                    return bitmap;
                }
                finally
                {
                    ReleaseDC(windowHandle, windowDC);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in direct window capture: {ex.Message}");
                return null;
            }
        }

        private void ForceWindowUpdate(IntPtr windowHandle)
        {
            try
            {
                // Send WM_PAINT message to force window refresh
                SendMessage(windowHandle, WM_PAINT, IntPtr.Zero, IntPtr.Zero);
                
                // Force invalidate and redraw
                InvalidateRect(windowHandle, IntPtr.Zero, false);
                UpdateWindow(windowHandle);
                
                // Small delay to allow render completion
                Thread.Sleep(1);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error forcing window update: {ex.Message}");
            }
        }

        private byte[] CaptureFromScreen(Rectangle windowRect)
        {
            // Fallback to screen capture with border adjustments
            var captureRect = new Rectangle(
                windowRect.Left + 8,  // Left border
                windowRect.Top + 32,  // Title bar height  
                windowRect.Width - 16, // Minus left and right borders
                windowRect.Height - 40 // Minus title bar and bottom border
            );

            // Ensure we don't have negative dimensions
            if (captureRect.Width <= 0 || captureRect.Height <= 0)
                captureRect = windowRect;

            using (var bitmap = new Bitmap(captureRect.Width, captureRect.Height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(captureRect.Left, captureRect.Top, 0, 0, 
                    new Size(captureRect.Width, captureRect.Height), CopyPixelOperation.SourceCopy);

                var (targetWidth, targetHeight, _) = GetQualitySettings();
                
                if (targetWidth > captureRect.Width) targetWidth = captureRect.Width;
                if (targetHeight > captureRect.Height) targetHeight = captureRect.Height;
                
                using (var resizedBitmap = new Bitmap(bitmap, targetWidth, targetHeight))
                {
                    return BitmapToJpeg(resizedBitmap, GetJpegQuality());
                }
            }
        }

        private byte[] CreateTestPattern()
        {
            var (width, height, _) = GetQualitySettings();
            
            using (var bitmap = new Bitmap(width, height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                // Create a colorful test pattern
                graphics.Clear(Color.Blue);
                
                // Draw some shapes to verify capture is working
                using (var brush = new SolidBrush(Color.Red))
                {
                    graphics.FillRectangle(brush, 50, 50, 100, 100);
                }
                
                using (var brush = new SolidBrush(Color.Green))
                {
                    graphics.FillEllipse(brush, 200, 50, 100, 100);
                }
                
                using (var brush = new SolidBrush(Color.Yellow))
                {
                    graphics.FillRectangle(brush, 50, 200, 100, 100);
                }
                
                // Add text
                using (var font = new Font("Arial", 16))
                using (var brush = new SolidBrush(Color.White))
                {
                    graphics.DrawString($"RTSP Test Pattern\n{_panelConfig.PanelName}\n{DateTime.Now:HH:mm:ss}", 
                        font, brush, 10, 10);
                }
                
                return BitmapToJpeg(bitmap, GetJpegQuality());
            }
        }

        private byte[] BitmapToJpeg(Bitmap bitmap, long quality)
        {
            using (var memoryStream = new MemoryStream())
            {
                var encoder = ImageCodecInfo.GetImageEncoders()
                    .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
                
                if (encoder != null)
                {
                    var encoderParams = new EncoderParameters(1);
                    encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                    bitmap.Save(memoryStream, encoder, encoderParams);
                }
                else
                {
                    bitmap.Save(memoryStream, ImageFormat.Jpeg);
                }
                
                return memoryStream.ToArray();
            }
        }

        private long GetJpegQuality()
        {
            return _panelConfig.RTSPConfig.Quality switch
            {
                RTSPQuality.Low => 60L,
                RTSPQuality.Medium => 75L,
                RTSPQuality.High => 85L,
                RTSPQuality.Ultra => 95L,
                _ => 75L
            };
        }

        private (int width, int height, int fps) GetQualitySettings()
        {
            return _panelConfig.RTSPConfig.Quality switch
            {
                RTSPQuality.Low => (1280, 720, 15),
                RTSPQuality.Medium => (1920, 1080, 30),
                RTSPQuality.High => (1920, 1080, 60),
                RTSPQuality.Ultra => (2560, 1440, 60),
                _ => (1920, 1080, 30)
            };
        }
        
        #region Event-Driven Capture System
        
        /// <summary>
        /// Sets up Windows Event Hook to capture panel changes in real-time
        /// This eliminates the need for constant polling and ensures we only capture when content actually changes
        /// </summary>
        private void SetupPanelEventHook()
        {
            try
            {
                if (_panelConfig.PanelHandle == IntPtr.Zero || _panelConfig.PanelHandle == IntPtr.MaxValue)
                {
                    System.Diagnostics.Debug.WriteLine("SetupPanelEventHook: Invalid panel handle, cannot setup event hook");
                    return;
                }

                System.Diagnostics.Debug.WriteLine($"SetupPanelEventHook: Setting up event hook for panel '{_panelConfig.PanelName}', Handle: {_panelConfig.PanelHandle:X8}");

                // Create delegate (keep reference to prevent garbage collection)
                _winEventDelegate = new WinEventDelegate(OnPanelWindowEvent);

                // Hook into multiple event types to catch all possible panel updates
                // We need to monitor a broader range of events for MSFS panels
                _winEventHook = SetWinEventHook(
                    0x8000,  // EVENT_OBJECT_CREATE - Window creation/updates
                    0x800F,  // EVENT_OBJECT_LOCATIONCHANGE - Much broader range
                    IntPtr.Zero,
                    _winEventDelegate,
                    0, 0,
                    WINEVENT_OUTOFCONTEXT
                );

                if (_winEventHook == IntPtr.Zero)
                {
                    System.Diagnostics.Debug.WriteLine("SetupPanelEventHook: Failed to set up Windows Event Hook for panel streaming");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"SetupPanelEventHook: Successfully set up Windows Event Hook for panel '{_panelConfig.PanelName}'");
                    
                    // Also setup a timer-based fallback to ensure we get updates even if events miss some
                    SetupTimerBasedFallback();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SetupPanelEventHook: Error setting up panel event hook: {ex.Message}");
            }
        }

        /// <summary>
        /// Sets up a timer-based fallback to capture frames periodically
        /// This ensures we get updates even if Windows events miss some panel changes
        /// </summary>
        private void SetupTimerBasedFallback()
        {
            try
            {
                _fallbackTimer = new System.Timers.Timer(1000); // Every second as fallback
                _fallbackTimer.Elapsed += (sender, args) =>
                {
                    try
                    {
                        // Force a frame capture periodically
                        CaptureFrameOnDemand();
                        System.Diagnostics.Debug.WriteLine($"TimerFallback: Captured fallback frame for panel '{_panelConfig.PanelName}'");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"TimerFallback: Error in fallback capture: {ex.Message}");
                    }
                };
                _fallbackTimer.Start();
                System.Diagnostics.Debug.WriteLine($"SetupTimerBasedFallback: Timer fallback enabled for panel '{_panelConfig.PanelName}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SetupTimerBasedFallback: Error setting up timer fallback: {ex.Message}");
            }
        }

        /// <summary>
        /// Cleans up the Windows Event Hook
        /// </summary>
        private void CleanupPanelEventHook()
        {
            try
            {
                // Stop the timer fallback
                if (_fallbackTimer != null)
                {
                    _fallbackTimer.Stop();
                    _fallbackTimer.Dispose();
                    _fallbackTimer = null;
                    System.Diagnostics.Debug.WriteLine($"CleanupPanelEventHook: Stopped timer fallback for panel '{_panelConfig.PanelName}'");
                }

                // Unhook the Windows event
                if (_winEventHook != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHook);
                    _winEventHook = IntPtr.Zero;
                    System.Diagnostics.Debug.WriteLine($"CleanupPanelEventHook: Cleaned up Windows Event Hook for panel '{_panelConfig.PanelName}'");
                }
                _winEventDelegate = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CleanupPanelEventHook: Error cleaning up panel event hook: {ex.Message}");
            }
        }

        /// <summary>
        /// Windows Event callback - triggered when the panel window changes
        /// This allows us to capture frames only when the panel actually updates
        /// </summary>
        private void OnPanelWindowEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
                                      int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                // Only process events for our specific panel window
                if (hwnd != _panelConfig.PanelHandle)
                    return;

                // Process all object events that might indicate content changes
                if (idObject != 0 && idObject != -4) // Accept window and client area events
                    return;

                System.Diagnostics.Debug.WriteLine($"OnPanelWindowEvent: Panel '{_panelConfig.PanelName}' received event {eventType:X8}, object {idObject}, child {idChild}");

                lock (_updateLock)
                {
                    _hasFrameUpdate = true;
                }

                // Trigger immediate frame capture for this panel change
                Task.Run(() => {
                    try
                    {
                        CaptureFrameOnDemand();
                        System.Diagnostics.Debug.WriteLine($"OnPanelWindowEvent: Triggered on-demand capture for panel '{_panelConfig.PanelName}'");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"OnPanelWindowEvent: Error in on-demand frame capture: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OnPanelWindowEvent: Error in panel event callback: {ex.Message}");
            }
        }

        /// <summary>
        /// Captures a frame immediately when a panel event occurs
        /// This provides real-time content updates without constant polling
        /// </summary>
        private void CaptureFrameOnDemand()
        {
            try
            {
                var frameData = CapturePanel();
                if (frameData != null)
                {
                    lock (_frameLock)
                    {
                        _cachedFrame = frameData;
                    }
                    
                    lock (_updateLock)
                    {
                        _hasFrameUpdate = false; // Reset update flag
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error capturing frame on demand: {ex.Message}");
            }
        }

        /// <summary>
        /// Generates an initial frame when streaming starts
        /// This ensures we have content even if no panel events have occurred yet
        /// </summary>
        private void GenerateInitialFrame()
        {
            try
            {
                // Capture initial frame
                var frameData = CapturePanel();
                if (frameData != null)
                {
                    lock (_frameLock)
                    {
                        _cachedFrame = frameData;
                    }
                }
                else
                {
                    // Generate a placeholder frame if panel capture fails
                    var placeholderFrame = CreateTestPattern();
                    lock (_frameLock)
                    {
                        _cachedFrame = placeholderFrame;
                    }
                }
                
                System.Diagnostics.Debug.WriteLine($"Generated initial frame for panel '{_panelConfig.PanelName}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error generating initial frame: {ex.Message}");
                
                // Fallback to test pattern
                try
                {
                    var fallbackFrame = CreateTestPattern();
                    lock (_frameLock)
                    {
                        _cachedFrame = fallbackFrame;
                    }
                }
                catch (Exception fallbackEx)
                {
                    System.Diagnostics.Debug.WriteLine($"Error creating fallback frame: {fallbackEx.Message}");
                }
            }
        }

        /// <summary>
        /// Gets the current cached frame, capturing a new one if needed
        /// This method is called by the streaming loop when clients request frames
        /// </summary>
        private byte[] GetCurrentFrame()
        {
            lock (_frameLock)
            {
                // Return cached frame if available
                if (_cachedFrame != null)
                    return _cachedFrame;
            }

            // If no cached frame, capture one immediately
            try
            {
                var frameData = CapturePanel();
                if (frameData != null)
                {
                    lock (_frameLock)
                    {
                        _cachedFrame = frameData;
                        return _cachedFrame;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error capturing current frame: {ex.Message}");
            }

            // Fallback to test pattern
            return CreateTestPattern();
        }

        #endregion
    }
}
