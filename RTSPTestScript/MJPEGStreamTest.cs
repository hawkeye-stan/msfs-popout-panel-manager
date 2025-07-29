using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RTSPPluginTest
{
    /// <summary>
    /// MJPEG streaming server that VLC can connect to and display live frames
    /// </summary>
    public class MJPEGStreamTest
    {
        private static bool _isRunning = false;
        private static HttpListener _httpListener;
        private static CancellationTokenSource _cancellationTokenSource;
        private static Task _streamTask;
        private static int _frameCounter = 0;

        public static void Main(string[] args)
        {
            Console.WriteLine("MJPEG Stream Test for VLC");
            Console.WriteLine("=========================");
            Console.WriteLine();
            Console.WriteLine("This test streams live frames to VLC using Motion JPEG over HTTP.");
            Console.WriteLine("Connect VLC to: http://localhost:8080/stream");
            Console.WriteLine();
            Console.WriteLine("Controls:");
            Console.WriteLine("  's' - Start/Stop streaming server");
            Console.WriteLine("  'q' - Quit");
            Console.WriteLine();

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
                    ToggleStreaming();
                }
            }
            
            StopStreaming();
            Console.WriteLine("\nApplication terminated.");
        }

        private static void ToggleStreaming()
        {
            if (_isRunning)
            {
                StopStreaming();
            }
            else
            {
                StartStreaming();
            }
        }

        private static void StartStreaming()
        {
            if (_isRunning) return;

            try
            {
                _isRunning = true;
                _cancellationTokenSource = new CancellationTokenSource();
                _frameCounter = 0;
                
                // Start HTTP listener
                _httpListener = new HttpListener();
                _httpListener.Prefixes.Add("http://localhost:8080/");
                _httpListener.Start();
                
                Console.WriteLine("MJPEG server started on http://localhost:8080/stream");
                Console.WriteLine("Connect VLC to: http://localhost:8080/stream");
                
                // Start the streaming task
                _streamTask = Task.Run(async () => await StreamingLoop(_cancellationTokenSource.Token));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error starting server: {ex.Message}");
                _isRunning = false;
            }
        }

        private static void StopStreaming()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            
            try
            {
                _httpListener?.Stop();
                _httpListener?.Close();
                
                _streamTask?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error stopping server: {ex.Message}");
            }
            
            Console.WriteLine("MJPEG server stopped");
            Console.WriteLine($"Total frames streamed: {_frameCounter}");
        }

        private static async Task StreamingLoop(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var context = await _httpListener.GetContextAsync();
                    
                    // Handle request in background
                    _ = Task.Run(async () => await HandleRequest(context, cancellationToken));
                }
                catch (Exception ex) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error in streaming loop: {ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
            }
        }

        private static async Task HandleRequest(HttpListenerContext context, CancellationToken cancellationToken)
        {
            try
            {
                var request = context.Request;
                var response = context.Response;
                
                Console.WriteLine($"Client connected: {request.RemoteEndPoint} requesting {request.Url.PathAndQuery}");
                
                if (request.Url.AbsolutePath == "/stream")
                {
                    await StreamMJPEG(response, cancellationToken);
                }
                else
                {
                    // Send simple HTML page for other requests
                    var html = @"
<!DOCTYPE html>
<html>
<head><title>MJPEG Stream Test</title></head>
<body>
    <h1>MJPEG Stream Test</h1>
    <p>VLC URL: <a href=""http://localhost:8080/stream"">http://localhost:8080/stream</a></p>
    <p>Browser view:</p>
    <img src=""/stream"" alt=""Live Stream"" style=""max-width: 100%; height: auto;"" />
</body>
</html>";
                    
                    var buffer = Encoding.UTF8.GetBytes(html);
                    response.ContentType = "text/html";
                    response.ContentLength64 = buffer.Length;
                    await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                }
                
                response.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling request: {ex.Message}");
            }
        }

        private static async Task StreamMJPEG(HttpListenerResponse response, CancellationToken cancellationToken)
        {
            const string boundary = "mjpegboundary";
            
            try
            {
                // Set MJPEG headers
                response.ContentType = $"multipart/x-mixed-replace; boundary={boundary}";
                response.StatusCode = 200;
                response.KeepAlive = true;
                
                var outputStream = response.OutputStream;
                var lastStatsTime = DateTime.Now;
                var statsFrameCount = 0;
                
                Console.WriteLine("Started MJPEG stream to client");
                
                while (!cancellationToken.IsCancellationRequested && _isRunning)
                {
                    try
                    {
                        // Capture frame
                        var frameData = CaptureFrame();
                        if (frameData != null)
                        {
                            // Send MJPEG frame
                            var header = $"\r\n--{boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frameData.Length}\r\n\r\n";
                            var headerBytes = Encoding.ASCII.GetBytes(header);
                            
                            await outputStream.WriteAsync(headerBytes, 0, headerBytes.Length);
                            await outputStream.WriteAsync(frameData, 0, frameData.Length);
                            await outputStream.FlushAsync();
                            
                            _frameCounter++;
                            statsFrameCount++;
                            
                            // Show statistics every 5 seconds
                            var now = DateTime.Now;
                            if ((now - lastStatsTime).TotalSeconds >= 5)
                            {
                                var actualFps = statsFrameCount / (now - lastStatsTime).TotalSeconds;
                                Console.WriteLine($"Streaming - Frames: {_frameCounter:N0} | FPS: {actualFps:F1} | Size: {frameData.Length:N0} bytes | Time: {now:HH:mm:ss}");
                                
                                lastStatsTime = now;
                                statsFrameCount = 0;
                            }
                        }
                        
                        // Target 30 FPS
                        await Task.Delay(33, cancellationToken);
                    }
                    catch (Exception ex) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Error streaming frame: {ex.Message}");
                        break;
                    }
                }
                
                Console.WriteLine("MJPEG stream ended");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in MJPEG stream: {ex.Message}");
            }
        }

        private static byte[] CaptureFrame()
        {
            try
            {
                const int width = 1280;
                const int height = 720;
                
                using (var bitmap = new Bitmap(width, height))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    // Create dynamic background based on time
                    var time = DateTime.Now;
                    var r = (int)(127 + 127 * Math.Sin(time.Second * Math.PI / 30));
                    var g = (int)(127 + 127 * Math.Sin((time.Second + 10) * Math.PI / 30));
                    var b = (int)(127 + 127 * Math.Sin((time.Second + 20) * Math.PI / 30));
                    graphics.Clear(Color.FromArgb(r, g, b));
                    
                    // Add test pattern and information
                    DrawTestContent(graphics, width, height, time);
                    
                    // Convert to JPEG with 75% quality
                    return BitmapToJpeg(bitmap, 75);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error capturing frame: {ex.Message}");
                return null;
            }
        }

        private static void DrawTestContent(Graphics graphics, int width, int height, DateTime time)
        {
            // Draw text information
            using (var font = new Font("Arial", 32, FontStyle.Bold))
            using (var brush = new SolidBrush(Color.White))
            using (var shadowBrush = new SolidBrush(Color.Black))
            {
                var text = $"MJPEG Live Stream\n" +
                          $"Time: {time:HH:mm:ss.fff}\n" +
                          $"Frame: {_frameCounter + 1:N0}\n" +
                          $"Resolution: {width}x{height}\n" +
                          $"VLC Stream Test";
                
                var textRect = new RectangleF(50, 50, width - 100, height - 200);
                
                // Draw shadow
                var shadowRect = new RectangleF(textRect.X + 4, textRect.Y + 4, textRect.Width, textRect.Height);
                graphics.DrawString(text, font, shadowBrush, shadowRect);
                
                // Draw main text
                graphics.DrawString(text, font, brush, textRect);
            }
            
            // Draw animated circle
            var centerX = width / 2;
            var centerY = height - 150;
            var radius = 100;
            var angle = (time.Millisecond * Math.PI * 2) / 1000;
            
            var circleX = (int)(centerX + radius * Math.Cos(angle));
            var circleY = (int)(centerY + radius * Math.Sin(angle));
            
            using (var pen = new Pen(Color.Yellow, 12))
            {
                graphics.DrawEllipse(pen, circleX - 40, circleY - 40, 80, 80);
            }
            
            // Draw animated progress bar
            var progressWidth = (int)(width * 0.8);
            var progressHeight = 30;
            var progressX = (width - progressWidth) / 2;
            var progressY = height - 80;
            
            var progress = (time.Second % 10) / 10.0; // 10 second cycle
            var fillWidth = (int)(progressWidth * progress);
            
            using (var borderPen = new Pen(Color.White, 3))
            using (var fillBrush = new SolidBrush(Color.LimeGreen))
            {
                graphics.DrawRectangle(borderPen, progressX, progressY, progressWidth, progressHeight);
                graphics.FillRectangle(fillBrush, progressX + 2, progressY + 2, fillWidth - 4, progressHeight - 4);
            }
            
            // Draw FPS indicator
            using (var fpsBrush = new SolidBrush(Color.Orange))
            using (var fpsFont = new Font("Arial", 16, FontStyle.Bold))
            {
                graphics.FillRectangle(fpsBrush, width - 120, 20, 100, 50);
                graphics.DrawString("30 FPS", fpsFont, new SolidBrush(Color.Black), width - 115, 35);
            }
        }

        private static byte[] BitmapToJpeg(Bitmap bitmap, long quality)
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
    }
}
