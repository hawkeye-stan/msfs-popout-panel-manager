using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MSFSPopoutPanelManager.DomainModel.Profile;
using MSFSPopoutPanelManager.Orchestration;
using MSFSPopoutPanelManager.Shared;

namespace MSFSPopoutPanelManager.MainApp.RTSPPlugin
{
    public class RTSPStreamOrchestrator : BaseOrchestrator
    {
        private readonly Dictionary<Guid, RTSPStreamService> _activeStreams;
        private readonly object _streamLock = new object();

        public RTSPStreamOrchestrator(SharedStorage sharedStorage) : base(sharedStorage)
        {
            _activeStreams = new Dictionary<Guid, RTSPStreamService>();
            
            // Subscribe to profile changes to clean up streams
            ProfileData.OnActiveProfileChanged += (_, _) => StopAllStreams();
        }

        private UserProfile ActiveProfile => ProfileData?.ActiveProfile;

        public void StartPanelStream(PanelConfig panelConfig)
        {
            if (panelConfig?.RTSPConfig == null || !panelConfig.RTSPConfig.IsEnabled)
                return;

            // Don't start streaming if panel hasn't been popped out yet
            if (panelConfig.PanelHandle == IntPtr.Zero || panelConfig.PanelHandle == IntPtr.MaxValue)
            {
                StatusMessageWriter.WriteMessage($"Cannot start RTSP stream for panel '{panelConfig.PanelName}': Panel not popped out", StatusMessageType.Info);
                return;
            }

            lock (_streamLock)
            {
                // Stop existing streams if running
                if (_activeStreams.ContainsKey(panelConfig.Id))
                {
                    StopPanelStream(panelConfig.Id);
                }

                try
                {
                    // Start RTSP stream
                    var rtspService = new RTSPStreamService(panelConfig);
                    rtspService.StartStream();
                    _activeStreams[panelConfig.Id] = rtspService;

                    var globalPort = RTSPConfig.GetGlobalPort();
                    
                    StatusMessageWriter.WriteMessage($"Started RTSP stream for panel '{panelConfig.PanelName}'\nRTSP: rtsp://localhost:{globalPort}/{rtspService.StreamPath}", StatusMessageType.Info);
                }
                catch (Exception ex)
                {
                    StatusMessageWriter.WriteMessage($"Failed to start RTSP stream for panel '{panelConfig.PanelName}': {ex.Message}", StatusMessageType.Error);
                }
            }
        }

        public void StopPanelStream(Guid panelId)
        {
            lock (_streamLock)
            {
                if (_activeStreams.TryGetValue(panelId, out var streamService))
                {
                    streamService.StopStream();
                    _activeStreams.Remove(panelId);
                }
            }
        }

        public void StopAllStreams()
        {
            lock (_streamLock)
            {
                foreach (var kvp in _activeStreams.ToList())
                {
                    kvp.Value.StopStream();
                }
                _activeStreams.Clear();
            }
        }

        public bool IsStreamActive(Guid panelId)
        {
            lock (_streamLock)
            {
                return _activeStreams.ContainsKey(panelId) && _activeStreams[panelId].IsRunning;
            }
        }

        public void UpdatePanelStreamConfig(PanelConfig panelConfig)
        {
            if (panelConfig?.RTSPConfig == null)
                return;

            // Restart stream if config changed and stream is active
            if (IsStreamActive(panelConfig.Id))
            {
                StopPanelStream(panelConfig.Id);
                if (panelConfig.RTSPConfig.IsEnabled)
                {
                    StartPanelStream(panelConfig);
                }
            }
        }

        /// <summary>
        /// Updates only the panel visibility for an active stream (faster than full restart)
        /// Use this when only the StreamLocalPanel setting has changed
        /// </summary>
        public void UpdatePanelVisibility(Guid panelId)
        {
            lock (_streamLock)
            {
                if (_activeStreams.TryGetValue(panelId, out var streamService))
                {
                    streamService.UpdatePanelVisibility();
                }
            }
        }

        public List<RTSPStreamInfo> GetActiveStreams()
        {
            lock (_streamLock)
            {
                return _activeStreams.Select(kvp => new RTSPStreamInfo
                {
                    PanelId = kvp.Key,
                    PanelName = ActiveProfile?.PanelConfigs?.FirstOrDefault(p => p.Id == kvp.Key)?.PanelName ?? "Unknown",
                    Port = RTSPConfig.GetGlobalPort(),
                    StreamPath = kvp.Value.StreamPath,
                    IsRunning = kvp.Value.IsRunning,
                    ClientCount = kvp.Value.ClientCount
                }).ToList();
            }
        }
    }

    public class RTSPStreamInfo
    {
        public Guid PanelId { get; set; }
        public string PanelName { get; set; }
        public int Port { get; set; }
        public string StreamPath { get; set; }
        public bool IsRunning { get; set; }
        public int ClientCount { get; set; }
    }
}
