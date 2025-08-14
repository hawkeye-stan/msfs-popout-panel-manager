using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MSFSPopoutPanelManager.DomainModel.Profile;
using MSFSPopoutPanelManager.WindowsAgent;

namespace MSFSPopoutPanelManager.MainApp.RTSPPlugin
{
    /// <summary>
    /// MJPEG streaming service that provides HTTP-based video streaming
    /// Compatible with VLC and web browsers as an alternative to RTSP
    /// </summary>
    public class MJPEGStreamService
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
        
        // Windows Event Hook for capturing panel changes
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, 
                                                    WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, 
                                                    uint dwFlags);
        
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
                                             int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        
        // Windows Events for tracking panel updates
        private const uint EVENT_OBJECT_STATECHANGE = 0x800A;
        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint EVENT_OBJECT_REORDER = 0x8004;
        private const uint EVENT_OBJECT_FOCUS = 0x8005;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_OBJECT_HIDE = 0x8003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        
        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
        
        private const int SRCCOPY = 0x00CC0020;
        private const uint WM_PAINT = 0x000F;
        private const int SW_RESTORE = 9;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_SHOWMINIMIZED = 2;
        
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
        private HttpListener _httpListener;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _streamingTask;
        private volatile bool _isRunning = false;
        private int _clientCount = 0;
        private int _frameCounter = 0;
        
        // Event-driven capture system
        private IntPtr _winEventHook;
        private WinEventDelegate _winEventDelegate;
        private bool _hasFrameUpdate;
        private readonly object _updateLock = new object();
        private byte[] _cachedFrame;
        private readonly object _frameLock = new object();
        private System.Timers.Timer _fallbackTimer;

        public MJPEGStreamService(PanelConfig panelConfig)
        {
            _panelConfig = panelConfig ?? throw new ArgumentNullException(nameof(panelConfig));
            _streamPath = SanitizePanelName(panelConfig.PanelName ?? "panel");
        }

        public string StreamPath => _streamPath;
        public bool IsRunning => _isRunning;
        public int ClientCount => _clientCount;
        public int FrameCount => _frameCounter;

        private static string SanitizePanelName(string panelName)
        {
            if (string.IsNullOrEmpty(panelName))
                return "panel";
                
            return panelName.Replace(" ", "_")
                           .Replace("/", "_")
                           .Replace("\\", "_")
                           .Replace("?", "_")
                           .Replace("#", "_")
                           .Replace("&", "_")
                           .Replace("=", "_");
        }

        public async Task StartAsync()
        {
            if (_isRunning) return;

            try
            {
                await Task.Delay(1); // Minimal async operation to satisfy compiler
                _isRunning = true;
                _cancellationTokenSource = new CancellationTokenSource();
                _frameCounter = 0;
                
                // Handle panel visibility based on StreamLocalPanel setting
                HandlePanelVisibility(true);
                
                // Setup Windows Event Hook for panel change detection
                SetupPanelEventHook();
                
                // Generate initial frame
                GenerateInitialFrame();
                
                // Get MJPEG port (RTSP port + 1000 for separation)
                var rtspPort = RTSPConfig.GetGlobalRTSPPort();
                var mjpegPort = rtspPort + 1000;
                
                _httpListener = new HttpListener();
                _httpListener.Prefixes.Add($"http://localhost:{mjpegPort}/");
                _httpListener.Start();
                
                _streamingTask = Task.Run(async () => await StreamingLoop(_cancellationTokenSource.Token));
                
                System.Diagnostics.Debug.WriteLine($"MJPEG service started for panel '{_panelConfig.PanelName}' on port {mjpegPort}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                System.Diagnostics.Debug.WriteLine($"Error starting MJPEG service: {ex.Message}");
                throw;
            }
        }

        public async Task StopAsync()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            
            // Clean up Windows Event Hook
            CleanupPanelEventHook();
            
            // Restore panel visibility when stopping stream
            HandlePanelVisibility(false);
            
            try
            {
                _httpListener?.Stop();
                _httpListener?.Close();
                
                if (_streamingTask != null)
                {
                    await _streamingTask.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error stopping MJPEG service: {ex.Message}");
            }
            
            System.Diagnostics.Debug.WriteLine($"MJPEG service stopped for panel '{_panelConfig.PanelName}'");
        }

        private async Task StreamingLoop(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var context = await _httpListener.GetContextAsync();
                    
                    // Handle request in background
                    _ = Task.Run(async () => await HandleRequest(context, cancellationToken));
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error in MJPEG streaming loop: {ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
            }
        }

        private async Task HandleRequest(HttpListenerContext context, CancellationToken cancellationToken)
        {
            try
            {
                var request = context.Request;
                var response = context.Response;
                
                System.Diagnostics.Debug.WriteLine($"MJPEG client connected: {request.RemoteEndPoint} requesting {request.Url.PathAndQuery}");
                
                if (request.Url.AbsolutePath == $"/{_streamPath}" || request.Url.AbsolutePath == "/stream")
                {
                    Interlocked.Increment(ref _clientCount);
                    try
                    {
                        await StreamMJPEG(response, cancellationToken);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _clientCount);
                        System.Diagnostics.Debug.WriteLine($"MJPEG client disconnected from panel '{_panelConfig.PanelName}'");
                    }
                }
                else
                {
                    // Send simple info page
                    await SendInfoPage(response);
                }
                
                response.Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error handling MJPEG request: {ex.Message}");
            }
        }

        private async Task SendInfoPage(HttpListenerResponse response)
        {
            var rtspPort = RTSPConfig.GetGlobalRTSPPort();
            var mjpegPort = rtspPort + 1000;
            
            var html = $@"
<!DOCTYPE html>
<html>
<head>
    <title>MSFS Panel Stream - {_panelConfig.PanelName}</title>
    <style>
        body {{ font-family: Arial, sans-serif; margin: 40px; background: #f5f5f5; }}
        .container {{ background: white; padding: 30px; border-radius: 10px; box-shadow: 0 2px 10px rgba(0,0,0,0.1); }}
        .stream-box {{ border: 2px solid #ccc; padding: 20px; margin: 20px 0; background: #f9f9f9; }}
        img {{ max-width: 100%; height: auto; border: 1px solid #ccc; }}
        .info {{ color: #666; font-size: 14px; }}
        .url {{ font-family: monospace; background: #eee; padding: 5px; border-radius: 3px; }}
    </style>
</head>
<body>
    <div class='container'>
        <h1>MSFS Popout Panel Stream</h1>
        <h2>Panel: {_panelConfig.PanelName}</h2>
        
        <div class='stream-box'>
            <h3>Live MJPEG Stream</h3>
            <div class='info'>Quality: {_panelConfig.RTSPConfig.QualityDescription}</div>
            <div class='info'>Clients Connected: {_clientCount}</div>
            <div class='info'>Frames Streamed: {_frameCounter:N0}</div>
            <br>
            <img src='/{_streamPath}' alt='Live Panel Stream' />
        </div>
        
        <div class='stream-box'>
            <h3>VLC Media Player URLs</h3>
            <p><strong>MJPEG (Recommended):</strong></p>
            <div class='url'>http://localhost:{mjpegPort}/{_streamPath}</div>
            <br>
            <p><strong>RTSP (Alternative):</strong></p>
            <div class='url'>rtsp://localhost:{rtspPort}/{_streamPath}</div>
        </div>
        
        <div class='info'>
            <p>To view in VLC: Media → Open Network Stream → Enter URL above</p>
            <p>MJPEG streams are generally more compatible and easier to debug.</p>
        </div>
    </div>
</body>
</html>";
            
            var buffer = Encoding.UTF8.GetBytes(html);
            response.ContentType = "text/html";
            response.ContentLength64 = buffer.Length;
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        }

        private async Task StreamMJPEG(HttpListenerResponse response, CancellationToken cancellationToken)
        {
            const string boundary = "mjpegboundary";
            
            try
            {
                // Set MJPEG headers
                response.ContentType = $"multipart/x-mixed-replace; boundary={boundary}";
                response.StatusCode = 200;
                response.KeepAlive = true;
                
                var outputStream = response.OutputStream;
                var (_, _, fps) = GetQualitySettings();
                var frameDelay = 1000 / fps;
                
                System.Diagnostics.Debug.WriteLine($"Started MJPEG stream for panel '{_panelConfig.PanelName}' at {fps} FPS");
                
                while (!cancellationToken.IsCancellationRequested && _isRunning && _clientCount < _panelConfig.RTSPConfig.MaxClients)
                {
                    try
                    {
                        // Use cached frame from event-driven system instead of constant capture
                        var frameData = GetCurrentFrame();
                        if (frameData != null)
                        {
                            // Send MJPEG frame
                            var header = $"\r\n--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frameData.Length}\r\n\r\n";
                            var headerBytes = Encoding.ASCII.GetBytes(header);
                            
                            await outputStream.WriteAsync(headerBytes, 0, headerBytes.Length);
                            await outputStream.WriteAsync(frameData, 0, frameData.Length);
                            await outputStream.FlushAsync();
                            
                            Interlocked.Increment(ref _frameCounter);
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
                    catch (Exception) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        break; // Client disconnected or other error
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in MJPEG stream: {ex.Message}");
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
                    System.Diagnostics.Debug.WriteLine("MJPEG HandlePanelVisibility: Invalid panel handle, cannot control visibility");
                    return;
                }

                bool shouldShowPanel = !isStreamingStarted || _panelConfig.RTSPConfig.StreamLocalPanel;
                
                System.Diagnostics.Debug.WriteLine($"MJPEG HandlePanelVisibility: Panel '{_panelConfig.PanelName}' - StreamingStarted: {isStreamingStarted}, StreamLocalPanel: {_panelConfig.RTSPConfig.StreamLocalPanel}, ShouldShow: {shouldShowPanel}");

                if (shouldShowPanel)
                {
                    // Show the panel (restore to normal state)
                    System.Diagnostics.Debug.WriteLine($"MJPEG HandlePanelVisibility: Showing panel '{_panelConfig.PanelName}'");
                    ShowWindow(_panelConfig.PanelHandle, SW_SHOWNOACTIVATE);
                }
                else
                {
                    // Hide the panel when streaming and StreamLocalPanel is false
                    System.Diagnostics.Debug.WriteLine($"MJPEG HandlePanelVisibility: Hiding panel '{_panelConfig.PanelName}' for streaming without local display");
                    ShowWindow(_panelConfig.PanelHandle, 0); // SW_HIDE
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MJPEG HandlePanelVisibility: Error controlling panel visibility: {ex.Message}");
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

        private byte[] CapturePanel()
        {
            if (_panelConfig.PanelHandle == IntPtr.Zero || _panelConfig.PanelHandle == IntPtr.MaxValue)
                return null;

            try
            {
                // Check if window still exists
                var caption = WindowActionManager.GetWindowCaption(_panelConfig.PanelHandle);
                if (string.IsNullOrEmpty(caption))
                    return null;

                var windowRect = WindowActionManager.GetWindowRectangle(_panelConfig.PanelHandle);
                if (windowRect.Width <= 0 || windowRect.Height <= 0)
                    return null;

                // Try window HDC capture WITHOUT forcing visibility
                var bitmap = CaptureWindowDirectly(_panelConfig.PanelHandle);
                if (bitmap == null)
                {
                    // Fallback to screen capture
                    return CaptureFromScreen(windowRect);
                }

                try
                {
                    var (targetWidth, targetHeight, _) = GetQualitySettings();
                    
                    // Don't upscale beyond original size
                    if (targetWidth > bitmap.Width) targetWidth = bitmap.Width;
                    if (targetHeight > bitmap.Height) targetHeight = bitmap.Height;
                    
                    using (var resizedBitmap = new Bitmap(bitmap, targetWidth, targetHeight))
                    {
                        return BitmapToJpeg(resizedBitmap, GetJpegQuality());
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
            // Fallback to screen capture
            using (var bitmap = new Bitmap(windowRect.Width, windowRect.Height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(windowRect.Left, windowRect.Top, 0, 0, 
                    new Size(windowRect.Width, windowRect.Height), CopyPixelOperation.SourceCopy);

                var (targetWidth, targetHeight, _) = GetQualitySettings();
                
                // Don't upscale beyond original size
                if (targetWidth > windowRect.Width) targetWidth = windowRect.Width;
                if (targetHeight > windowRect.Height) targetHeight = windowRect.Height;
                
                using (var resizedBitmap = new Bitmap(bitmap, targetWidth, targetHeight))
                {
                    return BitmapToJpeg(resizedBitmap, GetJpegQuality());
                }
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
                    System.Diagnostics.Debug.WriteLine("MJPEG SetupPanelEventHook: Invalid panel handle, cannot setup event hook");
                    return;
                }

                System.Diagnostics.Debug.WriteLine($"MJPEG SetupPanelEventHook: Setting up event hook for panel '{_panelConfig.PanelName}', Handle: {_panelConfig.PanelHandle:X8}");

                // Create delegate (keep reference to prevent garbage collection)
                _winEventDelegate = new WinEventDelegate(OnPanelWindowEvent);

                // Hook into multiple event types to catch all possible panel updates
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
                    System.Diagnostics.Debug.WriteLine("MJPEG SetupPanelEventHook: Failed to set up Windows Event Hook for panel streaming");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"MJPEG SetupPanelEventHook: Successfully set up Windows Event Hook for panel '{_panelConfig.PanelName}'");
                    
                    // Also setup a timer-based fallback to ensure we get updates even if events miss some
                    SetupTimerBasedFallback();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MJPEG SetupPanelEventHook: Error setting up panel event hook: {ex.Message}");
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
                        System.Diagnostics.Debug.WriteLine($"MJPEG TimerFallback: Captured fallback frame for panel '{_panelConfig.PanelName}'");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"MJPEG TimerFallback: Error in fallback capture: {ex.Message}");
                    }
                };
                _fallbackTimer.Start();
                System.Diagnostics.Debug.WriteLine($"MJPEG SetupTimerBasedFallback: Timer fallback enabled for panel '{_panelConfig.PanelName}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MJPEG SetupTimerBasedFallback: Error setting up timer fallback: {ex.Message}");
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
                    System.Diagnostics.Debug.WriteLine($"MJPEG CleanupPanelEventHook: Stopped timer fallback for panel '{_panelConfig.PanelName}'");
                }

                // Unhook the Windows event
                if (_winEventHook != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHook);
                    _winEventHook = IntPtr.Zero;
                    System.Diagnostics.Debug.WriteLine($"MJPEG CleanupPanelEventHook: Cleaned up Windows Event Hook for panel '{_panelConfig.PanelName}'");
                }
                _winEventDelegate = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MJPEG CleanupPanelEventHook: Error cleaning up panel event hook: {ex.Message}");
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

                // Only process main window events (idObject == 0)
                if (idObject != 0)
                    return;

                lock (_updateLock)
                {
                    _hasFrameUpdate = true;
                }

                // Trigger immediate frame capture for this panel change
                Task.Run(() => {
                    try
                    {
                        CaptureFrameOnDemand();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Error in MJPEG on-demand frame capture: {ex.Message}");
                    }
                });

                System.Diagnostics.Debug.WriteLine($"MJPEG Panel '{_panelConfig.PanelName}' updated - Event: {eventType:X}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in MJPEG panel event callback: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"Error capturing MJPEG frame on demand: {ex.Message}");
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
                    // Generate a test pattern if panel capture fails
                    var placeholderFrame = CreateTestPattern();
                    lock (_frameLock)
                    {
                        _cachedFrame = placeholderFrame;
                    }
                }
                
                System.Diagnostics.Debug.WriteLine($"Generated initial MJPEG frame for panel '{_panelConfig.PanelName}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error generating initial MJPEG frame: {ex.Message}");
                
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
                    System.Diagnostics.Debug.WriteLine($"Error creating MJPEG fallback frame: {fallbackEx.Message}");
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
                System.Diagnostics.Debug.WriteLine($"Error capturing current MJPEG frame: {ex.Message}");
            }

            // Fallback to create test pattern
            try
            {
                return CreateTestPattern();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error creating MJPEG test pattern: {ex.Message}");
                return new byte[0]; // Empty frame as last resort
            }
        }

        /// <summary>
        /// Creates a test pattern for MJPEG when panel capture fails
        /// </summary>
        private byte[] CreateTestPattern()
        {
            var (width, height, _) = GetQualitySettings();
            
            using (var bitmap = new Bitmap(width, height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                // Create a colorful test pattern
                graphics.Clear(Color.DarkBlue);
                
                // Draw MJPEG indicator
                using (var brush = new SolidBrush(Color.White))
                using (var font = new Font("Arial", 24, FontStyle.Bold))
                {
                    var text = $"MJPEG Stream\n{_panelConfig.PanelName}\nNo Panel Content";
                    graphics.DrawString(text, font, brush, 50, 50);
                }
                
                return BitmapToJpeg(bitmap, GetJpegQuality());
            }
        }

        #endregion
    }
}
