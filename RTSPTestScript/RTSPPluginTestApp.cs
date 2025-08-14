using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

namespace RTSPPluginTest
{
    /// <summary>
    /// Test application that simulates the RTSP plugin functionality
    /// using the same components as the main application
    /// </summary>
    public class RTSPPluginTestApp
    {
        private static bool _isRunning = false;
        private static TestRTSPService _rtspService;
        private static readonly Random _random = new Random();

        public static void Main(string[] args)
        {
            Console.WriteLine("RTSP Plugin Integration Test");
            Console.WriteLine("===========================");
            
            // Create test panel configuration
            var testPanel = CreateTestPanelConfig();
            
            Console.WriteLine($"Test panel created: {testPanel.PanelName}");
            Console.WriteLine($"RTSP URL: rtsp://localhost:8554/{testPanel.PanelName}");
            Console.WriteLine("Press 'q' to quit, 's' to start/stop streaming");
            
            // Create and initialize RTSP service
            _rtspService = new TestRTSPService(testPanel);
            
            // Handle user input
            while (true)
            {
                var key = Console.ReadKey(true);
                if (key.KeyChar == 'q' || key.KeyChar == 'Q')
                {
                    break;
                }
                else if (key.KeyChar == 's' || key.KeyChar == 'S')
                {
                    if (_isRunning)
                    {
                        _rtspService.Stop();
                        _isRunning = false;
                        Console.WriteLine("RTSP streaming stopped");
                    }
                    else
                    {
                        _rtspService.Start();
                        _isRunning = true;
                        Console.WriteLine("RTSP streaming started");
                    }
                }
            }
            
            _rtspService?.Stop();
            Console.WriteLine("\nApplication terminated.");
        }

        private static TestPanelConfig CreateTestPanelConfig()
        {
            return new TestPanelConfig
            {
                PanelName = "TestPanel",
                PanelHandle = new IntPtr(12345), // Fake handle for testing
                Left = 100,
                Top = 100,
                Width = 800,
                Height = 600,
                RTSPConfig = new TestRTSPConfig
                {
                    IsEnabled = true,
                    Quality = RTSPQuality.Medium,
                    MaxClients = 5,
                    StreamLocalPanel = true
                }
            };
        }
    }

    // Test classes that simulate the domain model
    public class TestPanelConfig
    {
        public string PanelName { get; set; }
        public IntPtr PanelHandle { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public TestRTSPConfig RTSPConfig { get; set; }
    }

    public class TestRTSPConfig
    {
        public bool IsEnabled { get; set; }
        public RTSPQuality Quality { get; set; }
        public int MaxClients { get; set; }
        public bool StreamLocalPanel { get; set; }

        public string GetStreamUrl()
        {
            return $"rtsp://localhost:8554/{SanitizePanelName("TestPanel")}";
        }

        private string SanitizePanelName(string panelName)
        {
            return panelName?.Replace(" ", "_").Replace("(", "").Replace(")", "") ?? "unknown";
        }
    }

    public enum RTSPQuality
    {
        Low,
        Medium,
        High,
        Ultra
    }

    // Simplified RTSP service for testing with actual TCP server
    public class TestRTSPService
    {
        private readonly TestPanelConfig _panelConfig;
        private bool _isRunning = false;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _streamTask;
        private Task _serverTask;
        private TcpListener _tcpListener;
        private int _frameCounter = 0;
        private readonly List<TcpClient> _connectedClients = new List<TcpClient>();

        public TestRTSPService(TestPanelConfig panelConfig)
        {
            _panelConfig = panelConfig ?? throw new ArgumentNullException(nameof(panelConfig));
        }

        public void Start()
        {
            if (_isRunning) return;

            _isRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();
            
            Console.WriteLine($"Starting RTSP service for panel: {_panelConfig.PanelName}");
            Console.WriteLine($"Stream URL: {_panelConfig.RTSPConfig.GetStreamUrl()}");
            
            // Start the RTSP server
            _tcpListener = new TcpListener(IPAddress.Any, 8554);
            _tcpListener.Start();
            Console.WriteLine("RTSP server listening on port 8554");
            
            // Start the server task to handle incoming connections
            _serverTask = Task.Run(async () => await ServerLoop(_cancellationTokenSource.Token));
            
            // Start the streaming task
            _streamTask = Task.Run(async () => await StreamLoop(_cancellationTokenSource.Token));
        }

        public void Stop()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            
            try
            {
                _tcpListener?.Stop();
                
                // Close all client connections
                lock (_connectedClients)
                {
                    foreach (var client in _connectedClients.ToList())
                    {
                        try
                        {
                            client.Close();
                        }
                        catch { }
                    }
                    _connectedClients.Clear();
                }
                
                _serverTask?.Wait(TimeSpan.FromSeconds(2));
                _streamTask?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // Ignore cancellation exceptions
            }
            
