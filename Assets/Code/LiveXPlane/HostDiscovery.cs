using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Discovers the X-Plane plugin host on the local network via UDP broadcast.
/// Sends "XPLANE_VR_DISCOVER" and waits for "XPLANE_VR_HERE:port" response.
/// </summary>
public static class HostDiscovery
{
    private const int DiscoveryPort = 4599;
    private const string DiscoveryMessage = "XPLANE_VR_DISCOVER";
    private const string ResponsePrefix = "XPLANE_VR_HERE:";
    private const int TimeoutMs = 3000;
    private const int MaxRetries = 5;
    private const int RetryDelayMs = 1000;

    public struct DiscoveryResult
    {
        public bool Found;
        public string HostIp;
        public int Port;
    }

    /// <summary>
    /// Attempts to discover the X-Plane host via UDP broadcast.
    /// Blocks for up to MaxRetries * TimeoutMs milliseconds.
    /// </summary>
    public static DiscoveryResult Discover()
    {
        var result = new DiscoveryResult();

        for (int attempt = 0; attempt < MaxRetries; attempt++)
        {
            try
            {
                using (var udp = new UdpClient())
                {
                    udp.EnableBroadcast = true;
                    udp.Client.ReceiveTimeout = TimeoutMs;

                    byte[] msg = Encoding.UTF8.GetBytes(DiscoveryMessage);
                    var broadcastEp = new IPEndPoint(IPAddress.Broadcast, DiscoveryPort);
                    udp.Send(msg, msg.Length, broadcastEp);

                    var remoteEp = new IPEndPoint(IPAddress.Any, 0);
                    byte[] response = udp.Receive(ref remoteEp);
                    string text = Encoding.UTF8.GetString(response);

                    if (text.StartsWith(ResponsePrefix))
                    {
                        string portStr = text.Substring(ResponsePrefix.Length).Trim();
                        if (int.TryParse(portStr, out int port) && port > 0)
                        {
                            result.Found = true;
                            result.HostIp = remoteEp.Address.ToString();
                            result.Port = port;
                            MyLogs.Log($"HostDiscovery: Found host at {result.HostIp}:{result.Port}");
                            return result;
                        }
                    }
                }
            }
            catch (SocketException)
            {
                // Timeout or no response, retry.
            }
            catch (Exception ex)
            {
                MyLogs.Log($"[WARN] HostDiscovery: {ex.Message}");
            }

            if (attempt < MaxRetries - 1)
            {
                Thread.Sleep(RetryDelayMs);
            }
        }

        MyLogs.Log("HostDiscovery: No host found after retries.");
        return result;
    }
}
