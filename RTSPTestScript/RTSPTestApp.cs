using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RTSPTestScript
{
    /// <summary>
    /// Simple standalone RTSP test application to verify RTSP streaming functionality
    /// without dependencies on the main popup manager application
    /// </summary>
    public class RTSPTestApp
    {
        private static bool _isRunning = false;
        private static TcpListener _tcpListener;
        private static int _frameCounter = 0;
        private static readonly object _lockObject = new object();

        public static async Task Main(string[] args)
        {
            Console.WriteLine("RTSP Plugin Test Application");
            Console.WriteLine("============================");
            
            var port = 8554;
            var streamName = "test-stream";
            
            Console.WriteLine($"Starting RTSP server on port {port}");
            Console.WriteLine($"Stream URL: rtsp://localhost:{port}/{streamName}");
            Console.WriteLine("Press 'q' to quit");
            
            // Start the RTSP server
            await StartRTSPServer(port, streamName);
            
            // Wait for user input to quit
            while (true)
            {
                var key = Console.ReadKey(true);
                if (key.KeyChar == 'q' || key.KeyChar == 'Q')
                {
                    break;
                }
            }
            
            StopRTSPServer();
            Console.WriteLine("\nRTSP server stopped.");
        }

        private static async Task StartRTSPServer(int port, string streamName)
        {
            try
            {
                _tcpListener = new TcpListener(IPAddress.Any, port);
                _tcpListener.Start();
                _isRunning = true;
                
                Console.WriteLine($"RTSP server listening on port {port}");
                
                // Start frame generation task
                _ = Task.Run(GenerateFrames);
                
                // Accept client connections
                while (_isRunning)
                {
                    try
                    {
                        var tcpClient = await _tcpListener.AcceptTcpClientAsync();
                        Console.WriteLine($"Client connected: {tcpClient.Client.RemoteEndPoint}");
                        
                        // Handle client in separate task
                        _ = Task.Run(() => HandleClient(tcpClient, streamName));
                    }
                    catch (ObjectDisposedException)
                    {
                        // Server was stopped
                        break;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Error accepting client: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error starting RTSP server: {ex.Message}");
            }
        }

        private static void StopRTSPServer()
        {
            _isRunning = false;
            _tcpListener?.Stop();
        }

        private static async Task HandleClient(TcpClient client, string streamName)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream))
                using (var writer = new StreamWriter(stream) { AutoFlush = true })
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null && _isRunning)
                    {
                        Console.WriteLine($"Received: {line}");
                        
                        if (line.StartsWith("OPTIONS"))
                        {
                            await SendOptionsResponse(writer);
                        }
                        else if (line.StartsWith("DESCRIBE"))
                        {
                            await SendDescribeResponse(writer, streamName);
                        }
                        else if (line.StartsWith("SETUP"))
                        {
                            await SendSetupResponse(writer);
                        }
                        else if (line.StartsWith("PLAY"))
                        {
                            await SendPlayResponse(writer);
                            // Start streaming frames
                            await StreamFramesToClient(stream);
                        }
                        else if (string.IsNullOrEmpty(line))
                        {
                            // End of headers
                            continue;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling client: {ex.Message}");
            }
        }

        private static async Task SendOptionsResponse(StreamWriter writer)
        {
            await writer.WriteLineAsync("RTSP/1.0 200 OK");
            await writer.WriteLineAsync("CSeq: 1");
            await writer.WriteLineAsync("Public: OPTIONS, DESCRIBE, SETUP, TEARDOWN, PLAY, PAUSE");
            await writer.WriteLineAsync("");
        }

        private static async Task SendDescribeResponse(StreamWriter writer, string streamName)
        {
            var sdp = $@"v=0
o=- 0 0 IN IP4 127.0.0.1
s={streamName}
c=IN IP4 127.0.0.1
t=0 0
m=video 0 RTP/AVP 96
a=rtpmap:96 H264/90000
a=control:track1";

            await writer.WriteLineAsync("RTSP/1.0 200 OK");
            await writer.WriteLineAsync("CSeq: 2");
            await writer.WriteLineAsync("Content-Type: application/sdp");
            await writer.WriteLineAsync($"Content-Length: {Encoding.UTF8.GetByteCount(sdp)}");
            await writer.WriteLineAsync("");
            await writer.WriteAsync(sdp);
        }

        private static async Task SendSetupResponse(StreamWriter writer)
        {
            await writer.WriteLineAsync("RTSP/1.0 200 OK");
            await writer.WriteLineAsync("CSeq: 3");
            await writer.WriteLineAsync("Transport: RTP/AVP;unicast;client_port=8000-8001;server_port=8002-8003");
            await writer.WriteLineAsync("Session: 12345678");
            await writer.WriteLineAsync("");
        }

        private static async Task SendPlayResponse(StreamWriter writer)
        {
            await writer.WriteLineAsync("RTSP/1.0 200 OK");
            await writer.WriteLineAsync("CSeq: 4");
            await writer.WriteLineAsync("Session: 12345678");
            await writer.WriteLineAsync("");
        }

        private static async Task StreamFramesToClient(NetworkStream stream)
        {
            Console.WriteLine("Starting frame streaming...");
            
            while (_isRunning)
            {
                try
                {
                    var frameData = GenerateTestFrame();
                    if (frameData != null)
                    {
                        // Simple frame transmission (in real RTSP this would be RTP packets)
                        await stream.WriteAsync(frameData, 0, frameData.Length);
                    }
                    
                    await Task.Delay(33); // ~30 FPS
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error streaming frame: {ex.Message}");
                    break;
                }
            }
        }

        private static async Task GenerateFrames()
        {
            while (_isRunning)
            {
                lock (_lockObject)
                {
                    _frameCounter++;
                    if (_frameCounter % 30 == 0) // Every second at 30fps
                    {
                        Console.WriteLine($"Generated {_frameCounter} frames");
                    }
                }
                await Task.Delay(33); // ~30 FPS
            }
        }

        private static byte[] GenerateTestFrame()
        {
            try
            {
                // Create a test image with changing content
                using (var bitmap = new Bitmap(640, 480))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    // Fill background with color that changes over time
                    var time = DateTime.Now;
                    var colorValue = (int)(127 + 127 * Math.Sin(time.Second * Math.PI / 30));
                    var bgColor = Color.FromArgb(colorValue, colorValue / 2, 255 - colorValue);
                    graphics.Clear(bgColor);
                    
                    // Add some text
                    using (var font = new Font("Arial", 24, FontStyle.Bold))
                    using (var brush = new SolidBrush(Color.White))
                    {
                        var text = $"RTSP Test Stream\n{DateTime.Now:HH:mm:ss}\nFrame: {_frameCounter}";
                        var textRect = new RectangleF(50, 50, 540, 380);
                        graphics.DrawString(text, font, brush, textRect);
                    }
                    
                    // Add a moving rectangle
                    var rectX = (int)(50 + 200 * Math.Sin(time.Millisecond * Math.PI / 500));
                    var rectY = (int)(200 + 100 * Math.Cos(time.Millisecond * Math.PI / 500));
                    using (var pen = new Pen(Color.Red, 3))
                    {
                        graphics.DrawRectangle(pen, rectX, rectY, 100, 60);
                    }
                    
                    // Convert to JPEG bytes
                    using (var memoryStream = new MemoryStream())
                    {
                        bitmap.Save(memoryStream, ImageFormat.Jpeg);
                        return memoryStream.ToArray();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error generating test frame: {ex.Message}");
                return null;
            }
        }
    }
}
