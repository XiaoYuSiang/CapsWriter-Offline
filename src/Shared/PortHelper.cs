using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace CapsWriterTW.Shared
{
    public static class PortHelper
    {
        private static readonly int[] PreferredPorts = { 16016, 16017, 26016, 28016, 36016, 6016 };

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

            return 16016;
        }

        public static bool IsPortListening(string host, int port, int timeoutMs = 300)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var result = client.BeginConnect(host, port, null, null);
                    bool success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(timeoutMs));
                    if (!success) return false;
                    client.EndConnect(result);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
