using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    /// <summary>Geparseerd antwoord op een OBD-verzoek.</summary>
    public sealed class ObdResponse
    {
        public string Raw { get; private set; }
        public string Error { get; private set; }
        public List<byte[]> Messages { get; } = new List<byte[]>();
        public bool Ok => Messages.Count > 0;

        private static readonly Regex LenLine = new Regex("^[0-9A-F]{3}$", RegexOptions.Compiled);
        private static readonly Regex FrameLine = new Regex("^([0-9A-F]):([0-9A-F]*)$", RegexOptions.Compiled);
        private static readonly Regex HexLine = new Regex("^([0-9A-F]{2})+$", RegexOptions.Compiled);

        public static ObdResponse Parse(string raw)
        {
            var r = new ObdResponse { Raw = raw };
            List<byte> multi = null;
            int multiLen = 0;
            string firstError = null;

            void Flush()
            {
                if (multi == null) return;
                if (multiLen > 0 && multi.Count > multiLen) multi.RemoveRange(multiLen, multi.Count - multiLen);
                if (multi.Count > 0) r.Messages.Add(multi.ToArray());
                multi = null; multiLen = 0;
            }

            foreach (var line0 in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = line0.Trim().ToUpperInvariant();
                if (line.Length == 0 || line.StartsWith("SEARCHING")) continue;
                if (line.StartsWith("BUS INIT") && !line.Contains("ERROR")) continue;

                string compact = line.Replace(" ", "");
                if (LenLine.IsMatch(compact))
                {
                    Flush();
                    multi = new List<byte>();
                    multiLen = Convert.ToInt32(compact, 16);
                    continue;
                }
                var m = FrameLine.Match(compact);
                if (m.Success)
                {
                    if (multi == null) multi = new List<byte>();
                    if (m.Groups[2].Value.Length % 2 == 0) multi.AddRange(HexToBytes(m.Groups[2].Value));
                    continue;
                }
                if (HexLine.IsMatch(compact))
                {
                    Flush();
                    r.Messages.Add(HexToBytes(compact));
                    continue;
                }
                if (firstError == null) firstError = line;
            }
            Flush();
            if (r.Messages.Count == 0) r.Error = firstError ?? "GEEN ANTWOORD";
            return r;
        }

        public static byte[] HexToBytes(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        /// <summary>Alle berichten die met <paramref name="prefix"/> beginnen, zonder die prefix.</summary>
        public IEnumerable<byte[]> Payloads(params byte[] prefix)
        {
            foreach (var m in Messages)
            {
                if (m.Length < prefix.Length) continue;
                bool match = true;
                for (int i = 0; i < prefix.Length; i++) if (m[i] != prefix[i]) { match = false; break; }
                if (match) yield return m.Skip(prefix.Length).ToArray();
            }
        }

        public byte[] FirstPayload(params byte[] prefix) => Payloads(prefix).FirstOrDefault();

        /// <summary>Kopie waarin berichten die met <paramref name="b"/> beginnen die eerste byte kwijt zijn (BMW extended adres).</summary>
        public ObdResponse WithoutLeadingByte(byte b)
        {
            var r = new ObdResponse { Raw = Raw, Error = Error };
            foreach (var m in Messages) r.Messages.Add(m.Length > 1 && m[0] == b ? m.Skip(1).ToArray() : m);
            return r;
        }

        /// <summary>Negatief antwoord (7F mode NRC) aanwezig?</summary>
        public byte? NegativeCode => Messages.Where(m => m.Length >= 3 && m[0] == 0x7F).Select(m => (byte?)m[2]).FirstOrDefault();

        public string Describe()
        {
            if (Ok) return string.Join(" | ", Messages.Select(m => BitConverter.ToString(m).Replace("-", " ")));
            return Error;
        }
    }

    /// <summary>Communicatie met een ELM327 (of kloon / STN-compatibele) adapter.</summary>
    public sealed class Elm327 : IDisposable
    {
        private readonly IObdLink link;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

        /// <summary>Verkeer: (true = verzonden, tekst).</summary>
        public event Action<bool, string> Traffic;
        public event Action<Exception> ConnectionLost;

        public string AdapterVersion { get; private set; } = "";
        /// <summary>Adapter met STN-chip (OBDLink e.d.), herkend aan het antwoord op STI.</summary>
        public bool IsStn { get; private set; }
        public string StnVersion { get; private set; }
        public string StnDevice { get; private set; }

        /// <summary>
        /// Luistert <paramref name="ms"/> ms mee met al het verkeer dat de huidige filters doorlaten (ATMA) en geeft de
        /// ruwe regels terug. Alleen lezen: er wordt niets verzonden op de bus.
        /// </summary>
        public async Task<string> MonitorAsync(int ms, bool logTraffic = true)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                Traffic?.Invoke(true, $"ATMA  (meeluisteren, {ms} ms)");
                string r = await Task.Run(() => link.Monitor("ATMA", ms)).ConfigureAwait(false);
                r = Clean("ATMA", r);
                Traffic?.Invoke(false, logTraffic ? r : $"({r.Split('\r', '\n').Count(l => l.Trim().Length > 0)} regels, zie het opnamebestand)");
                return r;
            }
            catch (TimeoutException) { return ""; }
            finally { gate.Release(); }
        }
        public string ProtocolName { get; private set; } = "";
        public string ProtocolNumber { get; private set; } = "";
        public string LinkDescription => link.Description;
        public bool IsDemo => link is SimulatorLink;
        public bool IsOpen => link.IsOpen && !lost;
        public int DefaultTimeout { get; set; } = 2500;
        private bool lost;

        public Elm327(IObdLink link) { this.link = link; }

        public static readonly (string Code, string Name)[] Protocols =
        {
            ("0", "Automatisch"),
            ("1", "SAE J1850 PWM (41,6 kbaud) – Ford"),
            ("2", "SAE J1850 VPW (10,4 kbaud) – GM"),
            ("3", "ISO 9141-2 (5 baud init)"),
            ("4", "ISO 14230-4 KWP (5 baud init)"),
            ("5", "ISO 14230-4 KWP (fast init)"),
            ("6", "ISO 15765-4 CAN (11 bit, 500 kbaud)"),
            ("7", "ISO 15765-4 CAN (29 bit, 500 kbaud)"),
            ("8", "ISO 15765-4 CAN (11 bit, 250 kbaud)"),
            ("9", "ISO 15765-4 CAN (29 bit, 250 kbaud)"),
        };

        public async Task<string> SendAsync(string command, int timeoutMs = 0)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() => SendCore(command, timeoutMs > 0 ? timeoutMs : DefaultTimeout)).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        public async Task<ObdResponse> QueryAsync(string request, int timeoutMs = 0)
            => ObdResponse.Parse(await SendAsync(request, timeoutMs).ConfigureAwait(false));

        private string SendCore(string command, int timeoutMs)
        {
            if (lost) throw new IOException("Verbinding met de adapter is verbroken.");
            if (reinitPending && IsObdRequest(command))
            {
                timeoutMs = Math.Max(timeoutMs, 10000);
                reinitPending = false;
            }
            Traffic?.Invoke(true, command);
            string resp;
            try
            {
                resp = link.Exchange(command, timeoutMs);
            }
            catch (TimeoutException)
            {
                resp = "TIMEOUT";
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is UnauthorizedAccessException)
            {
                lost = true;
                Traffic?.Invoke(false, "!! Verbinding verbroken: " + ex.Message);
                ConnectionLost?.Invoke(ex);
                throw new IOException("Verbinding met de adapter is verbroken: " + ex.Message, ex);
            }

            resp = Clean(command, resp);
            Traffic?.Invoke(false, resp);

            // K-line (ISO 9141 / KWP2000): sommige ECU's (o.a. Toyota/Lexus) laten de sessie vallen na een
            // verzoek dat ze niet kennen; daarna komt op alles NO DATA. ATPC sluit het protocol zodat het
            // volgende verzoek opnieuw initialiseert (ca. 3 s) en de verbinding weer werkt.
            if (IsKLine && IsObdRequest(command) && resp.ToUpperInvariant().Contains("NO DATA"))
            {
                try
                {
                    Traffic?.Invoke(true, "ATPC");
                    string pc = Clean("ATPC", link.Exchange("ATPC", 1500));
                    Traffic?.Invoke(false, pc + "   (K-line: verbinding wordt bij het volgende verzoek opnieuw opgebouwd)");
                    reinitPending = true;
                }
                catch (TimeoutException) { }
            }
            return resp;
        }

        /// <summary>Na ATPC duurt het volgende verzoek langer (5-baud-init, ca. 3 s).</summary>
        private bool reinitPending;

        private static bool IsObdRequest(string command)
        {
            string c = command.Replace(" ", "");
            return c.Length >= 2 && !c.StartsWith("AT", StringComparison.OrdinalIgnoreCase) && c.All(Uri.IsHexDigit);
        }

        /// <summary>K-line-protocol (ISO 9141-2, KWP2000 5-baud of snel)?</summary>
        public bool IsKLine => ProtocolNumber.Length > 0 && "345".Contains(ProtocolNumber.Substring(0, 1));

        private static string Clean(string command, string resp)
        {
            string cmdCompact = command.Replace(" ", "").ToUpperInvariant();
            var lines = resp.Replace("\n", "\r").Split('\r')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToList();
            if (lines.Count > 0 && lines[0].Replace(" ", "").ToUpperInvariant() == cmdCompact) lines.RemoveAt(0);
            return string.Join("\r\n", lines);
        }

        /// <summary>Initialiseert de adapter en maakt verbinding met de auto.</summary>
        /// <param name="hint">Protocolnummer dat de vorige keer werkte: wordt eerst geprobeerd (ATTPA), met automatisch zoeken als terugval.</param>
        public async Task InitializeAsync(string protocol, Action<string> status, string hint = null)
        {
            status?.Invoke("Adapter resetten...");
            string z = await SendAsync("ATZ", 5000);
            await Task.Delay(300);

            // Instellingen; sommige klonen kennen niet alles ('?'), dat is niet erg.
            foreach (var cmd in new[] { "ATE0", "ATL0", "ATS1", "ATH0", "ATAT1" })
                await SendAsync(cmd, 1500);

            string ver = await SendAsync("ATI", 1500);
            AdapterVersion = string.IsNullOrWhiteSpace(ver) ? z : ver;
            if (AdapterVersion.Contains("\n")) AdapterVersion = AdapterVersion.Split('\n').Last().Trim();

            // STN-chip (OBDLink e.d.)? Die meldt zich bij ATI als 'ELM327 v1.4b'; STI/STDI geven de echte chip en het apparaat.
            // Een gewone ELM327 of kloon antwoordt '?', dat is geen probleem.
            string sti = (await SendAsync("STI", 1500)).Trim();
            if (sti.StartsWith("STN", StringComparison.OrdinalIgnoreCase))
            {
                IsStn = true;
                StnVersion = sti.Split('\n').First().Trim();
                string stdi = (await SendAsync("STDI", 1500)).Trim();
                StnDevice = stdi.Contains("?") || stdi.Length == 0 ? null : stdi.Split('\n').First().Trim();
                AdapterVersion = (StnDevice ?? "STN-adapter") + " (" + StnVersion + ", ELM327-compatibel)";
            }

            bool auto = string.IsNullOrEmpty(protocol) || protocol == "0";
            if (auto && !string.IsNullOrEmpty(hint) && hint != "0")
            {
                string tp = await SendAsync("ATTPA" + hint, 1500);
                if (tp.Contains("?")) await SendAsync("ATSP0", 1500);
            }
            else await SendAsync("ATSP" + (auto ? "0" : protocol), 1500);

            status?.Invoke("Verbinden met de auto (protocol zoeken, kan tot 15 s duren)...");
            var r = await QueryAsync("0100", 20000);
            if (r.FirstPayload(0x41, 0x00) == null)
            {
                throw new IOException(
                    $"Adapter gevonden ({AdapterVersion}), maar de auto antwoordt niet ({r.Error}).\n\n" +
                    "• Staat het contact aan (of draait de motor)?\n" +
                    "• Zit de stekker goed in de OBD-poort?\n" +
                    "• Probeer eventueel een vast protocol i.p.v. 'Automatisch'.");
            }

            ProtocolName = (await SendAsync("ATDP", 1500)).Replace("AUTO, ", "").Trim();
            ProtocolNumber = (await SendAsync("ATDPN", 1500)).Trim().TrimStart('A', 'a');
            status?.Invoke("Verbonden.");
        }

        /// <summary>
        /// Zet de adapter terug in de normale OBD-toestand na werk met eigen headers/filters
        /// (standaardinstellingen, normale header, protocol opnieuw openen).
        /// </summary>
        public async Task RestoreSessionAsync()
        {
            string r = await RestoreCoreAsync(false);
            // Adapter vastgelopen ('CAN ERROR', o.a. ELM327-klonen)? Eén keer herstarten, anders blijft de verbinding onbruikbaar.
            if (r.ToUpperInvariant().Contains("CAN ERROR")) await RestoreCoreAsync(true);
        }

        private async Task<string> RestoreCoreAsync(bool reset)
        {
            if (reset)
            {
                Traffic?.Invoke(true, "(adapter vastgelopen – herstarten)");
                await SendAsync("ATPC", 1500);   // protocol sluiten (CAN-controller uit de foutstatus)
                await SendAsync("ATZ", 5000);
                await Task.Delay(500);
                if (IsStn) await SendAsync("STI", 1500);   // na ATZ is een STN-adapter weer gewoon klaar; alleen ter controle in het log
            }
            await SendAsync("ATD", 3000);
            await Task.Delay(100);
            foreach (var cmd in new[] { "ATE0", "ATL0", "ATS1", "ATH0", "ATAT1" })
                await SendAsync(cmd, 1500);
            if (ProtocolNumber.Length > 0) await SendAsync("ATTP" + ProtocolNumber, 1500);
            return await SendAsync("0100", 10000);
        }

        /// <summary>
        /// Herstart de adapter (ATZ) en zet de verbinding met de auto opnieuw op. Voor als een adapter
        /// vastloopt in 'CAN ERROR'. Geeft true als de auto daarna weer antwoordt.
        /// </summary>
        public async Task<bool> ResetAdapterAsync()
        {
            await RestoreCoreAsync(true);
            var r = await QueryAsync("0100", 10000);
            return r.FirstPayload(0x41, 0x00) != null;
        }

        /// <summary>KWP2000 over de K-line (ISO 14230-4, protocol 4 of 5)?</summary>
        public bool IsKwpKLine => ProtocolNumber.Length > 0 && "45".Contains(ProtocolNumber.Substring(0, 1));

        public bool IsCan =>ProtocolNumber.Length > 0 && "6789ABC".Contains(ProtocolNumber.Substring(0, 1).ToUpperInvariant());

        /// <summary>Standaard (functionele) header voor het actieve protocol.</summary>
        public string DefaultHeader
        {
            get
            {
                switch (ProtocolNumber.ToUpperInvariant())
                {
                    case "6": case "8": return "7DF";
                    case "7": case "9": return "18DB33F1";
                    case "1": return "616AF1";
                    case "2": case "3": return "686AF1";
                    case "4": case "5": return "C133F1";
                    default: return null;
                }
            }
        }

        public async Task<double?> ReadVoltageAsync()
        {
            string s = await SendAsync("ATRV", 1500);
            var m = Regex.Match(s, @"(\d+[.,]\d+)");
            if (m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double v)) return v;
            return null;
        }

        public void Dispose()
        {
            try { link.Dispose(); } catch { }
        }
    }
}


