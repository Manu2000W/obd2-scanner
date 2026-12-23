using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    public sealed class ModuleDtc
    {
        public string Code { get; set; }      // bv. C1241, B0001-1A of BMW-hex 2A87
        public string Status { get; set; }
        public string Description { get; set; }
    }

    public sealed class EcuModule
    {
        /// <summary>Standaard: CAN-ID van het verzoek (bv. 7B0). BMW: extended adres (bv. 12).</summary>
        public int Address { get; set; }
        public bool Extended { get; set; }
        public int RequestId { get; set; }
        public int ResponseId { get; set; }
        public string Name { get; set; }
        /// <summary>Werkende leesmethode: UDS, KWP of OBD (null = nog niet bepaald).</summary>
        public string Method { get; set; }
        public List<ModuleDtc> Dtcs { get; } = new List<ModuleDtc>();
        public string Error { get; set; }
        public bool Read { get; set; }
        /// <summary>Module antwoordt, maar kent geen enkele dienst om foutcodes te lezen (bijv. 7F1 bij een Mazda 3). Geen leesfout.</summary>
        public bool NoDtcMemory { get; set; }
        /// <summary>Naam die de module zelf doorgeeft (UDS 22 F197), bijv. om voorste en achterste BCM te onderscheiden.</summary>
        public string SystemName { get; set; }
        /// <summary>VW TP 2.0: Address is het logische adres (bv. 01 = motor); RequestId/ResponseId het laatst gebruikte kanaal.</summary>
        public bool Tp20 { get; set; }
        /// <summary>"MS" = Ford MS-CAN (125 kbit/s, OBD-pinnen 3/11, alleen met een STN-adapter zoals de OBDLink EX/MX+).</summary>
        public string Bus { get; set; }
        /// <summary>29-bit CAN (ISO 15765-4 normal fixed): verzoek 18 DA xx F1, antwoord 18 DA F1 xx; Address = xx.</summary>
        public bool Can29 { get; set; }
        /// <summary>Oudere VW/Audi via KKL-kabel (KWP1281); Address = VAG-adres (bv. 01 = motor), Baud = gebruikte baudrate.</summary>
        public bool Kwp1281 { get; set; }
        public int Baud { get; set; }
        public string AddressText => Extended || Tp20 || Can29 || Kwp1281 ? Address.ToString("X2") : Address.ToString("X3");
        public string Label => $"{AddressText}  {Name}";
        public string Route => Kwp1281 ? $"K-line {Address:X2}" : Can29 ? $"29-bit 18DA{Address:X2}F1 → 18DAF1{Address:X2}" : Tp20 ? $"TP2.0 {Address:X2}" : Bus == "MS" ? $"MS-CAN {RequestId:X3} → {ResponseId:X3}" : Extended ? $"{RequestId:X3}/{Address:X2} → {ResponseId:X3}" : $"{RequestId:X3} → {ResponseId:X3}";
    }

    /// <summary>
    /// Zoekt regelmodules op de CAN-bus en leest/wist hun foutcodes via UDS (ISO 14229),
    /// KWP2000-op-CAN of OBD-mode 03/04 op het fysieke adres.
    /// Standaard adressering: elk module een eigen 11-bit ID (antwoord meestal ID+8).
    /// BMW/Mini: alles via de gateway (6F1) met het moduleadres als eerste databyte (extended addressing).
    /// </summary>
    public sealed class ModuleScanner
    {
        private readonly Elm327 elm;
        public VehicleProfile Profile { get; }

        public ModuleScanner(Elm327 elm, VehicleProfile profile)
        {
            this.elm = elm;
            Profile = profile;
        }

        public bool Supported => elm.ProtocolNumber == "6" || elm.ProtocolNumber == "8";

        /// <summary>
        /// Maximaal aantal keer dat de adapter tijdens één zoek- of leesronde herstart wordt na 'CAN ERROR'.
        /// Daarnaast stopt het zoeken als de adapter twee keer achter elkaar op hetzelfde adres vastloopt (geen vooruitgang).
        /// </summary>
        public const int MaxRecoveries = 15;
        /// <summary>Hoe vaak de adapter tijdens deze scanner-sessie herstart is.</summary>
        public int Recovered { get; private set; }
        /// <summary>CAN-ID's (700–7FF) waarop tijdens het meeluisteren al normaal verkeer was; die worden niet gescand.</summary>
        public HashSet<int> BusyIds { get; private set; } = new HashSet<int>();
        public int SkippedBusy { get; private set; }

        /// <summary>Haalt uit ATMA-uitvoer (headers aan) de 11-bit ID's in het bereik 700–7FF.</summary>
        public static HashSet<int> ParseBusyIds(string monitor)
        {
            var set = new HashSet<int>();
            foreach (var line in (monitor ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(' ');
                if (t.Length < 2 || t[0].Length != 3) continue;
                if (int.TryParse(t[0], System.Globalization.NumberStyles.HexNumber, null, out int id) && id >= 0x700 && id <= 0x7FF)
                    set.Add(id);
            }
            return set;
        }

        // ------------------------------------------------------------------
        //  Zoeken
        // ------------------------------------------------------------------
        /// <summary>Meldingen voor het log (bijv. waarom MS-CAN is overgeslagen).</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>STN-opdrachten om tussen de gewone diagnose-CAN (HS) en Ford MS-CAN (pinnen 3/11, 125 kbit/s) te wisselen.</summary>
        public const string StnHsCan = "STP33", StnMsCan = "STP53";

        public async Task<List<EcuModule>> ScanAsync(bool onlyKnown, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            if (Profile.IsTp20) return await ScanTp20Async(onlyKnown, progress, ct);
            var list = await ScanBusAsync(onlyKnown, progress, ct, null);
            if (Profile.Can29 && !Profile.IsBmw) list.AddRange(await Scan29Async(progress, ct));
            if (Profile.MsCan && !Profile.IsBmw)
            {
                if (!elm.IsStn)
                    Notes.Add("MS-CAN (carrosserie, audio, airco bij Ford) overgeslagen: daarvoor is een adapter met MS-CAN nodig, zoals de OBDLink EX of MX+.");
                else
                {
                    var ms = await ScanBusAsync(onlyKnown, progress, ct, "MS");
                    list.AddRange(ms);
                }
            }
            return list;
        }

        private async Task<List<EcuModule>> ScanBusAsync(bool onlyKnown, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct, string bus)
        {
            var found = new Dictionary<int, EcuModule>();
            List<int> addrs = onlyKnown && Profile.Modules.Count > 0
                ? Profile.Modules.Keys.OrderBy(a => a).ToList()
                : Enumerable.Range(Profile.ScanFrom, Math.Max(0, Profile.ScanTo - Profile.ScanFrom + 1)).ToList();
            // BMW: F1 = tester, DF en E0–EF = functionele groepsadressen (daar antwoorden meerdere modules tegelijk).
            if (Profile.IsBmw) addrs.RemoveAll(a => a == 0xF1 || a == 0xDF || (a >= 0xE0 && a <= 0xEF) || a > 0xFF);
            else addrs.RemoveAll(a => a == 0x7DF || (a >= 0x7E8 && a <= 0x7EF));

            var setup = Profile.IsBmw
                ? new[] { "ATH1", "ATAT0", "ATST19", "ATSH6F1", "ATCF600", "ATCM700" }
                : new[] { "ATH1", "ATAT0", "ATST19", "ATCF700", "ATCM700" };
            int recoveries = 0, lastRecoveryAt = -1;
            try
            {
                if (bus == "MS")
                {
                    progress?.Report((0, addrs.Count, "Overschakelen naar MS-CAN (pinnen 3/11)..."));
                    string r = await elm.SendAsync(StnMsCan, 1500);
                    if (r.Contains("?") || r.ToUpperInvariant().Contains("ERROR"))
                    {
                        Notes.Add("MS-CAN overgeslagen: de adapter kent " + StnMsCan + " niet (" + r.Trim() + "). Nodig: OBDLink EX of MX+.");
                        return new List<EcuModule>();
                    }
                    Notes.Add("MS-CAN (pinnen 3/11, 125 kbit/s) doorzocht.");
                }
                foreach (var cmd in setup) await elm.SendAsync(cmd, 1500);
                if (!Profile.IsBmw)
                {
                    // Eerst ~1,5 s meeluisteren (alleen lezen): ID's die al normaal verkeer hebben overslaan, anders
                    // botst ons verzoek met dat verkeer en loopt de foutteller van de adapter op (bus-off, 'CAN ERROR').
                    progress?.Report((0, addrs.Count, "Meeluisteren met het CAN-verkeer..."));
                    BusyIds = ParseBusyIds(await elm.MonitorAsync(1500));
                    int before = addrs.Count;
                    addrs.RemoveAll(a => BusyIds.Contains(a));
                    if (addrs.Count < before) SkippedBusy = before - addrs.Count;
                }
                if (Profile.IsBmw)
                {
                    string test = await elm.SendAsync("ATCEA" + addrs.FirstOrDefault().ToString("X2"), 1500);
                    if (test.Contains("?"))
                        throw new InvalidOperationException(
                            "Deze adapter ondersteunt geen 'extended addressing' (ATCEA). Dat is nodig voor BMW/Mini.\n\n" +
                            "Gebruik een OBDLink (SX/MX+/EX) of vLinker; goedkope ELM327-klonen kunnen dit meestal niet.");
                }

                for (int i = 0; i < addrs.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int a = addrs[i];
                    string aText = Profile.IsBmw ? a.ToString("X2") : a.ToString("X3");
                    progress?.Report((i, addrs.Count, $"Adres {aText} ({found.Count} gevonden)"));

                    await elm.SendAsync(Profile.IsBmw ? $"ATCEA{a:X2}" : $"ATSH{a:X3}", 1500);
                    await Task.Delay(30, ct);   // korte rust: sommige adapters/auto's raken in de fout bij te snel achter elkaar vragen
                    bool retryAddress = false;
                    // BMW: sommige modules (o.a. JBBF, KOMBI, CIC bij de E9x) negeren TesterPresent 3E00 en antwoorden
                    // alleen op 3E01; andere (o.a. EGS) juist alleen op 3E00. Daarom 3E01 als tweede poging.
                    foreach (string probe in Profile.IsBmw ? new[] { "3E00", "3E01" } : new[] { "3E00" })
                    {
                        string raw = await elm.SendAsync(probe, 1500);
                        if (raw.Trim().Equals("TIMEOUT", StringComparison.OrdinalIgnoreCase))
                        {
                            // Adapter bleef hangen (gezien bij een Mercedes Vito en een Mazda 3 met OBDLink EX, direct na het
                            // meeluisteren). De verbinding heeft hem al onderbroken; header opnieuw zetten en dit adres nog één keer.
                            await elm.SendAsync(Profile.IsBmw ? $"ATCEA{a:X2}" : $"ATSH{a:X3}", 1500);
                            raw = await elm.SendAsync(probe, 1500);
                        }
                        if (raw.ToUpperInvariant().Contains("CAN ERROR"))
                        {
                            // Eén losse CAN ERROR komt voor; blijft het, dan is de adapter vastgelopen (bus-off; gezien bij een Mazda 3 met OBDLink EX):
                            // adapter herstarten en bij dit adres verder.
                            await Task.Delay(150, ct);
                            raw = await elm.SendAsync(probe, 1500);
                            if (raw.ToUpperInvariant().Contains("CAN ERROR"))
                            {
                                bool noProgress = i == lastRecoveryAt;
                                lastRecoveryAt = i;
                                if (++recoveries > MaxRecoveries || noProgress)
                                    throw new InvalidOperationException(
                                        $"De adapter blijft vastlopen ('CAN ERROR'), ook na {recoveries - 1}× herstarten.\n\n" +
                                        "Probeer 'Snel: alleen bekende adressen' (minder vragen). Blijft het gebeuren, sla dan het Log op: " +
                                        "daarin staat precies waar het misgaat.");
                                progress?.Report((i, addrs.Count, $"Adapter liep vast – herstarten ({recoveries}/{MaxRecoveries})..."));
                                if (!await elm.ResetAdapterAsync())
                                    throw new InvalidOperationException("De adapter liep vast ('CAN ERROR') en de auto antwoordt ook na herstarten niet meer. Staat het contact nog aan?");
                                foreach (var cmd in setup) await elm.SendAsync(cmd, 1500);
                                Recovered++;
                                retryAddress = true;
                                break;
                            }
                        }

                        foreach (var (respId, payload) in ParseHeaderLines(raw))
                        {
                            bool positive = payload.Length >= 1 && payload[0] == 0x7E;
                            bool negative = payload.Length >= 2 && payload[0] == 0x7F && payload[1] == 0x3E;
                            if (!(positive || negative) || found.ContainsKey(a)) continue;
                            if (Profile.IsBmw && respId != 0x600 + a) continue;   // antwoord van een andere module
                            found[a] = new EcuModule
                            {
                                Address = a,
                                Extended = Profile.IsBmw,
                                RequestId = Profile.IsBmw ? 0x6F1 : a,
                                ResponseId = respId,
                                Name = Profile.ModuleName(a),
                                Bus = bus,
                            };
                        }
                        if (found.ContainsKey(a)) break;
                    }
                    if (retryAddress) i--;   // na herstarten hetzelfde adres opnieuw
                }
                progress?.Report((addrs.Count, addrs.Count, $"{found.Count} module(s) gevonden" + (bus == "MS" ? " op MS-CAN" : "") +
                    (Recovered > 0 ? $" (adapter {Recovered}× herstart na 'CAN ERROR')" : "") +
                    (SkippedBusy > 0 ? $" – {SkippedBusy} ID('s) met eigen verkeer overgeslagen" : "")));
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
            return found.Values.OrderBy(m => m.Address).ToList();
        }

        /// <summary>
        /// Leest regels als "7E8 02 7E 00" of (BMW) "612 F1 02 7E 00" (headers aan, single frames).
        /// </summary>
        public static IEnumerable<(int Id, byte[] Payload)> ParseHeaderLines(string raw)
        {
            foreach (var line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (t.Count < 3 || t[0].Length != 3) continue;
                int id;
                try { id = Convert.ToInt32(t[0], 16); } catch { continue; }
                if (t[1].Equals("F1", StringComparison.OrdinalIgnoreCase)) t.RemoveAt(1);   // extended adres van de tester
                if (t.Count < 2) continue;
                byte pci;
                try { pci = Convert.ToByte(t[1], 16); } catch { continue; }
                if ((pci & 0xF0) != 0) continue;                       // alleen single frames
                var bytes = new List<byte>();
                for (int k = 2; k < t.Count && bytes.Count < (pci & 0x0F); k++)
                {
                    try { bytes.Add(Convert.ToByte(t[k], 16)); } catch { break; }
                }
                yield return (id, bytes.ToArray());
            }
        }

        // ------------------------------------------------------------------
        //  VW TP 2.0 (VW/Audi/Seat/Skoda ±2004–2012)
        // ------------------------------------------------------------------
        private async Task<List<EcuModule>> ScanTp20Async(bool onlyKnown, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var found = new List<EcuModule>();
            // Altijd alle adressen: de adressen per model verschillen, en elke module geeft zelf zijn naam (±15–20 s).
            List<int> addrs = Enumerable.Range(Profile.ScanFrom, Math.Max(0, Profile.ScanTo - Profile.ScanFrom + 1)).ToList();
            var tp = new VwTp20(elm);
            try
            {
                await tp.PrepareAsync();
                for (int i = 0; i < addrs.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int a = addrs[i];
                    progress?.Report((i, addrs.Count, $"TP 2.0 – adres {a:X2} ({found.Count} gevonden)"));
                    if (!await tp.OpenAsync(a)) continue;
                    var m = new EcuModule { Address = a, Tp20 = true, RequestId = tp.TxId, ResponseId = tp.RxId, Name = Profile.ModuleName(a), Method = "TP2.0" };
                    // De module zegt zelf hoe hij heet (onderdeelnummer + naam), bv. "1K0907530AA J533 Gateway".
                    try { m.SystemName = VwTp20.IdentText(await tp.RequestAsync(0x1A, 0x9B)); } catch (TimeoutException) { }
                    await tp.CloseAsync();
                    if (m.Name == "Onbekende module") m.Name = "VAG-module " + a.ToString("X2");
                    found.Add(m);
                }
                progress?.Report((addrs.Count, addrs.Count, $"{found.Count} module(s) gevonden (TP 2.0)"));
            }
            finally
            {
                await tp.CloseAsync();
                await elm.RestoreSessionAsync();
            }
            return found;
        }

        private async Task ReadTp20Async(VwTp20 tp, EcuModule m)
        {
            m.Dtcs.Clear();
            m.Error = null;
            m.Read = true;
            try
            {
                if (!await tp.OpenAsync(m.Address)) { m.Error = "Kanaal openen mislukt (module antwoordt niet)"; return; }
                m.RequestId = tp.TxId; m.ResponseId = tp.RxId;
                await tp.RequestAsync(0x10, 0x89);                     // VAG-diagnosesessie
                var p = await tp.RequestAsync(0x18, 0x02, 0xFF, 0x00);  // readDiagnosticTroubleCodesByStatus
                if (p == null) { m.Error = "Geen (volledig) antwoord op foutcodes lezen"; return; }
                if (p.Length >= 3 && p[0] == 0x7F) { m.Error = $"{ObdService.NrcText(p[2])}, NRC {p[2]:X2}"; return; }
                if (p[0] != 0x58) { m.Error = "Onverwacht antwoord"; return; }
                for (int i = 2; i + 2 < p.Length; i += 3)
                {
                    if ((p[i] | p[i + 1]) == 0 || (p[i] == 0xFF && p[i + 1] == 0xFF)) continue;   // FFFF = "geen fouten"
                    string code = VwTp20.Code(p[i], p[i + 1]);
                    AddDtc(m, code, $"status {p[i + 2]:X2}", Lookup(code) ?? VwTp20.Describe(code));
                }
                if (string.IsNullOrEmpty(m.SystemName))
                    try { m.SystemName = VwTp20.IdentText(await tp.RequestAsync(0x1A, 0x9B)); } catch (TimeoutException) { }
            }
            finally { await tp.CloseAsync(); }
        }

        private async Task<(bool Ok, string Message)> ClearTp20Async(EcuModule m)
        {
            var tp = new VwTp20(elm);
            try
            {
                await tp.PrepareAsync();
                if (!await tp.OpenAsync(m.Address)) return (false, "Kanaal openen mislukt (module antwoordt niet).");
                await tp.RequestAsync(0x10, 0x89);
                var p = await tp.RequestAsync(0x14, 0xFF, 0x00);
                if (p != null && p.Length >= 1 && p[0] == 0x54) return (true, "Gewist.");
                return (false, p != null && p.Length >= 3 && p[0] == 0x7F ? $"Geweigerd: {ObdService.NrcText(p[2])} (NRC {p[2]:X2})" : "Geen bevestiging van de module.");
            }
            finally
            {
                await tp.CloseAsync();
                await elm.RestoreSessionAsync();
            }
        }

        private async Task<List<(string Name, string Value)>> InfoTp20Async(EcuModule m)
        {
            var result = new List<(string, string)>();
            var tp = new VwTp20(elm);
            try
            {
                await tp.PrepareAsync();
                if (!await tp.OpenAsync(m.Address)) return result;
                result.Add(("TP 2.0-kanaal", $"zenden {tp.TxId:X3}, ontvangen {tp.RxId:X3}"));
                string id = VwTp20.IdentText(await tp.RequestAsync(0x1A, 0x9B));
                if (id.Length > 0) result.Add(("Identificatie (1A 9B)", id));
            }
            finally
            {
                await tp.CloseAsync();
                await elm.RestoreSessionAsync();
            }
            return result;
        }

        // ------------------------------------------------------------------
        //  29-bit CAN (18 DA xx F1)
        // ------------------------------------------------------------------
        private string Protocol29 => elm.ProtocolNumber == "8" || elm.ProtocolNumber == "9" ? "9" : "7";

        private async Task<List<EcuModule>> Scan29Async(IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var found = new List<EcuModule>();
            // Alleen fysieke diagnoseadressen; F1–FF zijn testers/functioneel.
            var targets = Enumerable.Range(0x00, 0xF1).Select(i => (byte)i).ToList();
            try
            {
                foreach (var cmd in new[] { "ATM0", "ATSP" + Protocol29, "ATH1", "ATAT0", "ATST19", "ATCP18", "ATCF18DAF100", "ATCM1FFFFF00" })
                    await elm.SendAsync(cmd, 1500);
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    byte t = targets[i];
                    progress?.Report((i, targets.Count, $"29-bit – adres {t:X2} ({found.Count} gevonden)"));
                    await elm.SendAsync($"ATSHDA{t:X2}F1", 1500);
                    await Task.Delay(20, ct);
                    string raw = await elm.SendAsync("3E00", 1500);
                    if (raw.Trim().Equals("TIMEOUT", StringComparison.OrdinalIgnoreCase)) raw = await elm.SendAsync("3E00", 1500);
                    if (raw.ToUpperInvariant().Contains("CAN ERROR"))
                    {
                        Notes.Add($"29-bit zoeken gestopt bij adres {t:X2}: de adapter meldt CAN ERROR.");
                        break;
                    }
                    foreach (var (src, payload) in Parse29(raw))
                    {
                        bool ok = payload.Length >= 1 && (payload[0] == 0x7E || (payload.Length >= 2 && payload[0] == 0x7F && payload[1] == 0x3E));
                        if (!ok || src != t || found.Any(f => f.Address == t)) continue;
                        found.Add(new EcuModule
                        {
                            Address = t, Can29 = true, RequestId = 0x18DA00F1 | (t << 8), ResponseId = 0x18DAF100 | t,
                            Name = Profile.Modules29.TryGetValue(t, out var n) ? n : "Onbekende module",
                        });
                    }
                }
                Notes.Add($"29-bit CAN doorzocht: {found.Count} module(s).");
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
            return found;
        }

        /// <summary>Antwoordregels met 29-bit kop ("18 DA F1 40 02 7E 00"): bronadres en single-frame-data.</summary>
        public static IEnumerable<(byte Source, byte[] Payload)> Parse29(string raw)
        {
            foreach (var line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 6 || !t[0].Equals("18", StringComparison.OrdinalIgnoreCase) || !t[1].Equals("DA", StringComparison.OrdinalIgnoreCase)
                    || !t[2].Equals("F1", StringComparison.OrdinalIgnoreCase)) continue;
                byte src, pci;
                try { src = Convert.ToByte(t[3], 16); pci = Convert.ToByte(t[4], 16); } catch { continue; }
                if ((pci & 0xF0) != 0) continue;
                var bytes = new List<byte>();
                for (int k = 5; k < t.Length && bytes.Count < (pci & 0x0F); k++)
                {
                    try { bytes.Add(Convert.ToByte(t[k], 16)); } catch { break; }
                }
                yield return (src, bytes.ToArray());
            }
        }

        private async Task SelectAsync(EcuModule m)
        {
            if (m.Can29)
            {
                foreach (var cmd in new[] { "ATM0", "ATSP" + Protocol29, "ATH0", "ATAT0", "ATSTC8", "ATCP18", $"ATSHDA{m.Address:X2}F1", $"ATCRA18DAF1{m.Address:X2}",
                                            $"ATFCSH18DA{m.Address:X2}F1", "ATFCSD300000", "ATFCSM1" })
                    await elm.SendAsync(cmd, 1500);
                return;
            }
            // Na een 29-bit-module terug naar het gewone protocol (ATTP slaat niets op in de adapter).
            if (Profile.Can29) await elm.SendAsync("ATTP" + elm.ProtocolNumber, 1500);
            // Vaste, ruime wachttijd (ATAT0 + ATST C8 = 800 ms, opnieuw na elk ontvangen frame): modules achter een
            // gateway (o.a. BMW K-CAN) zijn trager dan de motor, en sommige sturen eerst 'even geduld' (7F xx 78).
            // Met adaptieve timing (ingesteld op de snelle motorcomputer) kwam het antwoord dan net te laat.
            if (Profile.MsCan && elm.IsStn) await elm.SendAsync(m.Bus == "MS" ? StnMsCan : StnHsCan, 1500);
            var cmds = m.Extended
                ? new[] { "ATH0", "ATAT0", "ATSTC8", "ATSH6F1", $"ATCEA{m.Address:X2}", $"ATCRA{m.ResponseId:X3}", "ATFCSH6F1", $"ATFCSD{m.Address:X2}300000", "ATFCSM1" }
                : new[] { "ATH0", "ATAT0", "ATSTC8", $"ATSH{m.RequestId:X3}", $"ATCRA{m.ResponseId:X3}", $"ATFCSH{m.RequestId:X3}", "ATFCSD300000", "ATFCSM1" };
            foreach (var cmd in cmds) await elm.SendAsync(cmd, 1500);
        }

        /// <summary>Verzoek aan de geselecteerde module; bij BMW wordt een eventueel meegestuurd F1-adresbyte verwijderd.</summary>
        private async Task<ObdResponse> QueryAsync(EcuModule m, string request, int timeout)
        {
            var r = await elm.QueryAsync(request, timeout);
            if (m.Extended) r = r.WithoutLeadingByte(0xF1);
            // Alleen 'even geduld' (NRC 78) en geen echt antwoord binnen de wachttijd: één keer opnieuw vragen.
            if (r.Messages.Count > 0 && r.Messages.All(x => x.Length >= 3 && x[0] == 0x7F && x[2] == 0x78))
            {
                await Task.Delay(500);
                r = await elm.QueryAsync(request, timeout);
                if (m.Extended) r = r.WithoutLeadingByte(0xF1);
            }
            return r;
        }

        // ------------------------------------------------------------------
        //  Foutcodes lezen
        // ------------------------------------------------------------------
        public async Task ReadDtcsAsync(IEnumerable<EcuModule> modules, IProgress<(int Done, int Total, string Text)> progress, CancellationToken ct)
        {
            var list = modules.ToList();
            int readRecoveries = 0;
            try
            {
                bool tp20Ready = false;
                for (int i = 0; i < list.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report((i, list.Count, "Foutcodes lezen: " + list[i].Label));
                    if (list[i].Tp20)
                    {
                        var tp = new VwTp20(elm);
                        if (!tp20Ready) { await tp.PrepareAsync(); tp20Ready = true; }
                        await ReadTp20Async(tp, list[i]);
                        continue;
                    }
                    if (tp20Ready) { await elm.RestoreSessionAsync(); tp20Ready = false; }
                    await SelectAsync(list[i]);
                    await ReadOneAsync(list[i]);
                    if (list[i].SystemName == null && list[i].Error == null) list[i].SystemName = await ReadSystemNameAsync(list[i]);

                    // Adapter vastgelopen ('CAN ERROR')? Herstarten en deze module nog één keer lezen.
                    if ((list[i].Error ?? "").ToUpperInvariant().Contains("CAN ERROR") && readRecoveries < MaxRecoveries)
                    {
                        readRecoveries++;
                        progress?.Report((i, list.Count, $"Adapter liep vast – herstarten ({readRecoveries}/{MaxRecoveries})..."));
                        if (!await elm.ResetAdapterAsync()) break;
                        Recovered++;
                        string method = list[i].Method;
                        list[i].Method = null;           // methode opnieuw bepalen
                        await SelectAsync(list[i]);
                        await ReadOneAsync(list[i]);
                        if (list[i].Method == null) list[i].Method = method;
                    }
                }
                progress?.Report((list.Count, list.Count, "Gereed"));
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
        }

        /// <summary>Systeemnaam die de module zelf doorgeeft (UDS 22 F197), of "" als hij die niet kent.</summary>
        private async Task<string> ReadSystemNameAsync(EcuModule m)
        {
            try
            {
                var p = (await QueryAsync(m, "22F197", 1500)).FirstPayload(0x62, 0xF1, 0x97);
                if (p == null || p.Length == 0) return "";   // FirstPayload geeft de bytes ná 62 F1 97
                string s = new string(p.Where(b => b >= 0x20 && b < 0x7F).Select(b => (char)b).ToArray()).Trim();
                return s.Length >= 2 ? s : "";
            }
            catch (TimeoutException) { return ""; }
        }

        private async Task ReadOneAsync(EcuModule m)
        {
            m.Dtcs.Clear();
            m.Error = null;
            m.Read = true;
            if (m.NoDtcMemory) return;

            // 1) UDS: ReadDTCInformation, reportDTCByStatusMask
            if (m.Method == null || m.Method == "UDS")
            {
                var r = await QueryAsync(m, "1902FF", 6000);
                var p = r.FirstPayload(0x59, 0x02);
                if (p != null)
                {
                    m.Method = "UDS";
                    for (int i = 1; i + 3 < p.Length; i += 4)
                    {
                        byte st = p[i + 3];
                        if ((st & 0x8D) == 0) continue;               // geen actuele/bevestigde/wachtende storing
                        AddDtc(m, UdsCode(p[i], p[i + 1], p[i + 2]), UdsStatus(st), DescribeUds(p[i], p[i + 1], p[i + 2]));
                    }
                    return;
                }
                if (m.Method == "UDS") { m.Error = Why(r); return; }
            }

            // 2) KWP2000: readDTCByStatus
            if (m.Method == null || m.Method == "KWP")
            {
                // KWP2000 readDTCByStatus kent meerdere vormen; sommige ECU's (o.a. Suzuki) weigeren de ene vorm met
                // NRC 12 (formaat niet ondersteund) en accepteren een andere. Probeer dan de gangbare varianten.
                ObdResponse r = null;
                foreach (string req in new[] { Profile.KwpRead, "1800FF00", "1802FF00", "1800FFFF" }.Distinct())
                {
                    r = await QueryAsync(m, req, 6000);
                    if (r.FirstPayload(0x58) != null || !(r.NegativeCode is byte nrc && (nrc == 0x12 || nrc == 0x31))) break;
                }
                var p = r.FirstPayload(0x58);
                if (p != null)
                {
                    m.Method = "KWP";
                    for (int i = 1; i + 2 < p.Length; i += 3)
                    {
                        if ((p[i] | p[i + 1]) == 0) continue;
                        AddDtc(m, KwpCode(p[i], p[i + 1]), KwpStatus(p[i + 2]), DescribeKwp(p[i], p[i + 1]));
                    }
                    return;
                }
                if (m.Method == "KWP") { m.Error = Why(r); return; }
            }

            // 3) OBD mode 03/07 op het fysieke adres (o.a. Toyota/Lexus)
            bool any = false;
            foreach (var (mode, kind) in new[] { ("03", "opgeslagen"), ("07", "in afwachting") })
            {
                var r = await QueryAsync(m, mode, 6000);
                byte head = (byte)(Convert.ToByte(mode, 16) + 0x40);
                foreach (var p in r.Payloads(head))
                {
                    any = true;
                    int start = p.Length % 2 == 1 ? 1 : 0;
                    for (int i = start; i + 1 < p.Length; i += 2)
                    {
                        if ((p[i] | p[i + 1]) == 0) continue;
                        string code = DtcDatabase.Decode(p[i], p[i + 1]);
                        AddDtc(m, code, kind, Lookup(code) ?? DtcDatabase.Describe(code));
                    }
                }
                if (!any && mode == "03")
                {
                    // Alle leesdiensten geweigerd met "service niet ondersteund": de module heeft geen foutgeheugen.
                    if (r.NegativeCode == 0x11) { m.NoDtcMemory = true; m.Method = null; return; }
                    m.Error = "Leesmethode niet herkend (" + Why(r) + ")"; return;
                }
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

        // ------------------------------------------------------------------
        //  Wissen en module-info
        // ------------------------------------------------------------------
        public async Task<(bool Ok, string Message)> ClearDtcsAsync(EcuModule m)
        {
            if (m.Method == null) return (false, "Lees eerst de foutcodes van deze module.");
            if (m.Tp20) return await ClearTp20Async(m);
            try
            {
                await SelectAsync(m);
                switch (m.Method)
                {
                    case "UDS": return Result(await QueryAsync(m, Profile.UdsClear, 10000), 0x54);
                    case "KWP": return Result(await QueryAsync(m, Profile.KwpClear, 10000), 0x54);
                    default: return Result(await QueryAsync(m, "04", 10000), 0x44);
                }
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
        }

        private static (bool, string) Result(ObdResponse r, byte positive)
            => r.Payloads(positive).Any() ? (true, "Gewist.") : (false, "Geweigerd: " + Why(r));

        /// <summary>Leest identificatie: UDS-DID's uit het profiel, of KWP 1A 80.</summary>
        public async Task<List<(string Name, string Value)>> ReadInfoAsync(EcuModule m)
        {
            var result = new List<(string, string)>();
            if (m.Tp20) return await InfoTp20Async(m);
            try
            {
                await SelectAsync(m);
                if (m.Method != "KWP")
                {
                    foreach (var did in Profile.Dids)
                    {
                        var r = await QueryAsync(m, "22" + did.Did, 4000);
                        var p = r.FirstPayload(0x62, Convert.ToByte(did.Did.Substring(0, 2), 16), Convert.ToByte(did.Did.Substring(2, 2), 16));
                        if (p != null) result.Add(($"{did.Name} ({did.Did})", Format(p, did.Format)));
                    }
                }
                if (result.Count == 0)
                {
                    var r = await QueryAsync(m, "1A80", 4000);
                    var p = r.FirstPayload(0x5A, 0x80);
                    if (p != null)
                    {
                        string part = Profile.IsBmw ? BmwPartNumber(p) : null;
                        if (part != null) result.Add(("BMW-onderdeelnummer", part));
                        result.Add(("Identificatie (KWP 1A 80)", Format(p, "ascii") + "\r\n   HEX: " + BitConverter.ToString(p).Replace("-", " ")));
                    }
                }
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }
            return result;
        }

        /// <summary>
        /// BMW KWP-identificatie (1A 80): bytes 2–5 bevatten het onderdeelnummer als BCD, bv. 00 00 09 18 44 32 → 9 184 432.
        /// </summary>
        public static string BmwPartNumber(byte[] p)
        {
            if (p == null || p.Length < 6) return null;
            var sb = new StringBuilder();
            for (int i = 2; i < 6; i++)
            {
                int hi = p[i] >> 4, lo = p[i] & 0x0F;
                if (hi > 9 || lo > 9) return null;
                sb.Append(hi).Append(lo);
            }
            string s = sb.ToString().TrimStart('0');
            if (s.Length != 7) return null;
            return $"{s[0]} {s.Substring(1, 3)} {s.Substring(4)}";
        }

        private static string Format(byte[] p, string fmt)
        {
            if (fmt.Equals("hex", StringComparison.OrdinalIgnoreCase)) return BitConverter.ToString(p).Replace("-", " ");
            var sb = new StringBuilder();
            foreach (var b in p) if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
            string s = sb.ToString().Trim();
            return s.Length >= Math.Max(1, p.Length / 2) ? s : BitConverter.ToString(p).Replace("-", " ");
        }

        // ------------------------------------------------------------------
        //  Codes en teksten
        // ------------------------------------------------------------------
        private string UdsCode(byte a, byte b, byte c)
            => Profile.HexCodes ? $"{a:X2}{b:X2}{c:X2}" : $"{DtcDatabase.Decode(a, b)}-{c:X2}";

        private string KwpCode(byte a, byte b)
            => Profile.HexCodes ? $"{a:X2}{b:X2}" : DtcDatabase.Decode(a, b);

        private string Lookup(string code)
            => Profile.Codes.TryGetValue(code, out var t) ? t : null;

        private string DescribeUds(byte a, byte b, byte c)
        {
            string code = UdsCode(a, b, c);
            string own = Lookup(code) ?? (Profile.HexCodes ? Lookup($"{a:X2}{b:X2}") : null);
            if (own != null) return own;
            if (Profile.HexCodes) return "Fabrikantcode – omschrijving toevoegen in het profiel ('foutcodes')";
            string code5 = DtcDatabase.Decode(a, b);
            string d = Lookup(code5) ?? DtcDatabase.Describe(code5);
            string f = FailureType(c);
            return f == null ? d : $"{d} – {f}";
        }

        private string DescribeKwp(byte a, byte b)
        {
            string code = KwpCode(a, b);
            return Lookup(code) ?? (Profile.HexCodes ? "Fabrikantcode – omschrijving toevoegen in het profiel ('foutcodes')" : DtcDatabase.Describe(code));
        }

        private static string KwpStatus(byte st) => $"status {st:X2}";

        private static string UdsStatus(byte st)
        {
            var parts = new List<string>();
            if ((st & 0x08) != 0) parts.Add("bevestigd");
            if ((st & 0x04) != 0) parts.Add("in afwachting");
            if ((st & 0x01) != 0) parts.Add("nu actief");
            if ((st & 0x80) != 0) parts.Add("lampje aan");
            return parts.Count == 0 ? $"status {st:X2}" : string.Join(", ", parts);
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
    }
}
