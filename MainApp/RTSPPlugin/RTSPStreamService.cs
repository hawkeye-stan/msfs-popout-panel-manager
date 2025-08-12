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
        private UdpClient _rtpClient;
        private IPEndPoint _clientRtpEndpoint;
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
                            _clientRtpEndpoint = new IPEndPoint(0x0100007F, clientPort); // 127.0.0.1 in network byte order
                            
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
                    var frameData = CapturePanel();
                    if (frameData != null && _rtpClient != null && _clientRtpEndpoint != null)
                    {
                        // Create RTP-JPEG packet
                        var rtpPacket = CreateRtpJpegPacket(frameData, sequenceNumber++, timestamp, ssrc);
                        
                        // Send RTP packet over UDP to client
                        await _rtpClient.SendAsync(rtpPacket, rtpPacket.Length, _clientRtpEndpoint);
                        
                        timestamp += (uint)(90000 / fps); // 90kHz clock for JPEG
                    }

                    await Task.Delay(frameDelay, cancellationToken);
                }
                catch
                {
                    break; // Client disconnected or error
                }
            }
        }

        private byte[] CreateRtpJpegPacket(byte[] jpegData, ushort sequenceNumber, uint timestamp, uint ssrc)
        {
            var (width, height, fps) = GetQualitySettings();
            
            // RTP Header (12 bytes) + JPEG Header (8 bytes) + JPEG data
            var rtpHeader = new byte[12];
            var jpegHeader = new byte[8];
            
            // RTP Header
            rtpHeader[0] = 0x80; // Version 2, no padding, no extension, no CSRC
            rtpHeader[1] = 26;   // Payload type 26 for JPEG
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
            jpegHeader[1] = 0; // Fragment Offset (3 bytes, big-endian)
            jpegHeader[2] = 0;
            jpegHeader[3] = 0;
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
