using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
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
        private readonly PanelConfig _panelConfig;
        private readonly string _streamPath;
        private HttpListener _httpListener;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _streamingTask;
        private volatile bool _isRunning = false;
        private int _clientCount = 0;
        private int _frameCounter = 0;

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
                        var frameData = CapturePanel();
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
                        
                        await Task.Delay(frameDelay, cancellationToken);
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
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error capturing panel '{_panelConfig.PanelName}': {ex.Message}");
                return null;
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
    }
}
