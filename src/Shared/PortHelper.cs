using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CapsWriterTW.Shared
{
    public static class PortHelper
    {
        private static readonly int[] PreferredPorts = { 16156, 16158, 16159, 26016, 28016, 36016 };

        public static bool IsLoopbackPortAvailable(int port)
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (listener != null)
                {
                    try { listener.Stop(); } catch { }
                }
            }
        }

        public static int FindAvailablePort(int preferredFirst = 0)
        {
            var candidates = new List<int>();
            if (preferredFirst > 1024 && preferredFirst < 65535)
                candidates.Add(preferredFirst);
            candidates.AddRange(PreferredPorts);

            foreach (int p in candidates)
            {
                if (IsLoopbackPortAvailable(p))
                    return p;
            }

            for (int p = 18000; p < 18200; p++)
            {
                if (IsLoopbackPortAvailable(p))
                    return p;
            }

            return 16156;
        }

        public static bool IsPortListening(string host, int port, int timeoutMs = 300)
        {
            try
            {
                var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                foreach (var ep in listeners)
                {
                    if (ep.Port == port && (ep.Address.Equals(IPAddress.Loopback) || ep.Address.Equals(IPAddress.Any)))
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static bool HasEstablishedLoopbackConnection(int port)
        {
            try
            {
                var connections = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections();
                foreach (var conn in connections)
                {
                    if (conn.State != TcpState.Established) continue;
                    if (!conn.LocalEndPoint.Address.Equals(IPAddress.Loopback) || !conn.RemoteEndPoint.Address.Equals(IPAddress.Loopback))
                        continue;
                    if (conn.LocalEndPoint.Port == port || conn.RemoteEndPoint.Port == port)
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
    }
}
