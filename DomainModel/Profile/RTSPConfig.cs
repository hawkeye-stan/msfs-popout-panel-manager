using MSFSPopoutPanelManager.Shared;
using Newtonsoft.Json;
using System;
using Newtonsoft.Json.Converters;

namespace MSFSPopoutPanelManager.DomainModel.Profile
{
    public class RTSPConfig : ObservableObject
    {
        private static Func<int> _getGlobalPortFunc;
        
        public RTSPConfig()
        {
            IsEnabled = false;
            Quality = RTSPQuality.Medium;
            MaxClients = 5;
            StreamLocalPanel = true;
        }

        public static void SetGlobalPortProvider(Func<int> getGlobalPortFunc)
        {
            _getGlobalPortFunc = getGlobalPortFunc;
        }

        public bool IsEnabled { get; set; }

        [JsonConverter(typeof(StringEnumConverter))]
        public RTSPQuality Quality { get; set; } = RTSPQuality.Medium;

        public int MaxClients { get; set; } = 5;

        public bool StreamLocalPanel { get; set; } = true;

        [JsonIgnore]
        public string StreamUrl => GetStreamUrl();

        [JsonIgnore]
        public string QualityDescription => Quality switch
        {
            RTSPQuality.Low => "Low (720p, 15fps)",
            RTSPQuality.Medium => "Medium (1080p, 30fps)",
            RTSPQuality.High => "High (1080p, 60fps)",
            RTSPQuality.Ultra => "Ultra (1440p, 60fps)",
            _ => "Medium (1080p, 30fps)"
        };

        private string GetStreamUrl()
        {
            // Get global RTSP port from app settings
            var globalPort = GetGlobalRTSPPort();
            var panelName = GetPanelName();
            var streamPath = string.IsNullOrEmpty(panelName) ? "stream" : SanitizePanelName(panelName);
            return $"rtsp://localhost:{globalPort}/{streamPath}";
        }

        private static int GetGlobalRTSPPort()
        {
            // Use the provided function to get global port, fallback to 8554
            return _getGlobalPortFunc?.Invoke() ?? 8554;
        }

        public static int GetGlobalPort()
        {
            return GetGlobalRTSPPort();
        }

        private string GetPanelName()
        {
            // Try to get panel name from parent PanelConfig
            // This will be set via dependency injection or context
            return _panelName ?? "panel";
        }

        private string _panelName;
        public void SetPanelName(string panelName)
        {
            _panelName = panelName;
            OnPropertyChanged(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(StreamUrl)));
        }

        public static string SanitizePanelName(string panelName)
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
