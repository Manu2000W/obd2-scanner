using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace OBD2Scanner
{
    /// <summary>
    /// Wifi-adapter (ELM327 via TCP). De adapter is zelf een wifi-hotspot (bv. "WiFi_OBDII", "V-LINK");
    /// verbind de laptop eerst met dat netwerk. Standaardadres meestal 192.168.0.10, poort 35000.
    /// </summary>
    public sealed class WifiLink : IObdLink
    {
        public const string DefaultAddress = "192.168.0.10:35000";

        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly string address;

        private WifiLink(TcpClient client, string address)
        {
            this.client = client;
            this.address = address;
            stream = client.GetStream();
        }

        public string Description => $"Wifi {address}";
        public bool IsOpen => client.Connected;

        /// <summary>Splitst "host:poort" (poort optioneel, standaard 35000).</summary>
        public static (string Host, int Port) Parse(string address)
        {
            address = (address ?? "").Trim();
            int i = address.LastIndexOf(':');
            if (i > 0 && int.TryParse(address.Substring(i + 1), out int p) && p > 0 && p < 65536) return (address.Substring(0, i), p);
            return (address, 35000);
        }

        /// <summary>Maakt verbinding en controleert of er een ELM327 antwoordt.</summary>
        public static WifiLink Open(string address, Action<string> status, int connectTimeoutMs = 3000)
        {
            var (host, port) = Parse(address);
            if (host.Length == 0) throw new IOException("Geen wifi-adres opgegeven.");
            status?.Invoke($"Wifi-adapter zoeken op {host}:{port}...");
            var c = new TcpClient { NoDelay = true };
            try
            {
                var ar = c.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(connectTimeoutMs) || !c.Connected)
                {
                    try { c.Close(); } catch { }
                    throw new IOException($"Geen wifi-adapter bereikbaar op {host}:{port}.\n\n" +
                        "Is de laptop verbonden met het wifi-netwerk van de adapter (bv. 'WiFi_OBDII' of 'V-LINK')? " +
                        "Klopt het adres? (Meestal 192.168.0.10:35000.)");
                }
                c.EndConnect(ar);
            }
            catch (SocketException ex)
            {
                try { c.Close(); } catch { }
                throw new IOException($"Wifi-adapter op {host}:{port} niet bereikbaar: {ex.Message}", ex);
            }

            var link = new WifiLink(c, $"{host}:{port}");
            try
            {
                link.Prime();
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string r;
                    try { r = link.Exchange("ATI", 2000).ToUpperInvariant(); } catch (TimeoutException) { continue; }
                    if (r.Contains("ELM") || r.Contains("STN") || r.Contains("OBD") || r.Contains("VLINK"))
                        return link;
                }
            }
            catch { link.Dispose(); throw; }
            link.Dispose();
            throw new IOException($"Op {host}:{port} antwoordt geen ELM327-adapter.");
        }

        private void Prime()
        {
            Write("\r");
            Thread.Sleep(300);
            Drain();
        }

        private void Write(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            stream.Write(b, 0, b.Length);
        }

        private void Drain()
        {
            var buf = new byte[512];
            while (client.Available > 0) stream.Read(buf, 0, Math.Min(buf.Length, client.Available));
        }

        public string Exchange(string command, int timeoutMs)
        {
            if (!client.Connected) throw new IOException("De wifi-verbinding met de adapter is verbroken.");
            Drain();
            Write(command + "\r");

            var sb = new StringBuilder();
            var sw = Stopwatch.StartNew();
            var buf = new byte[512];
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                int available = client.Available;
                if (available == 0)
                {
                    // Verbinding weg? (Poll + geen data = gesloten door de adapter)
                    if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0)
                        throw new IOException("De wifi-verbinding met de adapter is verbroken.");
                    Thread.Sleep(2);
                    continue;
                }
                int n = stream.Read(buf, 0, Math.Min(buf.Length, available));
                for (int i = 0; i < n; i++)
                {
                    char c = (char)buf[i];
                    if (c == '\0') continue;
                    if (c == '>') return sb.ToString();
                    sb.Append(c);
                }
            }
            Resync();   // zie SerialLink: lopend commando afbreken, anders loopt alles daarna uit de pas
            throw new TimeoutException("Geen antwoord van de adapter binnen " + timeoutMs + " ms. Ontvangen: " + sb);
        }

        private void Resync()
        {
            try
            {
                Write("\r");
                var sw = Stopwatch.StartNew();
                var buf = new byte[512];
                while (sw.ElapsedMilliseconds < 1500)
                {
                    int n = client.Available;
                    if (n == 0) { Thread.Sleep(5); continue; }
                    n = stream.Read(buf, 0, Math.Min(buf.Length, n));
                    if (Array.IndexOf(buf, (byte)'>', 0, n) >= 0) break;
                }
                Thread.Sleep(50);
                Drain();
            }
            catch (IOException) { }
            catch (SocketException) { }
        }

        public string Monitor(string command, int ms)
        {
            if (!client.Connected) throw new IOException("De wifi-verbinding met de adapter is verbroken.");
            Drain();
            Write(command + "\r");
            var sb = new StringBuilder();
            var buf = new byte[1024];
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                int n = client.Available;
                if (n == 0) { Thread.Sleep(5); continue; }
                n = stream.Read(buf, 0, Math.Min(buf.Length, n));
                for (int i = 0; i < n; i++) if (buf[i] != 0 && buf[i] != '>') sb.Append((char)buf[i]);
            }
            Write("\r");   // stopt het meeluisteren
            sw.Restart();
            while (sw.ElapsedMilliseconds < 1500)
            {
                int n = client.Available;
                if (n == 0) { Thread.Sleep(5); continue; }
                n = stream.Read(buf, 0, Math.Min(buf.Length, n));
                bool prompt = false;
                for (int i = 0; i < n; i++) { if (buf[i] == '>') prompt = true; else if (buf[i] != 0) sb.Append((char)buf[i]); }
                if (prompt) break;
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            try { stream.Dispose(); } catch { }
            try { client.Close(); } catch { }
        }
    }
}
