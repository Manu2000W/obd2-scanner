using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;

namespace OBD2Scanner
{
    /// <summary>Fysieke verbinding met een ELM327-compatibele adapter.</summary>
    public interface IObdLink : IDisposable
    {
        string Description { get; }
        bool IsOpen { get; }
        /// <summary>Stuurt een commando en geeft de ruwe tekst terug tot aan de '&gt;' prompt.</summary>
        string Exchange(string command, int timeoutMs);
        /// <summary>
        /// Start een doorlopend commando (bv. ATMA, alles meeluisteren), verzamelt de uitvoer gedurende
        /// <paramref name="ms"/> ms, stopt het met een los teken en geeft de verzamelde tekst terug.
        /// </summary>
        string Monitor(string command, int ms);
    }

    /// <summary>
    /// Seriële verbinding. Werkt voor USB-adapters (virtuele COM-poort) én voor
    /// Bluetooth-adapters (klassiek Bluetooth/SPP: na koppelen in Windows verschijnt een COM-poort).
    /// </summary>
    public sealed class SerialLink : IObdLink
    {
        private readonly SerialPort port;

        private SerialLink(string portName, int baud)
        {
            port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                ReadTimeout = 100,
                WriteTimeout = 3000,
                Encoding = Encoding.ASCII,
                NewLine = "\r",
                DtrEnable = true,
                RtsEnable = true
            };
        }

        public string Description => $"{port.PortName} @ {port.BaudRate} baud";
        public bool IsOpen => port.IsOpen;

        public static readonly int[] AutoBaudRates = { 38400, 9600, 115200, 57600, 230400, 500000 };

