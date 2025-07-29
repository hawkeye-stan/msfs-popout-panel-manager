using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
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
        private readonly PanelConfig _panelConfig;
        private readonly string _streamPath;
        private TcpListener _rtspListener;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _streamingTask;
        private volatile bool _isRunning = false;
        private int _clientCount = 0;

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
            _rtspListener?.Stop();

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
            var buffer = new byte[1024];
            var requestData = new StringBuilder();

            try
            {
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                if (bytesRead == 0) return false;

                requestData.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
                string request = requestData.ToString();

                if (request.StartsWith("OPTIONS"))
                {
                    string response = "RTSP/1.0 200 OK\r\n" +
                                    "CSeq: 1\r\n" +
                                    "Public: DESCRIBE, SETUP, TEARDOWN, PLAY, PAUSE\r\n\r\n";
                    
                    byte[] responseBytes = Encoding.UTF8.GetBytes(response);
                    await stream.WriteAsync(responseBytes, 0, responseBytes.Length, cancellationToken);
                    return true;
                }
                else if (request.StartsWith("DESCRIBE"))
                {
                    string sdp = GenerateSDP();
                    string response = $"RTSP/1.0 200 OK\r\n" +
                                    $"CSeq: 2\r\n" +
                                    $"Content-Type: application/sdp\r\n" +
                                    $"Content-Length: {sdp.Length}\r\n\r\n" +
                                    sdp;
                    
                    byte[] responseBytes = Encoding.UTF8.GetBytes(response);
                    await stream.WriteAsync(responseBytes, 0, responseBytes.Length, cancellationToken);
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private string GenerateSDP()
        {
            var (width, height, fps) = GetQualitySettings();
            
            return $"v=0\r\n" +
                   $"o=- 0 0 IN IP4 127.0.0.1\r\n" +
                   $"s=Panel Stream - {_panelConfig.PanelName}\r\n" +
                   $"t=0 0\r\n" +
                   $"m=video 0 RTP/AVP 96\r\n" +
                   $"a=rtpmap:96 H264/90000\r\n" +
                   $"a=framerate:{fps}\r\n" +
                   $"a=width:{width}\r\n" +
                   $"a=height:{height}\r\n";
        }

        private async Task StreamFrames(NetworkStream stream, CancellationToken cancellationToken)
        {
            var (width, height, fps) = GetQualitySettings();
            int frameDelay = 1000 / fps;

            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var frameData = CapturePanel();
                    if (frameData != null)
                    {
                        await stream.WriteAsync(frameData, 0, frameData.Length, cancellationToken);
                    }

                    await Task.Delay(frameDelay, cancellationToken);
                }
                catch
                {
                    break; // Client disconnected
                }
            }
        }

        private byte[] CapturePanel()
        {
            if (_panelConfig.PanelHandle == IntPtr.Zero || _panelConfig.PanelHandle == IntPtr.MaxValue)
                return null;

            try
            {
                // Check if window still exists by trying to get its caption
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

                    // Convert to quality settings
                    var (targetWidth, targetHeight, _) = GetQualitySettings();
                    
                    // Ensure we don't upscale beyond original size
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
                // Log the error but continue
                System.Diagnostics.Debug.WriteLine($"Error capturing panel: {ex.Message}");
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
    }
}
