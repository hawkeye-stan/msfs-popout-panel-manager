using MSFSPopoutPanelManager.Shared;
using System.Net.NetworkInformation;

namespace MSFSPopoutPanelManager.DomainModel.Setting
{
    public class RTSPSetting : ObservableObject
    {
        public RTSPSetting()
        {
            GlobalPort = GetAvailablePort(8554);
        }

        public int GlobalPort { get; set; } = 8554;

        private static int GetAvailablePort(int startPort)
        {
            for (int port = startPort; port < startPort + 100; port++)
            {
                if (IsPortAvailable(port))
                    return port;
            }
            return startPort; // Fallback to original port
        }

        private static bool IsPortAvailable(int port)
        {
            try
            {
                var ipGlobalProperties = IPGlobalProperties.GetIPGlobalProperties();
                var tcpConnInfoArray = ipGlobalProperties.GetActiveTcpListeners();

                foreach (var endpoint in tcpConnInfoArray)
                {
                    if (endpoint.Port == port)
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