            Console.WriteLine("RTSP service stopped");
        }

        private async Task ServerLoop(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    if (_tcpListener.Pending())
                    {
                        var tcpClient = await _tcpListener.AcceptTcpClientAsync();
                        Console.WriteLine($"Client connected: {tcpClient.Client.RemoteEndPoint}");
                        
                        lock (_connectedClients)
                        {
                            _connectedClients.Add(tcpClient);
                        }
                        
                        // Handle client in background
                        _ = Task.Run(async () => await HandleClient(tcpClient, cancellationToken));
                    }
                    
                    await Task.Delay(100, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error in server loop: {ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
            }
        }

        private async Task HandleClient(TcpClient client, CancellationToken cancellationToken)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[4096];
                
                while (!cancellationToken.IsCancellationRequested && client.Connected)
                {
                    if (stream.DataAvailable)
                    {
                        var bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                        if (bytesRead > 0)
                        {
                            var request = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                            var response = HandleRTSPRequest(request);
                            
                            if (!string.IsNullOrEmpty(response))
                            {
                                var responseBytes = Encoding.UTF8.GetBytes(response);
                                await stream.WriteAsync(responseBytes, 0, responseBytes.Length, cancellationToken);
                            }
                        }
                    }
                    
                    await Task.Delay(50, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Client handling error: {ex.Message}");
            }
            finally
            {
                lock (_connectedClients)
                {
                    _connectedClients.Remove(client);
                }
                
                try
                {
                    client.Close();
                }
                catch { }
                
                Console.WriteLine("Client disconnected");
            }
        }

        private string HandleRTSPRequest(string request)
        {
            try
            {
                var lines = request.Split('\n');
                if (lines.Length == 0) return null;
                
                var requestLine = lines[0].Trim();
                var cseq = GetHeaderValue(lines, "CSeq") ?? "1";
                
                if (requestLine.StartsWith("OPTIONS"))
                {
                    return $"RTSP/1.0 200 OK\r\n" +
                           $"CSeq: {cseq}\r\n" +
                           $"Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN\r\n" +
                           $"Server: RTSP Test Server\r\n\r\n";
                }
                else if (requestLine.StartsWith("DESCRIBE"))
                {
                    var (width, height, fps) = GetQualitySettings();
                    var sdp = $"v=0\r\n" +
                             $"o=- 0 0 IN IP4 127.0.0.1\r\n" +
                             $"s=Test Stream\r\n" +
                             $"c=IN IP4 0.0.0.0\r\n" +
                             $"t=0 0\r\n" +
                             $"m=video 0 RTP/AVP 26\r\n" +
                             $"a=rtpmap:26 JPEG/90000\r\n" +
                             $"a=framerate:{fps}\r\n" +
                             $"a=framesize:26 {width}-{height}\r\n";
                    
                    return $"RTSP/1.0 200 OK\r\n" +
                           $"CSeq: {cseq}\r\n" +
                           $"Content-Type: application/sdp\r\n" +
                           $"Content-Length: {sdp.Length}\r\n" +
                           $"Server: RTSP Test Server\r\n\r\n" +
                           $"{sdp}";
                }
                else if (requestLine.StartsWith("SETUP"))
                {
                    return $"RTSP/1.0 200 OK\r\n" +
                           $"CSeq: {cseq}\r\n" +
                           $"Transport: RTP/AVP;unicast;client_port=8000-8001;server_port=8002-8003\r\n" +
                           $"Session: 12345678\r\n" +
                           $"Server: RTSP Test Server\r\n\r\n";
                }
                else if (requestLine.StartsWith("PLAY"))
                {
                    return $"RTSP/1.0 200 OK\r\n" +
                           $"CSeq: {cseq}\r\n" +
                           $"Session: 12345678\r\n" +
                           $"RTP-Info: url=rtsp://localhost:8554/TestPanel;seq=1;rtptime=0\r\n" +
                           $"Server: RTSP Test Server\r\n\r\n";
                }
                else if (requestLine.StartsWith("TEARDOWN"))
                {
                    return $"RTSP/1.0 200 OK\r\n" +
                           $"CSeq: {cseq}\r\n" +
                           $"Session: 12345678\r\n" +
                           $"Server: RTSP Test Server\r\n\r\n";
                }
                
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling RTSP request: {ex.Message}");
                return null;
            }
        }

        private string GetHeaderValue(string[] lines, string headerName)
        {
            foreach (var line in lines)
            {
                if (line.StartsWith(headerName + ":", StringComparison.OrdinalIgnoreCase))
                {
                    return line.Substring(headerName.Length + 1).Trim();
                }
            }
            return null;
        }

        private async Task StreamLoop(CancellationToken cancellationToken)
        {
            var (width, height, fps) = GetQualitySettings();
            var frameDelay = 1000 / fps;
            
            Console.WriteLine($"Streaming at {width}x{height} @ {fps}fps");
            
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var frameData = CaptureTestFrame();
                    if (frameData != null)
                    {
                        // Simulate frame processing
                        ProcessFrame(frameData);
                        
                        _frameCounter++;
                        if (_frameCounter % (fps * 5) == 0) // Every 5 seconds
                        {
                            Console.WriteLine($"Streamed {_frameCounter} frames ({frameData.Length} bytes each)");
                        }
                    }
                    
                    await Task.Delay(frameDelay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error in stream loop: {ex.Message}");
                    await Task.Delay(1000, cancellationToken); // Wait before retrying
                }
            }
        }

