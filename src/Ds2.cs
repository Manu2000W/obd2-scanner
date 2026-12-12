using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    /// <summary>
    /// BMW DS2-diagnose over de K-line (BMW's met ronde 20-polige stekker, ±1987–2006), via een
    /// K+DCAN- of KKL-kabel (USB-serieel met FTDI-chip; bij K+DCAN de schakelaar op K-line).
    /// Telegram: [adres][lengte][data…][xor van alle voorgaande bytes]; lengte = totaal aantal bytes.
    /// 9600 baud, 8 databits, even pariteit, 1 stopbit. De K-line is één draad: wat je verstuurt komt als echo terug.
    /// </summary>
    public interface IDs2Port : IDisposable
    {
        string Description { get; }
        /// <summary>Verstuurt een telegram en geeft het antwoordtelegram terug (zonder echo), of null bij geen antwoord.</summary>
        byte[] Exchange(byte[] telegram, int timeoutMs);
    }

    public sealed class Ds2Response
    {
        public byte Address { get; set; }
        public byte Status { get; set; }
        public byte[] Payload { get; set; } = new byte[0];
        public byte[] Raw { get; set; }
        public string Error { get; set; }
        public bool Ok => Error == null && Status == 0xA0;
        public string StatusText => Ds2.StatusText(Status);
    }

    public sealed class Ds2Module
    {
        public byte Address { get; set; }
        public string Name => Ds2.ModuleName(Address);
        public string Ident { get; set; } = "";
        /// <summary>BMW-onderdeelnummer uit de identificatie, of null.</summary>
        public string Part { get; set; }
        /// <summary>Productieweek en -jaar van de module uit de identificatie, of null.</summary>
        public int? ProdWeek { get; set; }
        public int? ProdYear { get; set; }
        public string ProdText => ProdYear == null ? null : $"wk {ProdWeek}/{ProdYear}";
        public string Faults { get; set; } = "";
        public bool? HasFaults { get; set; }
        public string Label => $"{Address:X2}  {Name}";
    }

    public static class Ds2
    {
        public static byte Checksum(IEnumerable<byte> bytes) => bytes.Aggregate((byte)0, (a, b) => (byte)(a ^ b));

        public static byte[] Telegram(byte address, params byte[] data)
        {
            var t = new List<byte> { address, (byte)(data.Length + 3) };
            t.AddRange(data);
            t.Add(Checksum(t));
            return t.ToArray();
        }

        public static string Hex(IEnumerable<byte> b) => string.Join(" ", b.Select(x => x.ToString("X2")));

        public static string Ascii(IEnumerable<byte> b)
        {
            var sb = new StringBuilder();
            foreach (var x in b) sb.Append(x >= 0x20 && x < 0x7F ? (char)x : '.');
            return sb.ToString();
        }

        /// <summary>Statusbyte (eerste databyte van het antwoord). Gangbare waarden; per regeleenheid kan het afwijken.</summary>
        public static string StatusText(byte s)
        {
            switch (s)
            {
                case 0xA0: return "OK";
                case 0xA1: return "bezig";
                case 0xA2: return "geweigerd";
                case 0xB0: return "ongeldige parameter";
                case 0xB1: return "functie niet ondersteund";
                case 0xB2: return "ongeldig nummer";
                case 0xFF: return "niet begrepen";
                default: return $"status {s:X2}";
            }
        }

        /// <summary>Gangbare DS2-adressen bij E36/E38/E39/E46. Indicatie: per model en bouwjaar kan het verschillen.</summary>
        public static readonly Dictionary<byte, string> Modules = new Dictionary<byte, string>
        {
            [0x00] = "Algemene module / centrale vergrendeling (GM/ZKE)",
            [0x12] = "Motor (DME/DDE)",
            [0x13] = "Motor 2 (DME, V12/2e regeleenheid)",
            [0x32] = "Automaat (EGS)",
            [0x44] = "Startonderbreker (EWS)",
            [0x56] = "Remmen (ABS/ASC/DSC)",
            [0x50] = "Multifunctiestuur (MFL)",
            [0x5B] = "Klimaatregeling (IHKA)",
            [0x60] = "Parkeersensoren (PDC)",
            [0x68] = "Radio",
            [0x80] = "Instrumentenpaneel (IKE/KOMBI)",
            [0xA4] = "Airbag (MRS)",
            [0xC0] = "Info-display (MID)",
            [0xD0] = "Lichtmodule (LCM/LSZ)",
        };

        /// <summary>
        /// BMW-onderdeelnummer uit het DS2-identificatieantwoord: ofwel ASCII (o.a. DME: "1429861…"),
        /// ofwel BCD in de eerste 4 bytes waarvan de eerste nibble geen deel van het nummer is (88 37 86 34 → 8 378 634).
        /// </summary>
        public static string PartNumber(byte[] p)
        {
            if (p == null || p.Length < 4) return null;
            string digits;
            if (p.Take(7).All(b => b >= '0' && b <= '9'))
                digits = Encoding.ASCII.GetString(p, 0, 7);
            else
            {
                var sb = new StringBuilder();
                for (int i = 0; i < 4; i++) { sb.Append((p[i] >> 4).ToString("X")); sb.Append((p[i] & 0x0F).ToString("X")); }
                digits = sb.ToString().Substring(1);
                if (!digits.All(char.IsDigit)) return null;
            }
            if (digits.Trim('0').Length == 0) return null;
            return $"{digits[0]} {digits.Substring(1, 3)} {digits.Substring(4, 3)}";
        }

        /// <summary>
        /// Productiedatum uit het (binaire) DS2-identificatieantwoord: byte 8 = week, byte 9 = jaar, beide BCD
        /// (bv. … 13 98 … = week 13 van 1998). Niet bij identificaties in ASCII (o.a. DME). Null als het niet klopt.
        /// </summary>
        public static (int Week, int Year)? ProductionDate(byte[] p)
        {
            if (p == null || p.Length < 10) return null;
            if (p.Take(7).All(b => b >= '0' && b <= '9')) return null;   // ASCII-identificatie: andere opbouw
            int Bcd(byte b) => (b >> 4) <= 9 && (b & 0x0F) <= 9 ? (b >> 4) * 10 + (b & 0x0F) : -1;
            int week = Bcd(p[8]), yy = Bcd(p[9]);
            if (week < 1 || week > 53 || yy < 0) return null;
            int year = yy >= 80 ? 1900 + yy : 2000 + yy;
            if (year > DateTime.Now.Year) return null;
            return (week, year);
        }

        /// <summary>
        /// Schat de bouwdatum uit de productiedatums van de modules: het jaar dat het vaakst voorkomt
        /// (later vervangen modules vallen dan buiten de schatting) met de bijbehorende weken.
        /// </summary>
        public static string BuildEstimate(IEnumerable<Ds2Module> modules)
        {
            var dated = modules.Where(m => m.ProdYear != null).ToList();
            if (dated.Count == 0) return null;
            var top = dated.GroupBy(m => m.ProdYear.Value).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First();
            if (top.Count() < 2 && dated.Count > 1) return null;   // te weinig samenhang voor een schatting
            int w1 = top.Min(m => m.ProdWeek.Value), w2 = top.Max(m => m.ProdWeek.Value);
            return w1 == w2 ? $"week {w1} van {top.Key}" : $"week {w1}–{w2} van {top.Key}";
        }

        /// <summary>Is deze module duidelijk later gemaakt dan de rest (waarschijnlijk vervangen)?</summary>
        public static bool LikelyReplaced(Ds2Module m, IEnumerable<Ds2Module> all)
        {
            var dated = all.Where(x => x.ProdYear != null).ToList();
            if (m.ProdYear == null || dated.Count < 3) return false;
            int common = dated.GroupBy(x => x.ProdYear.Value).OrderByDescending(g => g.Count()).First().Key;
            return m.ProdYear.Value > common + 1 || (m.ProdYear.Value == common + 1 && m.ProdWeek > 26);
        }

        /// <summary>Profielnaam waaronder eigen DS2-modulenamen in modulenamen.txt staan.</summary>
        public const string UserNamesProfile = "BMW DS2";

        /// <summary>Door de gebruiker gegeven namen (gaan voor de ingebouwde namen).</summary>
        public static Dictionary<int, string> UserNames { get; set; } = new Dictionary<int, string>();

        public static string ModuleName(byte a)
            => UserNames.TryGetValue(a, out var u) ? u : Modules.TryGetValue(a, out var n) ? n : "Onbekende module";

        /// <summary>Adressen waarmee een aangesloten DS2-auto herkend wordt (motor, dashboard, GM, EWS, ABS).</summary>
        public static readonly byte[] DetectAddresses = { 0x12, 0x80, 0x00, 0x44, 0x56 };

        public const byte CmdIdent = 0x00;
        public const byte CmdReadFaults = 0x04;
        public const byte CmdClearFaults = 0x05;
    }

    /// <summary>Echte kabel: COM-poort op 9600 8E1.</summary>
    public sealed class Ds2SerialPort : IDs2Port
    {
        private readonly SerialPort port;
        public string Description => $"{port.PortName} @ 9600 8E1 (DS2)" + (port.DtrEnable || port.RtsEnable ? $", DTR={(port.DtrEnable ? 1 : 0)} RTS={(port.RtsEnable ? 1 : 0)}" : "");
        public string PortName => port.PortName;

        /// <summary>
        /// Zoekt op deze poort een DS2-auto: probeert de DTR/RTS-combinaties en stuurt een identificatieverzoek naar
        /// een paar standaardmodules. Geeft de geopende poort terug als er een geldig DS2-antwoord komt, anders null.
        /// </summary>
        public static Ds2SerialPort Detect(string portName, Action<string> status)
        {
            foreach (var (dtr, rts) in new[] { (false, false), (true, true), (true, false), (false, true) })
            {
                status?.Invoke($"BMW DS2-kabel zoeken op {portName} (DTR={(dtr ? 1 : 0)}, RTS={(rts ? 1 : 0)})...");
                Ds2SerialPort p;
                try { p = new Ds2SerialPort(portName, dtr, rts); }
                catch { return null; }   // poort niet te openen: verder proberen heeft geen zin
                System.Threading.Thread.Sleep(150);
                foreach (byte a in Ds2.DetectAddresses)
                {
                    byte[] tel = Ds2.Telegram(a, Ds2.CmdIdent);
                    byte[] raw;
                    try { raw = p.Exchange(tel, 400); } catch { raw = null; }
                    if (raw != null && raw.Length >= 4 && raw[0] == a && raw[1] == raw.Length
                        && Ds2.Checksum(raw.Take(raw.Length - 1)) == raw[raw.Length - 1])
                        return p;
                }
                p.Dispose();
            }
            return null;
        }

        public Ds2SerialPort(string portName, bool dtr, bool rts)
        {
            port = new SerialPort(portName, 9600, Parity.Even, 8, StopBits.One)
            {
                Handshake = Handshake.None, ReadTimeout = 50, WriteTimeout = 2000, DtrEnable = dtr, RtsEnable = rts
            };
            try { port.Open(); }
            catch (Exception ex)
            {
                port.Dispose();
                throw new IOException($"Kan {portName} niet openen: {ex.Message}", ex);
            }
        }

        public byte[] Exchange(byte[] telegram, int timeoutMs)
        {
            if (!port.IsOpen) throw new IOException("De seriële poort is gesloten.");
            port.DiscardInBuffer();
            port.Write(telegram, 0, telegram.Length);

            var buf = new List<byte>();
            var sw = Stopwatch.StartNew();
            int expected = -1;
            int echoLen = telegram.Length;
            bool echoChecked = false;
            long lastByte = 0;
            while (true)
            {
                if (port.BytesToRead > 0)
                {
                    var tmp = new byte[port.BytesToRead];
                    int n = port.Read(tmp, 0, tmp.Length);
                    for (int i = 0; i < n; i++) buf.Add(tmp[i]);
                    lastByte = sw.ElapsedMilliseconds;

                    if (!echoChecked && buf.Count >= echoLen)
                    {
                        echoChecked = true;
                        if (buf.Take(echoLen).SequenceEqual(telegram)) buf.RemoveRange(0, echoLen);   // echo weg
                    }
                    if (echoChecked && buf.Count >= 2 && expected < 0) expected = buf[1];
                    if (expected > 0 && buf.Count >= expected) return buf.Take(expected).ToArray();
                }
                else
                {
                    long now = sw.ElapsedMilliseconds;
                    if (buf.Count > (echoChecked ? 0 : echoLen) && now - lastByte > 150) break;   // antwoord stopt halverwege
                    if (now > timeoutMs) break;
                    Thread.Sleep(2);
                }
            }
            // Geen echo-kabel en minder bytes dan een echo? Dan is het mogelijk toch een (kort) antwoord.
            if (!echoChecked && buf.Count >= 4 && buf.Count >= buf[1]) return buf.Take(buf[1]).ToArray();
            return null;
        }

        public void Dispose()
        {
            try { if (port.IsOpen) port.Close(); } catch { }
            port.Dispose();
        }
    }

    /// <summary>Gesimuleerde E39 voor de demo-modus.</summary>
    public sealed class Ds2Simulator : IDs2Port
    {
        public string Description => "Demo-modus (gesimuleerde BMW E39, DS2)";
        // Motor: identificatie in ASCII (zoals een echte DME). Overige: binair zoals echte E39-modules:
        // onderdeelnummer (BCD, eerste nibble geen deel), hardware, codering, diagnose, bus, week, jaar, leverancier, software.
        private static byte[] B(string hex) => hex.Split(' ').Select(h => Convert.ToByte(h, 16)).ToArray();
        private readonly Dictionary<byte, (byte[] Ident, List<byte[]> Faults)> ecus = new Dictionary<byte, (byte[], List<byte[]>)>
        {
            [0x12] = (Encoding.ASCII.GetBytes("1430844MS41.1  "), new List<byte[]> { new byte[] { 0x52, 0x21 }, new byte[] { 0x0B, 0x01 } }),
            [0x56] = (B("01 16 47 20 41 05 07 00 20 99 08 02"), new List<byte[]> { new byte[] { 0x1C, 0x05 } }),
            [0xA4] = (B("88 37 23 90 03 01 04 00 22 99 05 11"), new List<byte[]>()),
            [0x80] = (B("F6 91 48 90 05 12 05 09 21 99 10 07"), new List<byte[]>()),
        };

        public byte[] Exchange(byte[] t, int timeoutMs)
        {
            Thread.Sleep(30);
            if (t.Length < 4 || Ds2.Checksum(t.Take(t.Length - 1)) != t[t.Length - 1]) return null;
            if (!ecus.TryGetValue(t[0], out var ecu)) { Thread.Sleep(Math.Min(timeoutMs, 60)); return null; }
            byte cmd = t[2];
            byte[] data;
            switch (cmd)
            {
                case Ds2.CmdIdent: data = new byte[] { 0xA0 }.Concat(ecu.Ident).ToArray(); break;
                case Ds2.CmdReadFaults: data = new byte[] { 0xA0, (byte)ecu.Faults.Count }.Concat(ecu.Faults.SelectMany(f => f)).ToArray(); break;
                case Ds2.CmdClearFaults: ecu.Faults.Clear(); data = new byte[] { 0xA0 }; break;
                default: data = new byte[] { 0xFF }; break;
            }
            return Ds2.Telegram(t[0], data);
        }

        public void Dispose() { }
    }

    /// <summary>DS2-functies: scannen, identificatie, foutgeheugen lezen en wissen.</summary>
    public sealed class Ds2Client : IDisposable
    {
        private readonly IDs2Port port;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        public event Action<bool, string> Traffic;
        public string Description => port.Description;

        public Ds2Client(IDs2Port port) { this.port = port; }

        public async Task<Ds2Response> SendAsync(byte address, byte[] data, int timeoutMs = 600)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var tel = Ds2.Telegram(address, data);
                Traffic?.Invoke(true, "DS2 " + Ds2.Hex(tel));
                var raw = await Task.Run(() => port.Exchange(tel, timeoutMs)).ConfigureAwait(false);
                await Task.Delay(25).ConfigureAwait(false);   // korte rust tussen telegrammen
                if (raw == null) { Traffic?.Invoke(false, "DS2 (geen antwoord)"); return new Ds2Response { Address = address, Error = "geen antwoord" }; }
                Traffic?.Invoke(false, "DS2 " + Ds2.Hex(raw));

                var r = new Ds2Response { Address = raw[0], Raw = raw };
                if (raw.Length < 4 || raw[1] != raw.Length) r.Error = "onvolledig antwoord";
                else if (Ds2.Checksum(raw.Take(raw.Length - 1)) != raw[raw.Length - 1]) r.Error = "controlebyte klopt niet";
                else if (raw[0] != address) r.Error = $"antwoord van ander adres ({raw[0]:X2})";
                else
                {
                    r.Status = raw[2];
                    r.Payload = raw.Skip(3).Take(raw.Length - 4).ToArray();
                }
                return r;
            }
            finally { gate.Release(); }
        }

        public async Task<List<Ds2Module>> ScanAsync(IEnumerable<byte> addresses, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var list = addresses.ToList();
            var found = new List<Ds2Module>();
            for (int i = 0; i < list.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((i, list.Count, $"Adres {list[i]:X2} ({found.Count} gevonden)"));
                var r = await SendAsync(list[i], new[] { Ds2.CmdIdent }, 350);
                if (r.Error == null)
                {
                    var date = r.Ok ? Ds2.ProductionDate(r.Payload) : null;
                    found.Add(new Ds2Module
                    {
                        Address = list[i], Ident = FormatIdent(r), Part = r.Ok ? Ds2.PartNumber(r.Payload) : null,
                        ProdWeek = date?.Week, ProdYear = date?.Year
                    });
                }
            }
            progress?.Report((list.Count, list.Count, $"{found.Count} module(s) gevonden"));
            return found;
        }

        public static string FormatIdent(Ds2Response r)
        {
            if (!r.Ok) return r.StatusText;
            string part = Ds2.PartNumber(r.Payload);
            var date = Ds2.ProductionDate(r.Payload);
            return (part != null ? "onderdeelnr. " + part + "   " : "") + (date != null ? $"wk {date.Value.Week}/{date.Value.Year}   " : "") + $"[{Ds2.Hex(r.Payload)}]";
        }

        public async Task ReadFaultsAsync(Ds2Module m)
        {
            var r = await SendAsync(m.Address, new[] { Ds2.CmdReadFaults }, 1000);
            if (!r.Ok) { m.Faults = r.Error ?? r.StatusText; m.HasFaults = null; return; }
            var p = r.Payload;
            // Veel regeleenheden geven eerst het aantal fouten; de opbouw daarna verschilt per regeleenheid.
            if (p.Length == 0 || p.All(b => b == 0)) { m.Faults = "Geen fouten"; m.HasFaults = false; return; }
            m.HasFaults = true;
            m.Faults = (p.Length > 1 && p[0] > 0 && p[0] <= 50 ? $"{p[0]} fout(en)? – " : "") + "ruwe data: " + Ds2.Hex(p);
        }

        public async Task<(bool Ok, string Message)> ClearFaultsAsync(Ds2Module m)
        {
            var r = await SendAsync(m.Address, new[] { Ds2.CmdClearFaults }, 1500);
            return r.Ok ? (true, "Gewist.") : (false, r.Error ?? r.StatusText);
        }

        public void Dispose() => port.Dispose();
    }
}
