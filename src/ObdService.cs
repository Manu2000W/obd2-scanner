using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    public sealed class DtcEntry
    {
        public string Code { get; set; }
        public string Kind { get; set; }
        public string Description => DtcDatabase.Describe(Code);
    }

    /// <summary>Diagnosefuncties volgens SAE J1979 / ISO 15031-5 (generieke OBD-2).</summary>
    public sealed class ObdService
    {
        public Elm327 Elm { get; }
        public ObdService(Elm327 elm) { Elm = elm; }

        // ---------- Ondersteunde PID's ----------
        public async Task<SortedSet<int>> GetSupportedPidsAsync(byte mode = 0x01)
        {
            var set = new SortedSet<int>();
            for (int baseP = 0; baseP <= 0xE0; baseP += 0x20)
            {
                string req = mode == 0x02 ? $"02{baseP:X2}00" : $"{mode:X2}{baseP:X2}";
                var r = await Elm.QueryAsync(req, 5000);
                var prefix = mode == 0x02 ? new byte[] { 0x42, (byte)baseP, 0x00 } : new byte[] { (byte)(mode + 0x40), (byte)baseP };
                bool any = false;
                foreach (var p in r.Payloads(prefix))
                {
                    if (p.Length < 4) continue;
                    any = true;
                    uint mask = (uint)(p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3]);
                    for (int i = 0; i < 32; i++)
                        if ((mask & (1u << (31 - i))) != 0) set.Add(baseP + i + 1);
                }
                if (!any || !set.Contains(baseP + 0x20)) break;
            }
            return set;
        }

        public async Task<byte[]> ReadPidAsync(int pid)
        {
            var r = await Elm.QueryAsync($"01{pid:X2}");
            return r.FirstPayload(0x41, (byte)pid);
        }

        // ---------- Foutcodes ----------
        public async Task<(List<string> Codes, string Error)> ReadDtcsAsync(byte mode)
        {
            var r = await Elm.QueryAsync(mode.ToString("X2"), 8000);
            var list = new List<string>();
            if (!r.Ok)
            {
                string e = r.Error ?? "";
                return (list, e.Contains("NO DATA") ? null : e);
            }
            if (r.NegativeCode != null && !r.Payloads((byte)(mode + 0x40)).Any())
                return (list, $"Niet ondersteund (NRC {r.NegativeCode:X2})");

            foreach (var p in r.Payloads((byte)(mode + 0x40)))
            {
                // CAN: eerste byte = aantal codes (oneven lengte). Oudere protocollen: geen telbyte.
                int start = p.Length % 2 == 1 ? 1 : 0;
                for (int i = start; i + 1 < p.Length; i += 2)
                {
                    if (p[i] == 0 && p[i + 1] == 0) continue;
                    string code = DtcDatabase.Decode(p[i], p[i + 1]);
                    if (!list.Contains(code)) list.Add(code);
                }
            }
            return (list, null);
        }

        public async Task<List<DtcEntry>> ReadAllDtcsAsync(Action<string> warn)
        {
            var result = new List<DtcEntry>();
            foreach (var (mode, kind) in new[] { ((byte)0x03, "Opgeslagen"), ((byte)0x07, "In afwachting"), ((byte)0x0A, "Permanent") })
            {
                if (mode == 0x0A && Elm.IsKLine) continue;   // permanente codes bestaan alleen bij CAN-auto's
                var (codes, err) = await ReadDtcsAsync(mode);
                if (err != null && mode != 0x0A) warn?.Invoke($"{kind}: {err}");
                result.AddRange(codes.Select(c => new DtcEntry { Code = c, Kind = kind }));
            }
            return result;
        }

        public async Task<bool> ClearDtcsAsync()
        {
            var r = await Elm.QueryAsync("04", 10000);
            return r.Payloads(0x44).Any();
        }

        // ---------- Readiness ----------
        public async Task<MonitorStatus> ReadMonitorStatusAsync()
            => MonitorStatus.Parse(await ReadPidAsync(0x01));

        // ---------- Voertuiginformatie (mode 09) ----------
        public Task<string> ReadVinAsync() => ReadMode9StringAsync(0x02);

        /// <summary>
        /// VIN rechtstreeks bij de motorcomputer opvragen voor auto's die het niet via mode 09 geven (alleen uitlezen):
        /// CAN: UDS 22 F190, anders KWP2000 1A 90 op 7E0 (o.a. Suzuki).
        /// K-line met KWP2000 (ISO 14230): 1A 90 functioneel, anders fysiek aan de motor (adres 10).
        /// Niet bij ISO 9141 (o.a. Toyota): die motorcomputers kennen deze diensten niet.
        /// </summary>
        public async Task<string> ReadVinFromEcuAsync()
        {
            if (Elm.IsKwpKLine) return await ReadVinKwpKLineAsync();
            if (!Elm.IsCan) return null;
            try
            {
                foreach (var cmd in new[] { "ATH0", "ATAT0", "ATSTC8", "ATSH7E0", "ATCRA7E8", "ATFCSH7E0", "ATFCSD300000", "ATFCSM1" })
                    await Elm.SendAsync(cmd, 1500);
                foreach (var (req, prefix) in new[] { ("22F190", new byte[] { 0x62, 0xF1, 0x90 }), ("1A90", new byte[] { 0x5A, 0x90 }) })
                {
                    var p = (await Elm.QueryAsync(req, 4000)).FirstPayload(prefix);
                    if (p == null) continue;
                    string vin = Ascii(p);
                    vin = new string(vin.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
                    if (vin.Length >= 17) return vin.Substring(vin.Length - 17);
                }
                return null;
            }
            finally
            {
                await Elm.RestoreSessionAsync();
            }
        }

        private static string VinFrom(byte[] p)
        {
            if (p == null) return null;
            string vin = new string(Ascii(p).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            return vin.Length >= 17 ? vin.Substring(vin.Length - 17) : null;
        }

        private async Task<string> ReadVinKwpKLineAsync()
        {
            bool changedHeader = false;
            try
            {
                // 1) Met de standaard (functionele) OBD-header. Een NO DATA herstelt Elm327 zelf (ATPC).
                string vin = VinFrom((await Elm.QueryAsync("1A90", 6000)).FirstPayload(0x5A, 0x90));
                if (vin != null) return vin;

                // 2) Fysiek aan de motorcomputer: formaat 0x81 (fysiek), doel 0x10 (motor), bron 0xF1 (tester).
                changedHeader = true;
                await Elm.SendAsync("ATSH8110F1", 1500);
                return VinFrom((await Elm.QueryAsync("1A90", 10000)).FirstPayload(0x5A, 0x90));
            }
            finally
            {
                if (changedHeader) await Elm.RestoreSessionAsync();
            }
        }
        public Task<string> ReadCalibrationIdAsync() => ReadMode9StringAsync(0x04);
        public Task<string> ReadEcuNameAsync() => ReadMode9StringAsync(0x0A);

        private SortedSet<int> mode9Pids;

        private async Task<string> ReadMode9StringAsync(byte pid)
        {
            // Oudere auto's (K-line, vaak van vóór ~2005) kennen niet alle mode 09-PID's; elk niet-ondersteund
            // verzoek kost daar ca. 3 s herstel. Daarom eerst één keer vragen welke PID's bestaan (0900).
            if (Elm.IsKLine)
            {
                if (mode9Pids == null)
                {
                    mode9Pids = new SortedSet<int>();
                    foreach (var p in (await Elm.QueryAsync("0900", 6000)).Payloads(0x49, 0x00))
                    {
                        if (p.Length < 4) continue;
                        var m = p.Skip(p.Length - 4).ToArray();   // oude protocollen: eerst een telbyte
                        uint mask = (uint)(m[0] << 24 | m[1] << 16 | m[2] << 8 | m[3]);
                        for (int i = 0; i < 32; i++) if ((mask & (1u << (31 - i))) != 0) mode9Pids.Add(i + 1);
                    }
                }
                if (!mode9Pids.Contains(pid)) return null;
            }
            var r = await Elm.QueryAsync($"09{pid:X2}", 6000);
            var parts = r.Payloads(0x49, pid).Where(p => p.Length > 1).ToList();
            if (parts.Count == 0) return null;

            IEnumerable<string> texts;
            if (parts.All(p => p.Length > 5))
                texts = parts.Select(p => Ascii(p.Skip(1)));                         // CAN: 1 bericht per ECU
            else
            {
                // Oud: genummerde stukjes van 4 bytes. Kalibratie-ID's zijn elk 16 bytes (4 stukjes).
                var data = parts.OrderBy(p => p[0]).SelectMany(p => p.Skip(1)).ToList();
                if (pid == 0x04 && data.Count > 16)
                    texts = Enumerable.Range(0, (data.Count + 15) / 16).Select(i => Ascii(data.Skip(i * 16).Take(16)));
                else
                    texts = new[] { Ascii(data) };
            }
            var list = texts.Where(t => t.Length > 0).Distinct().ToList();
            return list.Count == 0 ? null : string.Join("  |  ", list);
        }

        private static string Ascii(IEnumerable<byte> bytes)
        {
            var sb = new StringBuilder();
            foreach (var b in bytes)
            {
                if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
            }
            return sb.ToString().Trim();
        }

        // ---------- Freeze frame (mode 02) ----------
        public async Task<(string Dtc, List<(PidDef Def, double Value)> Values)> ReadFreezeFrameAsync()
        {
            var values = new List<(PidDef, double)>();
            var r = await Elm.QueryAsync("020200", 5000);
            var p = r.FirstPayload(0x42, 0x02, 0x00);
            if (p == null || p.Length < 2 || (p[0] | p[1]) == 0) return (null, values);
            string dtc = DtcDatabase.Decode(p[0], p[1]);

            var supported = await GetSupportedPidsAsync(0x02);
            IEnumerable<int> pids = supported.Count > 0
                ? supported.Where(Pids.ByPid.ContainsKey)
                : new[] { 0x04, 0x05, 0x06, 0x07, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11 };

            foreach (int pid in pids)
            {
                var fr = await Elm.QueryAsync($"02{pid:X2}00", 3000);
                var data = fr.FirstPayload(0x42, (byte)pid, 0x00);
                if (Pids.ByPid[pid].TryDecode(data, out double v)) values.Add((Pids.ByPid[pid], v));
            }
            return (dtc, values);
        }

        // ---------- Regelmodules zoeken ----------
        public async Task<List<string>> ScanEcusAsync()
        {
            var found = new List<string>();
            try
            {
                await Elm.SendAsync("ATH1", 1500);
                string raw = await Elm.SendAsync("0100", 6000);
                foreach (var line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var tokens = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 3) continue;
                    string id, name;
                    if (tokens[0].Length == 3)                         // CAN 11 bit
                    {
                        id = tokens[0];
                        name = EcuName11(id);
                    }
                    else if (tokens[0] == "18" && tokens.Length > 4 && tokens[1] == "DA") // CAN 29 bit
                    {
                        id = string.Join(" ", tokens.Take(4));
                        name = EcuNameAddr(tokens[3]);
                    }
                    else                                               // J1850 / ISO 9141 / KWP
                    {
                        id = string.Join(" ", tokens.Take(3));
                        name = EcuNameAddr(tokens[2]);
                    }
                    string entry = $"{id}  –  {name}";
                    if (!found.Contains(entry)) found.Add(entry);
                }
            }
            finally
            {
                await Elm.SendAsync("ATH0", 1500);
            }
            return found;
        }

        private static string EcuName11(string id)
        {
            switch (id.ToUpperInvariant())
            {
                case "7E8": return "Motorregeling (ECM/PCM)";
                case "7E9": return "Transmissieregeling (TCM)";
                case "7EA": return "Regelmodule #3 (vaak ABS/hybride)";
                default: return "Regelmodule (OBD)";
            }
        }

        private static string EcuNameAddr(string addr)
        {
            switch (addr.ToUpperInvariant())
            {
                case "10": return "Motorregeling (ECM/PCM)";
                case "11": return "Motorregeling #2";
                case "18": return "Transmissieregeling (TCM)";
                case "28": return "ABS / remmen";
                default: return "Regelmodule (adres " + addr + ")";
            }
        }

        // ---------- Fabrikantspecifiek lezen (UDS 0x22) ----------
        public async Task<string> ReadDidAsync(string header, string did)
        {
            did = did.Replace(" ", "").ToUpperInvariant();
            if (did.Length != 4) throw new ArgumentException("DID moet 4 hex-tekens zijn, bv. F190.");
            bool customHeader = !string.IsNullOrWhiteSpace(header);
            try
            {
                if (customHeader) await Elm.SendAsync("ATSH" + header.Replace(" ", ""), 1500);
                var r = await Elm.QueryAsync("22" + did, 5000);
                var p = r.FirstPayload(0x62, Convert.ToByte(did.Substring(0, 2), 16), Convert.ToByte(did.Substring(2, 2), 16));
                if (p != null)
                    return $"HEX:   {BitConverter.ToString(p).Replace("-", " ")}\r\nTEKST: {Ascii(p)}";
                if (r.NegativeCode is byte nrc) return $"Geweigerd door ECU: {NrcText(nrc)} (NRC {nrc:X2})";
                return "Geen antwoord: " + r.Error;
            }
            finally
            {
                if (customHeader && Elm.DefaultHeader != null) await Elm.SendAsync("ATSH" + Elm.DefaultHeader, 1500);
            }
        }

        public static string NrcText(byte nrc)
        {
            switch (nrc)
            {
                case 0x10: return "algemene weigering";
                case 0x11: return "service niet ondersteund";
                case 0x12: return "sub-functie niet ondersteund";
                case 0x13: return "onjuiste lengte/formaat";
                case 0x22: return "voorwaarden niet correct";
                case 0x31: return "verzoek buiten bereik (DID onbekend)";
                case 0x33: return "beveiligingstoegang vereist";
                case 0x78: return "antwoord volgt later";
                case 0x7F: return "service niet ondersteund in huidige sessie";
                default: return "onbekende reden";
            }
        }
    }
}