        /// <summary>Opent de poort en zoekt (indien baud = 0) automatisch de juiste baudrate.</summary>
        public static SerialLink OpenAuto(string portName, int baud, Action<string> status)
        {
            int[] rates = baud > 0 ? new[] { baud } : AutoBaudRates;
            foreach (int rate in rates)
            {
                status?.Invoke($"Adapter zoeken op {portName} @ {rate} baud...");
                var link = new SerialLink(portName, rate);
                try
                {
                    link.port.Open();
                }
                catch (Exception ex)
                {
                    link.Dispose();
                    throw new IOException($"Kan {portName} niet openen: {ex.Message}\n\n" +
                        "Controleer of de adapter is aangesloten/gekoppeld en of geen ander programma de poort gebruikt.", ex);
                }

                try
                {
                    link.Prime();
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        string r = link.SafeExchange("ATI", 1500).ToUpperInvariant();
                        if (r.Contains("ELM") || r.Contains("STN") || r.Contains("OBD") || r.Contains("VLINK"))
                            return link;
                    }
                }
                catch { /* volgende baudrate proberen */ }
                link.Dispose();
            }
            throw new IOException($"Geen ELM327-adapter gevonden op {portName}.\n\n" +
                "Tips:\n• Kies de juiste COM-poort (bij Bluetooth zijn er vaak twee: probeer beide).\n" +
                "• Laat de baudrate op 'Automatisch' staan.\n• Controleer of het lampje van de adapter brandt (contact aan of motor draait).");
        }

        private void Prime()
        {
            // Eventuele halve invoer in de adapter afbreken.
            port.DiscardInBuffer();
            port.Write("\r");
            Thread.Sleep(300);
            port.DiscardInBuffer();
        }

        private string SafeExchange(string cmd, int timeout)
        {
            try { return Exchange(cmd, timeout); } catch (TimeoutException) { return ""; }
        }

        public string Exchange(string command, int timeoutMs)
        {
            if (!port.IsOpen) throw new IOException("De seriële poort is gesloten.");
            if (port.BytesToRead > 0) port.DiscardInBuffer();

            port.Write(command + "\r");

            var sb = new StringBuilder();
            var sw = Stopwatch.StartNew();
            var buf = new byte[512];
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                int available = port.BytesToRead;
                if (available == 0) { Thread.Sleep(2); continue; }
                int n = port.Read(buf, 0, Math.Min(buf.Length, available));
                for (int i = 0; i < n; i++)
                {
                    char c = (char)buf[i];
                    if (c == '\0') continue;
                    if (c == '>') return sb.ToString();
                    sb.Append(c);
                }
            }

            // Time-out: de adapter is mogelijk nog bezig (bijv. blijft hij CAN-berichten ontvangen). Dan zou het
            // eerste teken van het volgende commando hem onderbreken ("STOPPED") en dat commando zelf verloren gaan,
            // waarna alles uit de pas loopt. Daarom hier zelf onderbreken en wachten tot de prompt er weer is.
            Resync();
            throw new TimeoutException("Geen antwoord van de adapter binnen " + timeoutMs + " ms. Ontvangen: " + sb);
        }

        /// <summary>Lopend commando afbreken met een losse Enter en wachten op de prompt (max. 1,5 s).</summary>
        private void Resync()
        {
            try
            {
                port.Write("\r");
                var sw = Stopwatch.StartNew();
                var buf = new byte[512];
                while (sw.ElapsedMilliseconds < 1500)
                {
                    int n = port.BytesToRead;
                    if (n == 0) { Thread.Sleep(5); continue; }
                    n = port.Read(buf, 0, Math.Min(buf.Length, n));
                    if (Array.IndexOf(buf, (byte)'>', 0, n) >= 0) break;
                }
                Thread.Sleep(50);
                port.DiscardInBuffer();
            }
            catch (TimeoutException) { }
        }

        public string Monitor(string command, int ms)
        {
            if (!port.IsOpen) throw new IOException("De seriële poort is gesloten.");
            if (port.BytesToRead > 0) port.DiscardInBuffer();
            port.Write(command + "\r");
            var sb = new StringBuilder();
            var buf = new byte[1024];
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                int n = port.BytesToRead;
                if (n == 0) { Thread.Sleep(5); continue; }
                n = port.Read(buf, 0, Math.Min(buf.Length, n));
                for (int i = 0; i < n; i++) if (buf[i] != 0 && buf[i] != '>') sb.Append((char)buf[i]);
            }
            port.Write("\r");   // elk teken stopt het meeluisteren; daarna volgt "STOPPED" en de prompt
            sw.Restart();
            while (sw.ElapsedMilliseconds < 1500)
            {
                int n = port.BytesToRead;
                if (n == 0) { Thread.Sleep(5); continue; }
                n = port.Read(buf, 0, Math.Min(buf.Length, n));
                bool prompt = false;
                for (int i = 0; i < n; i++) { if (buf[i] == '>') prompt = true; else if (buf[i] != 0) sb.Append((char)buf[i]); }
                if (prompt) break;
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            try { if (port.IsOpen) port.Close(); } catch { }
            port.Dispose();
        }
    }

    /// <summary>
    /// Gesimuleerde auto + adapter. Hiermee kun je de app uitproberen zonder auto.
    /// </summary>
    public sealed class SimulatorLink : IObdLink
    {
        private bool open = true, echo = true, headers = false, spaces = true;
        /// <summary>Alleen voor tests: na zoveel OBD-vragen 'CAN ERROR' tot ATZ (zoals sommige ELM327-klonen). 0 = uit.</summary>
        public int StuckAfterRequests { get; set; }
        private int obdRequests;
        private bool stuck;
        private readonly List<string> stored = new List<string> { "P0133", "P0420" };
        private readonly List<string> pending = new List<string> { "P0171" };
        private readonly List<string> permanent = new List<string> { "P0420" };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Random rnd = new Random();
        private const string Vin = "WVWZZZ1KZ6W123456";

        private static readonly HashSet<int> Supported = new HashSet<int>
        {
            0x01, 0x03, 0x04, 0x05, 0x06, 0x07, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x13, 0x14, 0x15,
            0x1C, 0x1F, 0x20, 0x21, 0x2F, 0x30, 0x31, 0x33, 0x34, 0x40, 0x42, 0x44, 0x46, 0x49, 0x4A, 0x5C
        };

        public string Description => "Demo-modus (gesimuleerde auto)";
        public bool IsOpen => open;
        public void Dispose() => open = false;

        /// <summary>Alleen voor tests: frames die de simulator bij ATMA 'op de bus ziet' (regels als "7A5 02 01 02").</summary>
        public string MonitorTraffic { get; set; } = "";

        public string Monitor(string command, int ms)
        {
            if (!open) throw new IOException("Simulator gesloten.");
            Thread.Sleep(Math.Min(ms, 200));
            return MonitorTraffic + "\rSTOPPED\r\r";
        }

        public string Exchange(string command, int timeoutMs)
        {
            if (!open) throw new IOException("Simulator gesloten.");
            Thread.Sleep(20 + rnd.Next(25));
            string c = command.Replace(" ", "").ToUpperInvariant();
            string resp;
            if (c.StartsWith("AT") || c.StartsWith("ST")) resp = HandleAt(c);
            else if (!caf) resp = HandleTp20(c);
            else
            {
                // Testhulp: nabootsen van een adapter die na een aantal vragen vastloopt (bus-off) tot ATZ.
                if (StuckAfterRequests > 0 && ++obdRequests >= StuckAfterRequests) stuck = true;
                resp = stuck ? "CAN ERROR" : HandleObd(c);
            }
            return (echo ? command + "\r" : "") + resp + "\r\r";
        }

        // ---- Extra regelmodules (bereikbaar met ATSH <adres>) ----
        private int header = 0x7DF;
        private int respId = 0x7E8;
        private readonly List<string> absCodes = new List<string> { "C1241" };                 // Toyota-stijl: mode 03 fysiek
        private readonly List<(string Code, byte Ftb, byte Status)> srsCodes =
            new List<(string, byte, byte)> { ("B0001", 0x1A, 0x09), ("B1650", 0x00, 0x08) };    // UDS 19 02
        private readonly List<string> meterCodes = new List<string> { "U0100" };               // KWP 18

        // ---- VW TP 2.0 (ruwe CAN-frames, ATCAF0) ----
        private bool caf = true;
        private int tpDest = -1, tpTxSeq;
        private readonly Queue<List<string>> tpPending = new Queue<List<string>>();
        private readonly Dictionary<int, List<(byte Hi, byte Lo, byte St)>> vagCodes = new Dictionary<int, List<(byte, byte, byte)>>
        {
            [0x01] = new List<(byte, byte, byte)>(),
            [0x09] = new List<(byte, byte, byte)> { (0x05, 0xEE, 0x24), (0x05, 0xE0, 0x24), (0x05, 0x13, 0x24) },
            [0x1F] = new List<(byte, byte, byte)> { (0x05, 0x13, 0x24) },
        };
        private static readonly Dictionary<int, string> VagNames = new Dictionary<int, string>
        {
            [0x01] = "03G906021AB R4 2,0L EDC G000SG 5512", [0x09] = "1K0937049N BCM PQ35 H32 0101", [0x1F] = "1K0907530AA J533 Gateway H07 0110",
        };

        private string HandleTp20(string c)
        {
            byte[] b;
            try { b = Enumerable.Range(0, c.Length / 2).Select(i => Convert.ToByte(c.Substring(i * 2, 2), 16)).ToArray(); } catch { return "?"; }
            if (b.Length == 0) return "?";
            if (header == 0x200)
            {
                int dest = b[0];
                if (b.Length == 7 && b[1] == 0xC0 && vagCodes.ContainsKey(dest)) { tpDest = dest; tpTxSeq = 0; tpPending.Clear(); return $"{0x200 + dest:X3} 00 D0 00 03 40 07 01"; }
                return "NO DATA";
            }
            if (header != 0x740 || tpDest < 0) return "NO DATA";
            if (b[0] == 0xA0 || b[0] == 0xA3) return "300 A1 0F 8A FF 4A FF";
            if (b[0] == 0xA8) { tpDest = -1; return "300 A8"; }
            int op = b[0] >> 4;
            if (op == 0xB || op == 0x9) return tpPending.Count > 0 ? string.Join("\r", tpPending.Dequeue()) : "NO DATA";
            if (op != 1 || b.Length < 3) return "NO DATA";
            int len = (b[1] << 8) | b[2];
            var resp = Tp20Kwp(b.Skip(3).Take(len).ToArray());
            // Antwoord in blokken van 2 frames, zodat de bevestigingen (ACK) echt nodig zijn.
            var data = new List<byte> { (byte)(resp.Length >> 8), (byte)resp.Length }; data.AddRange(resp);
            var chunks = new List<byte[]>();
            for (int i = 0; i < data.Count; i += 7) chunks.Add(data.Skip(i).Take(7).ToArray());
            var blocks = new List<List<string>>(); var cur = new List<string>();
            for (int i = 0; i < chunks.Count; i++)
            {
                bool last = i == chunks.Count - 1, endOfBlock = cur.Count == 1;
                int fop = last ? 1 : endOfBlock ? 0 : 2;
                cur.Add("300 " + string.Join(" ", new[] { (byte)((fop << 4) | tpTxSeq) }.Concat(chunks[i]).Select(x => x.ToString("X2"))));
                tpTxSeq = (tpTxSeq + 1) & 0x0F;
                if (last || endOfBlock) { blocks.Add(cur); cur = new List<string>(); }
            }
            var first = new List<string> { $"300 B{((b[0] & 0x0F) + 1) & 0x0F:X1}" };
            first.AddRange(blocks[0]);
            foreach (var blk in blocks.Skip(1)) tpPending.Enqueue(blk);
            return string.Join("\r", first);
        }

        private byte[] Tp20Kwp(byte[] k)
        {
            if (k.Length >= 2 && k[0] == 0x10) return new byte[] { 0x50, k[1] };
            if (k.Length >= 1 && k[0] == 0x18)
            {
                var m = new List<byte> { 0x58, (byte)vagCodes[tpDest].Count };
                foreach (var d in vagCodes[tpDest]) m.AddRange(new[] { d.Hi, d.Lo, d.St });
                return m.ToArray();
            }
            if (k.Length >= 1 && k[0] == 0x14) { vagCodes[tpDest].Clear(); return new byte[] { 0x54, 0xFF, 0x00 }; }
            if (k.Length >= 2 && k[0] == 0x1A && k[1] == 0x9B)
            {
                var m = new List<byte> { 0x5A, 0x9B }; m.AddRange(Encoding.ASCII.GetBytes(VagNames[tpDest])); return m.ToArray();
            }
            return new byte[] { 0x7F, k.Length > 0 ? k[0] : (byte)0, 0x11 };
        }

        // ---- BMW/Mini via gateway 6F1 + extended addressing ----
        private int? cea;
        private bool bmwFrame;
        private readonly List<(byte A, byte B, byte C, byte St)> dmeCodes = new List<(byte, byte, byte, byte)> { (0x48, 0x0A, 0x14, 0x08) };
        private readonly List<(byte A, byte B, byte St)> dscCodes = new List<(byte, byte, byte)> { (0x5E, 0x20, 0x24), (0x5E, 0x34, 0x60) };

        private string HandleBmw(string c)
        {
            int a = cea ?? -1;
            if (a != 0x12 && a != 0x29 && a != 0x01) return "NO DATA";
            respId = 0x600 + a;
            bmwFrame = true;
            try
            {
                if (c == "3E00") return Frame(new byte[] { 0x7E, 0x00 });
                bool uds = a != 0x29;
                if (uds && c.StartsWith("1902"))
                {
                    var msg = new List<byte> { 0x59, 0x02, 0xFF };
                    if (a == 0x12) foreach (var d in dmeCodes) msg.AddRange(new[] { d.A, d.B, d.C, d.St });
                    return Frame(msg.ToArray());
                }
                if (uds && c == "14FFFFFF") { if (a == 0x12) dmeCodes.Clear(); return Frame(new byte[] { 0x54 }); }
                if (uds && c == "22F190") { var m = new List<byte> { 0x62, 0xF1, 0x90 }; m.AddRange(Encoding.ASCII.GetBytes("WMWZG32040TZ12345")); return Frame(m.ToArray()); }
                if (uds && c == "22F197") { var m = new List<byte> { 0x62, 0xF1, 0x97 }; m.AddRange(Encoding.ASCII.GetBytes(a == 0x12 ? "MEVD17.2" : "ACSM")); return Frame(m.ToArray()); }
                if (!uds && c == "1802FFFF")
                {
                    var msg = new List<byte> { 0x58, (byte)dscCodes.Count };
                    foreach (var d in dscCodes) msg.AddRange(new[] { d.A, d.B, d.St });
                    return Frame(msg.ToArray());
                }
                if (!uds && c == "14FFFF") { dscCodes.Clear(); return Frame(new byte[] { 0x54, 0xFF, 0xFF }); }
                if (!uds && c == "1A80") { var m = new List<byte> { 0x5A, 0x80 }; m.AddRange(Encoding.ASCII.GetBytes("6776543DSC MK60")); return Frame(m.ToArray()); }
                return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
            }
            finally { bmwFrame = false; }
        }

        // ---- Ford MS-CAN (alleen als de simulator zich als STN-adapter voordoet) ----
        /// <summary>Alleen voor tests: gedraag je als OBDLink EX (STN2232) met MS-CAN (STP53).</summary>
        public bool Stn { get; set; }
        private bool msBus;
        private readonly List<(string Code, byte Ftb, byte Status)> gemCodes = new List<(string, byte, byte)> { ("B1342", 0x00, 0x08) };

        // ---- 29-bit CAN (18 DA xx F1), bijv. Fiat ----
        private bool can29;
        private int resp29 = -1;
        private readonly List<(string Code, byte Ftb, byte Status)> bsiCodes = new List<(string, byte, byte)> { ("B1A00", 0x00, 0x09) };

        private string Handle29(string c)
        {
            int t = (header >> 8) & 0xFF;
            if (t != 0x10 && t != 0x40) return "NO DATA";
            resp29 = t;
            try
            {
                if (c == "3E00") return Frame(new byte[] { 0x7E, 0x00 });
                if (c.StartsWith("1902"))
                {
                    var msg = new List<byte> { 0x59, 0x02, 0xFF };
                    if (t == 0x40) foreach (var d in bsiCodes) { msg.AddRange(DtcBytes(d.Code)); msg.Add(d.Ftb); msg.Add(d.Status); }
                    return Frame(msg.ToArray());
                }
                if (c == "14FFFFFF") { if (t == 0x40) bsiCodes.Clear(); return Frame(new byte[] { 0x54 }); }
                if (c == "22F197") { var m = new List<byte> { 0x62, 0xF1, 0x97 }; m.AddRange(Encoding.ASCII.GetBytes(t == 0x40 ? "BSI" : "ECM")); return Frame(m.ToArray()); }
                return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
            }
            finally { resp29 = -1; }
        }

        private string HandleMsModule(string c)
        {
            respId = header + 8;
            if (header != 0x726 && header != 0x733) return "NO DATA";
            if (c == "3E00") return Frame(new byte[] { 0x7E, 0x00 });
            if (c.StartsWith("1902"))
            {
                var msg = new List<byte> { 0x59, 0x02, 0xFF };
                if (header == 0x726) foreach (var d in gemCodes) { msg.AddRange(DtcBytes(d.Code)); msg.Add(d.Ftb); msg.Add(d.Status); }
                return Frame(msg.ToArray());
            }
            if (c == "14FFFFFF") { if (header == 0x726) gemCodes.Clear(); return Frame(new byte[] { 0x54 }); }
            if (c == "22F197") { var m = new List<byte> { 0x62, 0xF1, 0x97 }; m.AddRange(Encoding.ASCII.GetBytes(header == 0x726 ? "BCM GEM" : "HVAC")); return Frame(m.ToArray()); }
            return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
        }

        private string HandleModule(string c)
        {
            respId = header + 8;
            if (header != 0x7E0 && header != 0x7B0 && header != 0x780 && header != 0x7C0) return "NO DATA";
            if (c == "3E00") return Frame(new byte[] { 0x7E, 0x00 });
            switch (header)
            {
                case 0x7E0:
                    if (c.StartsWith("19") || c.StartsWith("18")) return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
                    return null; // normale OBD-afhandeling
                case 0x7B0:
                    if (c == "03") return DtcResponse(0x43, absCodes);
                    if (c == "07") return DtcResponse(0x47, new List<string>());
                    if (c == "04") { absCodes.Clear(); return Frame(new byte[] { 0x44 }); }
                    return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
                case 0x780:
                    if (c.StartsWith("1902"))
                    {
                        var msg = new List<byte> { 0x59, 0x02, 0xFF };
                        foreach (var d in srsCodes) { msg.AddRange(DtcBytes(d.Code)); msg.Add(d.Ftb); msg.Add(d.Status); }
                        msg.AddRange(DtcBytes("B1000")); msg.Add(0x00); msg.Add(0x50);   // alleen 'niet getest' → moet weggefilterd worden
                        return Frame(msg.ToArray());
                    }
                    if (c == "14FFFFFF") { srsCodes.Clear(); return Frame(new byte[] { 0x54 }); }
                    return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
                case 0x7C0:
                    if (c == "1802FF00")
                    {
                        var msg = new List<byte> { 0x58, (byte)meterCodes.Count };
                        foreach (var d in meterCodes) { msg.AddRange(DtcBytes(d)); msg.Add(0xE0); }
                        return Frame(msg.ToArray());
                    }
                    if (c == "14FF00") { meterCodes.Clear(); return Frame(new byte[] { 0x54, 0xFF, 0x00 }); }
                    return Frame(new byte[] { 0x7F, Convert.ToByte(c.Substring(0, 2), 16), 0x11 });
                default:
                    return "NO DATA";
            }
        }

        private string HandleAt(string c)
        {
            if (c == "STI") return Stn ? "STN2232 v5.12.4" : "?";
            if (c == "STDI") return Stn ? "OBDLink EX r2.7.1 (demo)" : "?";
            if (c == "STP53") { if (!Stn) return "?"; msBus = true; return "OK"; }
            if (c == "STP33") { if (!Stn) return "?"; msBus = false; return "OK"; }
            if (c.StartsWith("ATTP") || c.StartsWith("ATSP") || c == "ATZ")
            {
                msBus = false;
                can29 = c == "ATSP7" || c == "ATSP9" || c == "ATTP7" || c == "ATTP9";
            }
            if (c.StartsWith("ATSH")) { try { header = Convert.ToInt32(c.Substring(4), 16); } catch { return "?"; } return "OK"; }
            if (c.StartsWith("ATCEA")) { cea = c.Length > 5 ? Convert.ToInt32(c.Substring(5), 16) : (int?)null; return "OK"; }
            switch (c)
            {
                case "ATD": echo = true; headers = false; header = 0x7DF; cea = null; caf = true; return "OK";
                case "ATZ": echo = true; headers = false; spaces = true; header = 0x7DF; cea = null; caf = true; stuck = false; obdRequests = 0; return "\rELM327 v1.5 (demo)";
                case "ATCAF0": caf = false; return "OK";
                case "ATCAF1": caf = true; return "OK";
                case "ATI": return "ELM327 v1.5 (demo)";
                case "AT@1": return "OBDII to RS232 Interpreter (demo)";
                case "ATE0": echo = false; return "OK";
                case "ATE1": echo = true; return "OK";
                case "ATH0": headers = false; return "OK";
                case "ATH1": headers = true; return "OK";
                case "ATS0": spaces = false; return "OK";
                case "ATS1": spaces = true; return "OK";
                case "ATRV": return (12.4 + rnd.NextDouble() * 0.3).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "V";
                case "ATDPN": return "A6";
                case "ATDP": return "AUTO, ISO 15765-4 (CAN 11/500)";
                default: return "OK";
            }
        }

        private double T => clock.Elapsed.TotalSeconds;

        private string HandleObd(string c)
        {
            if (c.Length < 2 || c.Length % 2 != 0) return "?";
            byte mode;
            try { mode = Convert.ToByte(c.Substring(0, 2), 16); } catch { return "?"; }
            respId = 0x7E8;
            if (can29) return Handle29(c);
            if (msBus) return HandleMsModule(c);
            if (header == 0x6F1 && cea.HasValue) return HandleBmw(c);
            if (header != 0x7DF)
            {
                string m = HandleModule(c);
                if (m != null) return m;
            }
            else if (c == "3E00") return Frame(new byte[] { 0x7E, 0x00 });

            switch (mode)
            {
                case 0x01:
                {
                    if (c.Length < 4) return "NO DATA";
                    int pid = Convert.ToInt32(c.Substring(2, 2), 16);
                    var data = PidData(pid);
                    if (data == null) return "NO DATA";
                    var msg = new List<byte> { 0x41, (byte)pid }; msg.AddRange(data);
                    var text = Frame(msg.ToArray());
                    if (headers && pid == 0x00) text += "\r" + "7E9 06 41 00 98 18 80 01";
                    return text;
                }
                case 0x02:
                {
                    if (c.Length < 4) return "NO DATA";
                    int pid = Convert.ToInt32(c.Substring(2, 2), 16);
                    if (stored.Count == 0) return "NO DATA";
                    byte[] data = pid == 0x02 ? DtcBytes(stored[0]) : PidData(pid);
                    if (data == null) return "NO DATA";
                    var msg = new List<byte> { 0x42, (byte)pid, 0x00 }; msg.AddRange(data);
                    return Frame(msg.ToArray());
                }
                case 0x03: return DtcResponse(0x43, stored);
                case 0x07: return DtcResponse(0x47, pending);
                case 0x0A: return DtcResponse(0x4A, permanent);
                case 0x04: stored.Clear(); pending.Clear(); return Frame(new byte[] { 0x44 });
                case 0x06:
                {
                    // Testresultaten (CAN-formaat): records MID TID UAS waarde min max.
                    byte[] R(int mid, int tid, int uas, int v, int min, int max) =>
                        new[] { (byte)mid, (byte)tid, (byte)uas, (byte)(v >> 8), (byte)v, (byte)(min >> 8), (byte)min, (byte)(max >> 8), (byte)max };
                    var msg = new List<byte> { 0x46 };
                    switch (c)
                    {
                        case "0600": msg.AddRange(new byte[] { 0x00, 0xC0, 0x00, 0x00, 0x01 }); break;   // MID 01, 02 (+ 20 volgt)
                        case "0620": msg.AddRange(new byte[] { 0x20, 0x80, 0x00, 0x00, 0x00 }); break;   // MID 21
                        case "0601": msg.AddRange(R(0x01, 0x05, 0x10, 72, 0, 400)); msg.AddRange(R(0x01, 0x06, 0x10, 85, 0, 400)); break;
                        case "0602": msg.AddRange(R(0x02, 0x07, 0x0A, 410, 0, 3279)); break;
                        case "0621": msg.AddRange(R(0x21, 0x80, 0x24, 220, 0, 180)); break;
                        default: return "NO DATA";
                    }
                    return Frame(msg.ToArray());
                }
                case 0x09:
                {
                    int pid = c.Length >= 4 ? Convert.ToInt32(c.Substring(2, 2), 16) : 0;
                    string s = pid == 0x02 ? Vin : pid == 0x0A ? "ECM\0-EngineControl" : pid == 0x04 ? "DEMO-CAL-0815" : null;
                    if (pid == 0x00) return Frame(new byte[] { 0x49, 0x00, 0x55, 0x40, 0x00, 0x00 });
                    if (s == null) return "NO DATA";
                    var msg = new List<byte> { 0x49, (byte)pid, 0x01 }; msg.AddRange(Encoding.ASCII.GetBytes(s));
                    return Frame(msg.ToArray());
                }
                case 0x22:
                {
                    if (c == "22F190")
                    {
                        var msg = new List<byte> { 0x62, 0xF1, 0x90 }; msg.AddRange(Encoding.ASCII.GetBytes(Vin));
                        return Frame(msg.ToArray());
                    }
                    return Frame(new byte[] { 0x7F, 0x22, 0x31 });
                }
                default:
                    return "NO DATA";
            }
        }

        private string DtcResponse(byte head, List<string> codes)
        {
            var msg = new List<byte> { head, (byte)codes.Count };
            foreach (var code in codes) msg.AddRange(DtcBytes(code));
            return Frame(msg.ToArray());
        }

        private static byte[] DtcBytes(string code)
        {
            int sys = "PCBU".IndexOf(code[0]);
            int v = Convert.ToInt32(code.Substring(1), 16); // 4 hex digits, first is 0-3
            int a = (sys << 6) | (v >> 8);
            return new[] { (byte)a, (byte)(v & 0xFF) };
        }

        private string Hex(IEnumerable<byte> bytes) => string.Join(spaces ? " " : "", bytes.Select(b => b.ToString("X2")));

        /// <summary>Formatteert een antwoord zoals een ELM327 op CAN doet (incl. multi-frame).</summary>
        private string Frame(byte[] payload)
        {
            if (bmwFrame)
            {
                // Simuleer een adapter die het extended adres (F1) van het antwoord níet weghaalt.
                if (headers && payload.Length <= 6)
                    return respId.ToString("X3") + " F1 " + payload.Length.ToString("X2") + " " + Hex(payload);
                var withAddr = new List<byte> { 0xF1 }; withAddr.AddRange(payload);
                bmwFrame = false;
                try { return Frame(withAddr.ToArray()); } finally { bmwFrame = true; }
            }
            if (resp29 >= 0 && headers && payload.Length <= 7)
                return $"18 DA F1 {resp29:X2} {payload.Length:X2} " + Hex(payload);
            if (payload.Length <= 7)
                return (headers ? respId.ToString("X3") + " " + payload.Length.ToString("X2") + (spaces ? " " : "") : "") + Hex(payload);

            var sb = new StringBuilder();
            sb.Append(payload.Length.ToString("X3")).Append('\r');
            sb.Append("0: ").Append(Hex(payload.Take(6))).Append('\r');
            int idx = 6, seq = 1;
            while (idx < payload.Length)
            {
                var chunk = payload.Skip(idx).Take(7).ToList();
                while (chunk.Count < 7) chunk.Add(0xAA);
                sb.Append((seq & 0xF).ToString("X")).Append(": ").Append(Hex(chunk)).Append('\r');
                idx += 7; seq++;
            }
            return sb.ToString().TrimEnd('\r');
        }

        private byte[] Mask(int baseP)
        {
            uint mask = 0;
            for (int i = 1; i <= 32; i++)
                if (Supported.Contains(baseP + i)) mask |= 1u << (32 - i);
            return new[] { (byte)(mask >> 24), (byte)(mask >> 16), (byte)(mask >> 8), (byte)mask };
        }

        private byte[] PidData(int pid)
        {
            if (pid % 0x20 == 0) return pid == 0 || Supported.Contains(pid) ? Mask(pid) : null;
            if (!Supported.Contains(pid)) return null;

            double t = T;
            double rpm = 800 + 2200 * (1 + Math.Sin(t / 6.0)) / 2 + rnd.Next(-25, 25);
            double load = 18 + 50 * (rpm - 800) / 2200;
            double speed = Math.Max(0, 55 + 55 * Math.Sin(t / 12.0));
            double coolant = Math.Min(91, 18 + t * 1.5);
            double throttle = 14 + load * 0.8;
            byte B(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
            byte[] W(double v) { int x = (int)Math.Max(0, Math.Min(65535, Math.Round(v))); return new[] { (byte)(x >> 8), (byte)x }; }

            switch (pid)
            {
                case 0x01: return new byte[] { (byte)((stored.Count > 0 ? 0x80 : 0) | stored.Count), 0x07, 0x65, 0x04 };
                case 0x03: return new byte[] { 0x02, 0x00 };
                case 0x04: return new[] { B(load * 255 / 100) };
                case 0x05: return new[] { B(coolant + 40) };
                case 0x06: return new[] { B(128 + rnd.Next(-6, 7)) };
                case 0x07: return new[] { B(134) };
                case 0x0B: return new[] { B(30 + load * 0.7) };
                case 0x0C: return W(rpm * 4);
                case 0x0D: return new[] { B(speed) };
                case 0x0E: return new[] { B((12 + rnd.NextDouble() * 4 + 64) * 2) };
                case 0x0F: return new[] { B(24 + 40) };
                case 0x10: return W((2.5 + (rpm - 800) / 90.0 * load / 25) * 100);
                case 0x11: return new[] { B(throttle * 255 / 100) };
                case 0x13: return new byte[] { 0x33 };
                case 0x14: return new[] { B((0.45 + 0.4 * Math.Sin(t * 3)) * 200), B(128) };
                case 0x15: return new[] { B(0.70 * 200), (byte)0xFF };
                case 0x1C: return new byte[] { 0x06 };
                case 0x1F: return W(t);
                case 0x21: return W(132);
                case 0x2F: return new[] { B(62 * 255 / 100.0) };
                case 0x30: return new byte[] { 3 };
                case 0x31: return W(1520);
                case 0x33: return new byte[] { 101 };
                case 0x34: { var l = W((1.0 + 0.03 * Math.Sin(t * 2)) * 32768); return new[] { l[0], l[1], (byte)0x80, (byte)0x00 }; }
                case 0x42: return W(14.1 * 1000 + rnd.Next(-50, 50));
                case 0x44: return W(32768);
                case 0x46: return new[] { B(12 + 40) };
                case 0x49: return new[] { B(throttle * 0.9 * 255 / 100) };
                case 0x4A: return new[] { B(throttle * 0.45 * 255 / 100) };
                case 0x5C: return new[] { B(coolant - 4 + 40) };
                default: return null;
            }
        }
    }
}