        private byte[] CaptureTestFrame()
        {
            try
            {
                var (width, height, _) = GetQualitySettings();
                
                using (var bitmap = new Bitmap(width, height))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    // Create dynamic background
                    var time = DateTime.Now;
                    var r = (int)(127 + 127 * Math.Sin(time.Second * Math.PI / 30));
                    var g = (int)(127 + 127 * Math.Sin((time.Second + 10) * Math.PI / 30));
                    var b = (int)(127 + 127 * Math.Sin((time.Second + 20) * Math.PI / 30));
                    graphics.Clear(Color.FromArgb(r, g, b));
                    
                    // Add panel information
                    using (var font = new Font("Arial", Math.Max(16, width / 40), FontStyle.Bold))
                    using (var brush = new SolidBrush(Color.White))
                    using (var shadowBrush = new SolidBrush(Color.Black))
                    {
                        var text = $"RTSP Test Stream\n" +
                                  $"Panel: {_panelConfig.PanelName}\n" +
                                  $"Quality: {_panelConfig.RTSPConfig.Quality}\n" +
                                  $"Resolution: {width}x{height}\n" +
                                  $"Time: {DateTime.Now:HH:mm:ss.fff}\n" +
                                  $"Frame: {_frameCounter + 1}";
                        
                        var textRect = new RectangleF(20, 20, width - 40, height - 40);
                        
                        // Draw shadow
                        var shadowRect = new RectangleF(textRect.X + 2, textRect.Y + 2, textRect.Width, textRect.Height);
                        graphics.DrawString(text, font, shadowBrush, shadowRect);
                        
                        // Draw main text
                        graphics.DrawString(text, font, brush, textRect);
                    }
                    
                    // Add animated elements
                    var centerX = width / 2;
                    var centerY = height / 2;
                    var radius = Math.Min(width, height) / 6;
                    var angle = (time.Millisecond * Math.PI * 2) / 1000;
                    
                    var circleX = (int)(centerX + radius * Math.Cos(angle));
                    var circleY = (int)(centerY + radius * Math.Sin(angle));
                    
                    using (var pen = new Pen(Color.Yellow, 5))
                    {
                        graphics.DrawEllipse(pen, circleX - 25, circleY - 25, 50, 50);
                    }
                    
                    // Add quality indicator
                    var qualityColor = _panelConfig.RTSPConfig.Quality switch
                    {
                        RTSPQuality.Low => Color.Red,
                        RTSPQuality.Medium => Color.Orange,
                        RTSPQuality.High => Color.LightGreen,
                        RTSPQuality.Ultra => Color.LimeGreen,
                        _ => Color.Gray
                    };
                    
                    using (var qualityBrush = new SolidBrush(qualityColor))
                    {
                        graphics.FillRectangle(qualityBrush, width - 100, 20, 80, 30);
                    }
                    
                    // Convert to JPEG
                    using (var memoryStream = new MemoryStream())
                    {
                        var encoder = ImageCodecInfo.GetImageEncoders()
                            .First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                        var encoderParams = new EncoderParameters(1);
                        encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, GetJpegQuality());
                        
                        bitmap.Save(memoryStream, encoder, encoderParams);
                        return memoryStream.ToArray();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error capturing test frame: {ex.Message}");
                return null;
            }
        }

        private void ProcessFrame(byte[] frameData)
        {
            // Simulate frame processing (encoding, streaming, etc.)
            // In a real implementation, this would send the frame via RTSP/RTP
            
            // Add some processing delay to simulate real encoding
            Thread.Sleep(1); // 1ms processing time
        }

        private (int width, int height, int fps) GetQualitySettings()
        {
            return _panelConfig.RTSPConfig.Quality switch
            {
                RTSPQuality.Low => (640, 480, 15),
                RTSPQuality.Medium => (1280, 720, 30),
                RTSPQuality.High => (1920, 1080, 60),
                RTSPQuality.Ultra => (2560, 1440, 60),
                _ => (1280, 720, 30)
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
