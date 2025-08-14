using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using MSFSPopoutPanelManager.DomainModel.Profile;
using MSFSPopoutPanelManager.Orchestration;

namespace MSFSPopoutPanelManager.MainApp.RTSPPlugin
{
    public partial class PluginSetupWindow : Window
    {
        private readonly RTSPStreamOrchestrator _orchestrator;
        private readonly DispatcherTimer _refreshTimer;
        private readonly ObservableCollection<RTSPStreamDisplayInfo> _streamInfos;

        public PluginSetupWindow()
        {
            InitializeComponent();
            
            _orchestrator = PluginSetup.GetOrchestrator();
            _streamInfos = new ObservableCollection<RTSPStreamDisplayInfo>();
            ActiveStreamsGrid.ItemsSource = _streamInfos;

            // Setup event handlers
            RefreshButton.Click += RefreshButton_Click;
            StopAllButton.Click += StopAllButton_Click;
            CloseButton.Click += CloseButton_Click;

            // Setup refresh timer
            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _refreshTimer.Tick += RefreshTimer_Tick;
            _refreshTimer.Start();

            RefreshStreamList();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshStreamList();
        }

        private void StopAllButton_Click(object sender, RoutedEventArgs e)
        {
            _orchestrator?.StopAllStreams();
            RefreshStreamList();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            _refreshTimer?.Stop();
            Close();
        }

        private void RefreshTimer_Tick(object sender, EventArgs e)
        {
            RefreshStreamList();
        }

        private void RefreshStreamList()
        {
            if (_orchestrator == null)
                return;

            try
            {
                var streams = _orchestrator.GetActiveStreams();
                _streamInfos.Clear();

                foreach (var stream in streams)
                {
                    _streamInfos.Add(new RTSPStreamDisplayInfo
                    {
                        PanelName = stream.PanelName,
                        Port = stream.Port,
                        StatusText = stream.IsRunning ? "Running" : "Stopped",
                        ClientCount = stream.ClientCount,
                        StreamUrl = $"rtsp://localhost:{stream.Port}/panel"
                    });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error refreshing stream list: {ex.Message}", "Error", 
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _refreshTimer?.Stop();
            base.OnClosed(e);
        }
    }

    public static class PluginSetup
    {
        private static RTSPStreamOrchestrator _rtspOrchestrator;
        private static bool _isInitialized = false;

        public static void Initialize(SharedStorage sharedStorage)
        {
            if (_isInitialized)
                return;

            _rtspOrchestrator = new RTSPStreamOrchestrator(sharedStorage);
            _isInitialized = true;
        }

        public static RTSPStreamOrchestrator GetOrchestrator()
        {
            return _rtspOrchestrator;
        }

        public static void Cleanup()
        {
            _rtspOrchestrator?.StopAllStreams();
            _isInitialized = false;
        }
    }

    public class RTSPStreamDisplayInfo
    {
        public string PanelName { get; set; }
        public int Port { get; set; }
        public string StatusText { get; set; }
        public int ClientCount { get; set; }
        public string StreamUrl { get; set; }
    }
}