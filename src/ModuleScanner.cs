using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    public sealed class ModuleDtc
    {
        public string Code { get; set; }      // bv. C1241 of B0001-1A
        public string Status { get; set; }
        public string Description { get; set; }
    }

    public sealed class EcuModule
    {
        public int RequestId { get; set; }
        public int ResponseId { get; set; }
        public string Name => ModuleScanner.ModuleName(RequestId);
        /// <summary>Werkende leesmethode: UDS, KWP of OBD (null = nog niet bepaald).</summary>
        public string Method { get; set; }
        public List<ModuleDtc> Dtcs { get; } = new List<ModuleDtc>();
        public string Error { get; set; }
        public bool Read { get; set; }
        public string Label => $"{RequestId:X3}  {Name}";
    }

    /// <summary>
    /// Zoekt regelmodules op de CAN-bus (11-bit, 0x700–0x7F7) en leest/wist hun foutcodes
    /// via UDS (ISO 14229), KWP2000-op-CAN of OBD-mode 03/04 op het fysieke adres.
    /// Werkt alleen bij auto's met CAN-diagnose (meestal vanaf ±2008).
    /// </summary>
    public sealed class ModuleScanner
    {
        private readonly Elm327 elm;
        public ModuleScanner(Elm327 elm) { this.elm = elm; }

        public bool Supported => elm.ProtocolNumber == "6" || elm.ProtocolNumber == "8";

        public async Task<List<EcuModule>> ScanAsync(IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var found = new Dictionary<int, EcuModule>();
            var ids = Enumerable.Range(0x700, 0xF8).Where(id => id != 0x7DF && (id < 0x7E8 || id > 0x7EF)).ToList();
            int canErrors = 0;
            try
            {
                foreach (var cmd in new[] { "ATH1", "ATAT0", "ATST19", "ATCF700", "ATCM700" })
                    await elm.SendAsync(cmd, 1500);

                for (int i = 0; i < ids.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int id = ids[i];
                    progress?.Report((i, ids.Count, $"Adres {id:X3} ({found.Count} gevonden)"));
                    await elm.SendAsync($"ATSH{id:X3}", 1500);
                    string raw = await elm.SendAsync("3E00", 1500);
                    if (raw.ToUpperInvariant().Contains("CAN ERROR") && ++canErrors >= 5)
                        throw new InvalidOperationException("De adapter meldt herhaaldelijk 'CAN ERROR'. Staat het contact aan en is dit een CAN-auto?");

                    foreach (var (respId, payload) in ParseHeaderLines(raw))
                    {
                        bool positive = payload.Length >= 1 && payload[0] == 0x7E;
                        bool negative = payload.Length >= 2 && payload[0] == 0x7F && payload[1] == 0x3E;
                        if ((positive || negative) && !found.ContainsKey(id))
                            found[id] = new EcuModule { RequestId = id, ResponseId = respId };
                    }
                }
                progress?.Report((ids.Count, ids.Count, $"{found.Count} module(s) gevonden"));
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
            return found.Values.OrderBy(m => m.RequestId).ToList();
        }

        /// <summary>Leest regels als "7E8 02 7E 00" (headers aan, single frames).</summary>
        private static IEnumerable<(int Id, byte[] Payload)> ParseHeaderLines(string raw)
        {
            foreach (var line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 3 || t[0].Length != 3) continue;
                int id; byte pci;
                try { id = Convert.ToInt32(t[0], 16); pci = Convert.ToByte(t[1], 16); } catch { continue; }
                if ((pci & 0xF0) != 0) continue;                       // alleen single frames
                var bytes = new List<byte>();
                for (int k = 2; k < t.Length && bytes.Count < (pci & 0x0F); k++)
                {
                    try { bytes.Add(Convert.ToByte(t[k], 16)); } catch { break; }
                }
                yield return (id, bytes.ToArray());
            }
        }

        private async Task SelectAsync(EcuModule m)
        {
            foreach (var cmd in new[] { "ATH0", $"ATSH{m.RequestId:X3}", $"ATCRA{m.ResponseId:X3}", $"ATFCSH{m.RequestId:X3}", "ATFCSD300000", "ATFCSM1" })
                await elm.SendAsync(cmd, 1500);
        }

        public async Task ReadDtcsAsync(IEnumerable<EcuModule> modules, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var list = modules.ToList();
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report((i, list.Count, "Foutcodes lezen: " + list[i].Label));
                    await SelectAsync(list[i]);
                    await ReadOneAsync(list[i]);
                }
                progress?.Report((list.Count, list.Count, "Gereed"));
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
        }

        private async Task ReadOneAsync(EcuModule m)
        {
            m.Dtcs.Clear();
            m.Error = null;
            m.Read = true;

            // 1) UDS: ReadDTCInformation, reportDTCByStatusMask
            if (m.Method == null || m.Method == "UDS")
            {
                var r = await elm.QueryAsync("1902FF", 6000);
                var p = r.FirstPayload(0x59, 0x02);
                if (p != null)
                {
                    m.Method = "UDS";
                    for (int i = 1; i + 3 < p.Length; i += 4)
                    {
                        byte st = p[i + 3];
                        if ((st & 0x8D) == 0) continue;               // geen actuele/bevestigde/wachtende storing
                        string code5 = DtcDatabase.Decode(p[i], p[i + 1]);
                        AddDtc(m, $"{code5}-{p[i + 2]:X2}", UdsStatus(st), Describe(code5, p[i + 2]));
                    }
                    return;
                }
                if (m.Method == "UDS") { m.Error = Why(r); return; }
            }

            // 2) KWP2000: readDTCByStatus
            if (m.Method == null || m.Method == "KWP")
            {
                var r = await elm.QueryAsync("1802FF00", 6000);
                var p = r.FirstPayload(0x58);
                if (p != null)
                {
                    m.Method = "KWP";
                    for (int i = 1; i + 2 < p.Length; i += 3)
                    {
                        if ((p[i] | p[i + 1]) == 0) continue;
                        string code = DtcDatabase.Decode(p[i], p[i + 1]);
                        AddDtc(m, code, $"status {p[i + 2]:X2}", DtcDatabase.Describe(code));
                    }
                    return;
                }
                if (m.Method == "KWP") { m.Error = Why(r); return; }
            }

            // 3) OBD mode 03/07 op het fysieke adres (o.a. Toyota/Lexus)
            bool any = false;
            foreach (var (mode, kind) in new[] { ("03", "opgeslagen"), ("07", "in afwachting") })
            {
                var r = await elm.QueryAsync(mode, 6000);
                byte head = (byte)(Convert.ToByte(mode, 16) + 0x40);
                foreach (var p in r.Payloads(head))
                {
                    any = true;
                    int start = p.Length % 2 == 1 ? 1 : 0;
                    for (int i = start; i + 1 < p.Length; i += 2)
                    {
                        if ((p[i] | p[i + 1]) == 0) continue;
                        string code = DtcDatabase.Decode(p[i], p[i + 1]);
                        AddDtc(m, code, kind, DtcDatabase.Describe(code));
                    }
                }
                if (!any && mode == "03") { m.Error = "Leesmethode niet herkend (" + Why(r) + ")"; return; }
            }
            m.Method = "OBD";
        }

        private static void AddDtc(EcuModule m, string code, string status, string descr)
        {
            if (m.Dtcs.Any(d => d.Code == code && d.Status == status)) return;
            m.Dtcs.Add(new ModuleDtc { Code = code, Status = status, Description = descr });
        }

        private static string Why(ObdResponse r)
            => r.NegativeCode is byte nrc ? $"{ObdService.NrcText(nrc)}, NRC {nrc:X2}" : r.Error;

        public async Task<(bool Ok, string Message)> ClearDtcsAsync(EcuModule m)
        {
            if (m.Method == null) return (false, "Lees eerst de foutcodes van deze module.");
            try
            {
                await SelectAsync(m);
                ObdResponse r;
                switch (m.Method)
                {
                    case "UDS": r = await elm.QueryAsync("14FFFFFF", 10000); return Result(r, 0x54);
                    case "KWP": r = await elm.QueryAsync("14FF00", 10000); return Result(r, 0x54);
                    default: r = await elm.QueryAsync("04", 10000); return Result(r, 0x44);
                }
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
        }

        private static (bool, string) Result(ObdResponse r, byte positive)
            => r.Payloads(positive).Any() ? (true, "Gewist.") : (false, "Geweigerd: " + Why(r));

        // ---------- Teksten ----------
        private static string UdsStatus(byte st)
        {
            var parts = new List<string>();
            if ((st & 0x08) != 0) parts.Add("bevestigd");
            if ((st & 0x04) != 0) parts.Add("in afwachting");
            if ((st & 0x01) != 0) parts.Add("nu actief");
            if ((st & 0x80) != 0) parts.Add("lampje aan");
            return parts.Count == 0 ? $"status {st:X2}" : string.Join(", ", parts);
        }

        private static string Describe(string code5, byte ftb)
        {
            string d = DtcDatabase.Describe(code5);
            string f = FailureType(ftb);
            return f == null ? d : $"{d} – {f}";
        }

        /// <summary>Failure Type Byte volgens SAE J2012 / ISO 15031-6 (meest voorkomende).</summary>
        private static string FailureType(byte b)
        {
            switch (b)
            {
                case 0x00: return null;
                case 0x01: return "algemene elektrische storing";
                case 0x11: return "kortsluiting naar massa";
                case 0x12: return "kortsluiting naar plus";
                case 0x13: return "onderbreking";
                case 0x14: return "kortsluiting naar massa of onderbreking";
                case 0x15: return "kortsluiting naar plus of onderbreking";
                case 0x16: return "spanning te laag";
                case 0x17: return "spanning te hoog";
                case 0x1A: return "weerstand te laag";
                case 0x1B: return "weerstand te hoog";
                case 0x1C: return "spanning buiten bereik";
                case 0x29: return "signaal ongeldig";
                case 0x31: return "geen signaal";
                case 0x87: return "bericht ontbreekt";
                case 0x96: return "interne fout van onderdeel";
                default: return $"subtype {b:X2}";
            }
        }

        /// <summary>Bekende diagnose-adressen. Adressen verschillen per merk; de naam is een indicatie.</summary>
        public static string ModuleName(int id)
        {
            switch (id)
            {
                case 0x7E0: return "Motor (ECM)";
                case 0x7E1: return "Transmissie (TCM)";
                case 0x7E2: return "Hybride / 3e aandrijfmodule";
                case 0x7E3: return "Aandrijfmodule #4";
                case 0x7B0: return "ABS / VSC (Toyota/Lexus)";
                case 0x780: return "Airbag / SRS (Toyota/Lexus)";
                case 0x7C0: return "Instrumentenpaneel (Toyota/Lexus)";
                case 0x7C4: return "Airco (Toyota/Lexus)";
                case 0x750: return "Gateway / carrosserie (Toyota/Lexus)";
                case 0x710: return "Gateway (VW-groep)";
                case 0x713: return "Remmen / ABS (VW-groep)";
                case 0x714: return "Instrumentenpaneel (VW-groep)";
                case 0x715: return "Airbag (VW-groep)";
                case 0x760: return "ABS (Ford)";
                case 0x737: return "Airbag (Ford)";
                case 0x720: return "Instrumentenpaneel (Ford)";
                case 0x726: return "Carrosseriemodule (Ford)";
                case 0x7D1: return "ABS / ESP (Hyundai/Kia)";
                case 0x7D2: return "Airbag (Hyundai/Kia)";
                default: return "Onbekende module";
            }
        }
    }
}
