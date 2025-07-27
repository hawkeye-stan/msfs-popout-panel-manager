using MSFSPopoutPanelManager.Shared;
using Newtonsoft.Json;

namespace MSFSPopoutPanelManager.DomainModel.Profile
{
    public class RTSPConfig : ObservableObject
    {
        public RTSPConfig()
        {
            IsEnabled = false;
            Port = GetNextAvailablePort();
            Quality = RTSPQuality.Medium;
            MaxClients = 5;
            StreamLocalPanel = true;
        }

        public bool IsEnabled { get; set; }

        public int Port { get; set; } = 8554;

        public RTSPQuality Quality { get; set; } = RTSPQuality.Medium;

        public int MaxClients { get; set; } = 5;

        public bool StreamLocalPanel { get; set; } = true;

        [JsonIgnore]
        public string StreamUrl => $"rtsp://localhost:{Port}/panel";

        [JsonIgnore]
        public string QualityDescription => Quality switch
        {
            RTSPQuality.Low => "Low (720p, 15fps)",
            RTSPQuality.Medium => "Medium (1080p, 30fps)",
            RTSPQuality.High => "High (1080p, 60fps)",
            RTSPQuality.Ultra => "Ultra (1440p, 60fps)",
            _ => "Medium (1080p, 30fps)"
        };

        private static int GetNextAvailablePort()
        {
            // Start from 8554 (standard RTSP port) and find next available
            for (int port = 8554; port < 8654; port++)
            {
                if (IsPortAvailable(port))
                    return port;
            }
            return 8554; // Fallback
        }

        private static bool IsPortAvailable(int port)
        {
            try
            {
                var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, port);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public enum RTSPQuality
    {
        Low = 0,    // 720p, 15fps
        Medium = 1, // 1080p, 30fps  
        High = 2,   // 1080p, 60fps
        Ultra = 3   // 1440p, 60fps
    }
}
