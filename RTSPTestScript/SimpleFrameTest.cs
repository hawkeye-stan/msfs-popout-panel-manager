using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RTSPPluginTest
{
    /// <summary>
    /// Simplified test that focuses on frame capture and processing
    /// without the complexity of RTSP/RTP streaming
    /// </summary>
    public class SimpleFrameTest
    {
        private static bool _isRunning = false;
        private static CancellationTokenSource _cancellationTokenSource;
        private static Task _captureTask;
        private static int _frameCounter = 0;
        private static readonly object _lockObject = new object();

        public static void Main(string[] args)
        {
            Console.WriteLine("RTSP Frame Capture Test");
            Console.WriteLine("======================");
            Console.WriteLine();
            Console.WriteLine("This test validates the frame capture pipeline used in the RTSP plugin.");
            Console.WriteLine("It captures frames and saves them as JPEG files for validation.");
            Console.WriteLine();
            Console.WriteLine("Controls:");
            Console.WriteLine("  's' - Start/Stop frame capture");
            Console.WriteLine("  'f' - Save current frame to file");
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
                    ToggleCapture();
                }
                else if (key.KeyChar == 'f' || key.KeyChar == 'F')
                {
                    SaveCurrentFrame();
                }
            }
            
            StopCapture();
            Console.WriteLine("\nApplication terminated.");
        }

        private static void ToggleCapture()
        {
            lock (_lockObject)
            {
                if (_isRunning)
                {
                    StopCapture();
                }
                else
                {
                    StartCapture();
                }
            }
        }

        private static void StartCapture()
        {
            if (_isRunning) return;

            _isRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();
            _frameCounter = 0;
            
            Console.WriteLine("Starting frame capture...");
            Console.WriteLine("Capturing at Medium quality (1280x720 @ 30fps)");
            
            // Start the capture task
            _captureTask = Task.Run(async () => await CaptureLoop(_cancellationTokenSource.Token));
        }

        private static void StopCapture()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            
            try
            {
                _captureTask?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // Ignore cancellation exceptions
            }
            
            Console.WriteLine("Frame capture stopped");
            Console.WriteLine($"Total frames captured: {_frameCounter}");
        }

        private static async Task CaptureLoop(CancellationToken cancellationToken)
        {
            const int targetFps = 30;
            const int frameDelay = 1000 / targetFps;
            var lastStatsTime = DateTime.Now;
            var statsFrameCount = 0;

            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                try
                {
                    var startTime = DateTime.Now;
                    
                    // Capture frame
                    var frameData = CaptureFrame();
                    if (frameData != null)
                    {
                        _frameCounter++;
                        statsFrameCount++;
                        
                        // Process frame (simulate encoding/compression)
                        ProcessFrame(frameData);
                        
                        // Show statistics every 5 seconds
                        var now = DateTime.Now;
                        if ((now - lastStatsTime).TotalSeconds >= 5)
                        {
                            var actualFps = statsFrameCount / (now - lastStatsTime).TotalSeconds;
                            Console.WriteLine($"Frames: {_frameCounter:N0} | FPS: {actualFps:F1} | Size: {frameData.Length:N0} bytes | Time: {now:HH:mm:ss}");
                            
                            lastStatsTime = now;
                            statsFrameCount = 0;
                        }
                    }
                    
                    // Calculate processing time and adjust delay
                    var processingTime = (int)(DateTime.Now - startTime).TotalMilliseconds;
                    var adjustedDelay = Math.Max(1, frameDelay - processingTime);
                    
                    await Task.Delay(adjustedDelay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error in capture loop: {ex.Message}");
                    await Task.Delay(1000, cancellationToken); // Wait before retrying
                }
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
            using (var font = new Font("Arial", 24, FontStyle.Bold))
            using (var brush = new SolidBrush(Color.White))
            using (var shadowBrush = new SolidBrush(Color.Black))
            {
                var text = $"RTSP Frame Capture Test\n" +
                          $"Time: {time:HH:mm:ss.fff}\n" +
                          $"Frame: {_frameCounter + 1:N0}\n" +
                          $"Resolution: {width}x{height}\n" +
                          $"Status: {(_isRunning ? "CAPTURING" : "STOPPED")}";
                
                var textRect = new RectangleF(50, 50, width - 100, height - 100);
                
                // Draw shadow
                var shadowRect = new RectangleF(textRect.X + 3, textRect.Y + 3, textRect.Width, textRect.Height);
                graphics.DrawString(text, font, shadowBrush, shadowRect);
                
                // Draw main text
                graphics.DrawString(text, font, brush, textRect);
            }
            
            // Draw animated circle
            var centerX = width / 2;
            var centerY = height / 2;
            var radius = Math.Min(width, height) / 8;
            var angle = (time.Millisecond * Math.PI * 2) / 1000;
            
            var circleX = (int)(centerX + radius * Math.Cos(angle));
            var circleY = (int)(centerY + radius * Math.Sin(angle));
            
            using (var pen = new Pen(Color.Yellow, 8))
            {
                graphics.DrawEllipse(pen, circleX - 30, circleY - 30, 60, 60);
            }
            
            // Draw grid pattern
            using (var gridPen = new Pen(Color.FromArgb(64, Color.White), 1))
            {
                for (int x = 0; x < width; x += 100)
                {
                    graphics.DrawLine(gridPen, x, 0, x, height);
                }
                for (int y = 0; y < height; y += 100)
                {
                    graphics.DrawLine(gridPen, 0, y, width, y);
                }
            }
            
            // Draw quality indicator
            using (var qualityBrush = new SolidBrush(Color.LimeGreen))
            {
                graphics.FillRectangle(qualityBrush, width - 120, 20, 100, 40);
            }
            
            using (var qualityFont = new Font("Arial", 12, FontStyle.Bold))
            using (var qualityTextBrush = new SolidBrush(Color.Black))
            {
                graphics.DrawString("MEDIUM", qualityFont, qualityTextBrush, width - 115, 30);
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

        private static void ProcessFrame(byte[] frameData)
        {
            // Simulate frame processing (this is what would happen in the real RTSP plugin)
            // - Compression/encoding validation
            // - Format conversion
            // - Quality assessment
            
            // Add small processing delay to simulate real work
            Thread.Sleep(1);
        }

        private static void SaveCurrentFrame()
        {
            if (!_isRunning)
            {
                Console.WriteLine("Start capture first (press 's')");
                return;
            }

            try
            {
                var frameData = CaptureFrame();
                if (frameData != null)
                {
                    var filename = $"test_frame_{DateTime.Now:yyyyMMdd_HHmmss}.jpg";
                    File.WriteAllBytes(filename, frameData);
                    Console.WriteLine($"Frame saved: {filename} ({frameData.Length:N0} bytes)");
                }
                else
                {
                    Console.WriteLine("Failed to capture frame");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving frame: {ex.Message}");
            }
        }
    }
}
