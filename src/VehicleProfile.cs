using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace OBD2Scanner
{
    public sealed class ProfileDid
    {
        public string Did { get; set; }
        public string Name { get; set; }
        /// <summary>ascii of hex</summary>
        public string Format { get; set; } = "ascii";
    }

    /// <summary>
    /// Voertuigprofiel: hoe de modules van een merk bereikt worden, hoe ze heten, en eigen foutcodeteksten.
    /// Profielen staan als JSON-bestanden in de map 'profielen' (naast de .exe of in %APPDATA%\OBD2Scanner).
    /// </summary>
    public sealed class VehicleProfile
    {
        public string Name { get; set; }
        public string Description { get; set; } = "";
        /// <summary>"standaard" (11-bit ID per module) of "bmw" (gateway 6F1 + extended addressing).</summary>
        public string Addressing { get; set; } = "standaard";
        public int ScanFrom { get; set; } = 0x700;
        public int ScanTo { get; set; } = 0x7F7;
        public List<string> VinPrefixes { get; set; } = new List<string>();
        public Dictionary<int, string> Modules { get; set; } = new Dictionary<int, string>();
        /// <summary>"obd" (P/C/B/U-codes) of "hex" (fabrikantcodes als hex, bv. BMW 2A87).</summary>
        public string CodeFormat { get; set; } = "obd";
        public Dictionary<string, string> Codes { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string KwpRead { get; set; } = "1802FF00";
        public string KwpClear { get; set; } = "14FF00";
        public string UdsClear { get; set; } = "14FFFFFF";
        public List<ProfileDid> Dids { get; set; } = new List<ProfileDid>();
        public string SourceFile { get; set; }

        public bool IsBmw => Addressing.Equals("bmw", StringComparison.OrdinalIgnoreCase);
        /// <summary>VW TP 2.0 (VW/Audi/Seat/Skoda ±2004–2012): kanalen via CAN-ID 200, KWP2000 erbovenop.</summary>
        public bool IsTp20 => Addressing.Equals("vwtp20", StringComparison.OrdinalIgnoreCase);
        /// <summary>Ook de Ford MS-CAN doorzoeken (pinnen 3/11, 125 kbit/s; alleen met een STN-adapter zoals de OBDLink EX/MX+).</summary>
        public bool MsCan { get; set; }
        /// <summary>Ook 29-bit diagnoseadressen doorzoeken (18 DA xx F1), o.a. Fiat/Alfa/Jeep.</summary>
        public bool Can29 { get; set; }
        /// <summary>Namen voor 29-bit adressen (xx in 18 DA xx F1).</summary>
        public Dictionary<int, string> Modules29 { get; set; } = new Dictionary<int, string>();
        public bool HexCodes => CodeFormat.Equals("hex", StringComparison.OrdinalIgnoreCase);
        public override string ToString() => Lang.T(Name);

        public string ModuleName(int address)
            => Modules.TryGetValue(address, out var n) ? n : "Onbekende module";

        // ------------------------------------------------------------------
        //  Ingebouwde profielen
        // ------------------------------------------------------------------
        private static List<ProfileDid> StandardDids() => new List<ProfileDid>
        {
            new ProfileDid { Did = "F190", Name = "VIN" },
            new ProfileDid { Did = "F187", Name = "Onderdeelnummer" },
            new ProfileDid { Did = "F18C", Name = "Serienummer" },
            new ProfileDid { Did = "F191", Name = "Hardwarenummer" },
            new ProfileDid { Did = "F195", Name = "Softwareversie" },
            new ProfileDid { Did = "F197", Name = "Systeemnaam" },
        };

        public static List<VehicleProfile> BuiltIn() => new List<VehicleProfile>
        {
            new VehicleProfile
            {
                Name = "Generiek (CAN 11-bit)",
                Description = "Voor alle merken met CAN-diagnose. Doorzoekt 700–7F7. Modulenamen zijn een indicatie.",
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (ECM)", [0x7E1] = "Transmissie (TCM)", [0x7E2] = "Hybride / 3e aandrijfmodule",
                    [0x7B0] = "ABS / VSC (Toyota/Lexus)", [0x780] = "Airbag (Toyota/Lexus)", [0x7C0] = "Instrumentenpaneel (Toyota/Lexus)",
                    [0x710] = "Gateway (VW-groep)", [0x713] = "Remmen / ABS (VW-groep)", [0x714] = "Instrumentenpaneel (VW-groep)", [0x715] = "Airbag (VW-groep)",
                    [0x760] = "ABS (Ford)", [0x737] = "Airbag (Ford)", [0x720] = "Instrumentenpaneel (Ford)", [0x726] = "Carrosseriemodule (Ford)",
                    [0x7D1] = "ABS / ESP (Hyundai/Kia)", [0x7D2] = "Airbag (Hyundai/Kia)",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Toyota / Lexus (CAN, ±2006+)",
                Description = "Toyota en Lexus met CAN-diagnose. Oudere modellen (zoals de GS uit 2001): zie 'Oudere auto's'.",
                VinPrefixes = new List<string> { "JT", "SB1", "NMT", "VNK", "5TD", "4T1", "2T1" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (ECM)", [0x7E1] = "Transmissie (ECT)", [0x7E2] = "Hybride-systeem",
                    [0x7B0] = "ABS / VSC", [0x780] = "Airbag (SRS)", [0x7C0] = "Instrumentenpaneel", [0x7C4] = "Airco",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Mazda (CAN, ±2008+)",
                Description = "Mazda met CAN-diagnose. Mazda gebruikt grotendeels dezelfde adressen als Ford. Modulenamen zijn een indicatie; " +
                              "met 'Snel: alleen bekende adressen' worden alleen deze adressen gevraagd (rustiger voor goedkope adapters).",
                VinPrefixes = new List<string> { "JMZ", "JM1", "JM3", "JM7", "3MZ", "3MD", "3MV", "MM0", "MM7", "MM8", "1YV", "4F2", "4F4" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (PCM)", [0x7E1] = "Automaat (TCM)", [0x760] = "Remmen / stabiliteit (ABS/DSC)",
                    [0x737] = "Airbag (RCM)", [0x720] = "Instrumentenpaneel (IC)", [0x726] = "Carrosseriemodule (BCM)",
                    [0x730] = "Stuurbekrachtiging (EPS)", [0x733] = "Klimaatregeling (HVAC)",
                    // In de praktijk (Mazda 3, 2014) antwoorden ook deze; naam nog onbekend – geef ze zelf een naam.
                    [0x731] = "Onbekende module", [0x734] = "Onbekende module", [0x736] = "Onbekende module", [0x784] = "Onbekende module",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "BMW / Mini (D-CAN, ±2007–2017)",
                Description = "BMW E-serie vanaf 2007, F-serie en Mini R5x/F5x. Modules via gateway 6F1 met extended addressing. " +
                              "Vereist een adapter die ATCEA ondersteunt (OBDLink, vLinker).",
                Addressing = "bmw",
                ScanFrom = 0x00, ScanTo = 0xEF,
                VinPrefixes = new List<string> { "WBA", "WBS", "WBY", "WMW", "WMZ" },
                Modules = new Dictionary<int, string>
                {
                    [0x00] = "Junction box (JBE/JBBF)", [0x01] = "Airbag (ACSM/MRS)", [0x02] = "Stuurkolomschakelaar (SZL)",
                    [0x12] = "Motor (DME)", [0x13] = "Motor 2 (DME2)", [0x17] = "Brandstofpompregeling (EKPS)", [0x18] = "Automaat (EGS)",
                    [0x29] = "Remmen / stabiliteit (DSC)", [0x40] = "Toegang / start (CAS)", [0x56] = "Dakfunctiecentrum (FZD)",
                    [0x60] = "Instrumentenpaneel (KOMBI)", [0x63] = "Navigatie / radio (CIC/CCC)", [0x64] = "Parkeersensoren (PDC)",
                    [0x72] = "Voetruimtemodule / licht (FRM)", [0x78] = "Klimaatregeling (IHKA)",
                },
                CodeFormat = "hex",
                KwpRead = "1802FFFF",
                KwpClear = "14FFFF",
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Fiat / Alfa Romeo / Jeep (11- en 29-bit CAN)",
                Description = "Fiat, Alfa Romeo, Lancia, Jeep en Chrysler (FCA). Eerst de gewone 11-bit adressen, daarna de 29-bit diagnoseadressen " +
                              "(18 DA xx F1, ±40 s extra). Modulenamen zijn een indicatie; modules die hun eigen naam doorgeven tonen die erbij.",
                Can29 = true,
                VinPrefixes = new List<string> { "ZFA", "ZFB", "ZAR", "ZLA", "ZAC", "1C4", "1C6", "1J4", "1J8", "2C3", "3C4", "3C6" },
                Modules29 = new Dictionary<int, string>
                {
                    [0x10] = "Motor (ECM)", [0x18] = "Automaat (TCM)", [0x28] = "Remmen / stabiliteit (ABS/ESC)", [0x40] = "Carrosseriemodule (BCM/BSI)",
                    [0x58] = "Airbag (ORC)", [0x60] = "Instrumentenpaneel (IPC)",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Hyundai / Kia (CAN, ±2010+)",
                Description = "Hyundai en Kia met CAN-diagnose (UDS). Modulenamen zijn een indicatie; modules die hun eigen naam doorgeven tonen die erbij. " +
                              "Bij elektrische en hybride modellen antwoordt vaak ook het accumanagement (BMS).",
                VinPrefixes = new List<string> { "KMH", "KM8", "KNA", "KNC", "KND", "KNE", "TMA", "U5Y", "U6Y", "MAL", "NLH", "5NP", "5NM", "5XY" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (ECM)", [0x7E1] = "Automaat (TCM)", [0x7E4] = "Accumanagement (BMS, EV/hybride)",
                    [0x7D1] = "Remmen / stabiliteit (ABS/ESC)", [0x7D2] = "Airbag (SRS)", [0x7D4] = "Stuurbekrachtiging (MDPS)",
                    [0x7C6] = "Instrumentenpaneel", [0x7B3] = "Klimaatregeling",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Renault / Dacia (CAN, ±2008+)",
                Description = "Renault en Dacia met CAN-diagnose. Modules antwoorden meestal op adres + 20 (bijv. 745 → 765). Modulenamen zijn een indicatie; " +
                              "modules die hun eigen naam doorgeven tonen die erbij. Oudere modules die alleen Renault-eigen foutcodediensten kennen, worden mogelijk niet gelezen.",
                VinPrefixes = new List<string> { "VF1", "UU1", "X7L", "KNM" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (ECM)", [0x740] = "Remmen / stabiliteit (ABS/ESP)", [0x742] = "Stuurbekrachtiging (EPS)",
                    [0x743] = "Instrumentenpaneel", [0x744] = "Klimaatregeling", [0x745] = "Carrosseriemodule (UCH/BCM)", [0x752] = "Airbag",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "Ford (HS-CAN + MS-CAN, ±2005+)",
                Description = "Ford met CAN-diagnose. Eerst de gewone diagnose-CAN (motor, ABS, airbag, stuurbekrachtiging), daarna de MS-CAN op " +
                              "pinnen 3/11 (carrosserie, audio, airco, deuren). MS-CAN alleen met een OBDLink EX of MX+. Modulenamen zijn een indicatie; " +
                              "modules die hun eigen naam doorgeven tonen die erbij.",
                MsCan = true,
                VinPrefixes = new List<string> { "WF0", "WF1", "NM0", "1FA", "1FB", "1FC", "1FD", "1FM", "1FT", "1ZV", "2FA", "2FM", "2FT", "3FA", "3FM", "MAJ", "MNB", "SFA" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor (PCM)", [0x7E1] = "Automaat (TCM)", [0x760] = "Remmen / stabiliteit (ABS)", [0x737] = "Airbag (RCM)",
                    [0x730] = "Stuurbekrachtiging (PSCM)", [0x720] = "Instrumentenpaneel (IPC)", [0x726] = "Carrosseriemodule (BCM/GEM)",
                    [0x727] = "Audio (ACM)", [0x733] = "Klimaatregeling (HVAC)", [0x740] = "Deur bestuurder (DDM)", [0x741] = "Deur passagier (PDM)",
                    [0x7A7] = "Bedieningspaneel voorzijde (FCIM)", [0x7D0] = "SYNC / infotainment (APIM)",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "VW-groep (UDS, ±2012+)",
                Description = "VW, Audi, Seat, Skoda met UDS (MQB en nieuwer). Oudere modellen (±2004–2012): kies 'VW-groep (TP 2.0)'.",
                VinPrefixes = new List<string> { "WVW", "WV1", "WV2", "WAU", "WUA", "TMB", "VSS", "TRU" },
                Modules = new Dictionary<int, string>
                {
                    [0x7E0] = "Motor", [0x7E1] = "Transmissie", [0x710] = "Gateway", [0x713] = "Remmen / ABS",
                    [0x714] = "Instrumentenpaneel", [0x715] = "Airbag",
                },
                Dids = StandardDids(),
            },
            new VehicleProfile
            {
                Name = "VW-groep (TP 2.0, ±2004–2012) – experimenteel",
                Description = "VW, Audi, Seat, Skoda van ±2004–2012 (o.a. Golf 5/6, A3 8P, Passat B6, Octavia 2): de meeste modules via VW TP 2.0 met KWP2000. " +
                              "Elke module geeft zelf zijn naam. Experimenteel: nog niet op een echte auto getest. Werkt het beste met een OBDLink of vLinker.",
                Addressing = "vwtp20",
                ScanFrom = 0x01, ScanTo = 0x7F,
                Modules = new Dictionary<int, string> { [0x01] = "Motor" },
                CodeFormat = "vag",
                Dids = StandardDids(),
            },
        };

        // ------------------------------------------------------------------
        //  Laden / opslaan
        // ------------------------------------------------------------------
        public static string AppFolder => Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? ".", "profielen");
        public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner", "profielen");

        /// <summary>Ingebouwde profielen, overschreven/aangevuld door JSON-bestanden (zelfde naam = vervangen).</summary>
        public static List<VehicleProfile> LoadAll(Action<string> warn)
        {
            var list = BuiltIn();
            foreach (var dir in new[] { AppFolder, UserFolder }.Distinct())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
                {
                    try
                    {
                        var p = FromJson(File.ReadAllText(file, Encoding.UTF8));
                        p.SourceFile = file;
                        int i = list.FindIndex(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
                        if (i >= 0) list[i] = p; else list.Add(p);
                    }
                    catch (Exception ex) { warn?.Invoke($"Profiel {Path.GetFileName(file)} overgeslagen: {ex.Message}"); }
                }
            }
            ApplyUserNames(list, warn);
            return list;
        }

        // ------------------------------------------------------------------
        //  Eigen modulenamen (door de gebruiker gegeven, los van de profielen
        //  zodat nieuwe ingebouwde namen in een update gewoon doorkomen)
        // ------------------------------------------------------------------
        public static string UserNamesFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner", "modulenamen.txt");

        /// <summary>Eigen namen voor één profielnaam (bv. 'BMW DS2'), als adres → naam.</summary>
        public static Dictionary<int, string> LoadUserNames(string profile)
        {
            var d = new Dictionary<int, string>();
            try
            {
                if (!File.Exists(UserNamesFile)) return d;
                foreach (var line in File.ReadAllLines(UserNamesFile, Encoding.UTF8))
                {
                    var parts = line.Split('\t');
                    if (line.StartsWith("#") || parts.Length < 3 || !parts[0].Equals(profile, StringComparison.OrdinalIgnoreCase)) continue;
                    try { d[Convert.ToInt32(parts[1], 16)] = parts[2]; } catch { }
                }
            }
            catch { }
            return d;
        }

        private static void ApplyUserNames(List<VehicleProfile> list, Action<string> warn)
        {
            try
            {
                if (!File.Exists(UserNamesFile)) return;
                foreach (var line in File.ReadAllLines(UserNamesFile, Encoding.UTF8))
                {
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var parts = line.Split('\t');
                    if (parts.Length < 3) continue;
                    var p = list.FirstOrDefault(x => x.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
                    if (p == null) continue;
                    try { p.Modules[Convert.ToInt32(parts[1], 16)] = parts[2]; } catch { }
                }
            }
            catch (Exception ex) { warn?.Invoke("Eigen modulenamen niet gelezen: " + ex.Message); }
        }

        /// <summary>Slaat een eigen naam voor een module-adres op (leeg = eigen naam verwijderen).</summary>
        public static void SaveUserName(string profile, int address, string name)
        {
            var lines = File.Exists(UserNamesFile) ? File.ReadAllLines(UserNamesFile, Encoding.UTF8).ToList()
                : new List<string> { "# Eigen modulenamen: profiel <TAB> adres (hex) <TAB> naam" };
            string key = profile + "\t" + address.ToString(address <= 0xFF ? "X2" : "X3") + "\t";
            lines.RemoveAll(l =>
            {
                var p = l.Split('\t');
                if (p.Length < 2 || !p[0].Equals(profile, StringComparison.OrdinalIgnoreCase)) return false;
                try { return Convert.ToInt32(p[1], 16) == address; } catch { return false; }
            });
            if (!string.IsNullOrWhiteSpace(name)) lines.Add(key + name.Replace("\t", " ").Trim());
            Directory.CreateDirectory(Path.GetDirectoryName(UserNamesFile));
            File.WriteAllLines(UserNamesFile, lines, new UTF8Encoding(false));
        }

        /// <summary>Kiest het profiel op basis van het chassisnummer (langste passende VIN-begin).</summary>
        public static VehicleProfile ForVin(IEnumerable<VehicleProfile> profiles, string vin)
        {
            if (string.IsNullOrWhiteSpace(vin)) return null;
            vin = vin.Trim().ToUpperInvariant();
            // VW-groep van vóór ±2013 (PQ35/PQ46 e.d.): de meeste modules alleen via TP 2.0.
            if (VinDecoder.IsVagTp20Era(vin) && profiles.FirstOrDefault(p => p.IsTp20) is VehicleProfile tp20) return tp20;
            return profiles
                .SelectMany(p => p.VinPrefixes.Select(v => (p, v: v.ToUpperInvariant())))
                .Where(x => x.v.Length > 0 && vin.StartsWith(x.v))
                .OrderByDescending(x => x.v.Length)
                .Select(x => x.p)
                .FirstOrDefault();
        }

        /// <summary>Zorgt dat de profielenmap bestaat en de ingebouwde profielen er als voorbeeld in staan.</summary>
        public static string EnsureFolder()
        {
            string dir = AppFolder;
            try { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, ".test"), ""); File.Delete(Path.Combine(dir, ".test")); }
            catch { dir = UserFolder; Directory.CreateDirectory(dir); }

            foreach (var p in BuiltIn())
            {
                string file = Path.Combine(dir, SafeFileName(p.Name) + ".json");
                if (!File.Exists(file)) File.WriteAllText(file, p.ToJson(), new UTF8Encoding(false));
            }
            return dir;
        }

        private static string SafeFileName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-');
            return string.Join("-", sb.ToString().Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries));
        }

        public static VehicleProfile FromJson(string json)
        {
            var d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>
                    ?? throw new FormatException("geen JSON-object");
            string S(string key, string def) => d.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : def;
            int Hex(string s) => Convert.ToInt32(s.Trim().Replace("0x", "").Replace("0X", ""), 16);

            var p = new VehicleProfile
            {
                Name = S("naam", null) ?? throw new FormatException("'naam' ontbreekt"),
                Description = S("omschrijving", ""),
                Addressing = S("adressering", "standaard"),
                CodeFormat = S("codeWeergave", "obd"),
                KwpRead = S("kwpLezen", "1802FF00"),
                KwpClear = S("kwpWissen", "14FF00"),
                UdsClear = S("udsWissen", "14FFFFFF"),
            };
            p.ScanFrom = Hex(S("scanVan", p.IsBmw ? "00" : "700"));
            p.ScanTo = Hex(S("scanTot", p.IsBmw ? "EF" : "7F7"));
            p.Can29 = d.TryGetValue("can29", out var c29) && (c29 is bool cb ? cb : string.Equals(Convert.ToString(c29), "true", StringComparison.OrdinalIgnoreCase));
            if (d.TryGetValue("modules29", out var m29) && m29 is Dictionary<string, object> m29d)
                foreach (var kv in m29d) p.Modules29[Hex(kv.Key)] = Convert.ToString(kv.Value);
            p.MsCan = d.TryGetValue("msCan", out var msv) && (msv is bool mb ? mb : string.Equals(Convert.ToString(msv), "true", StringComparison.OrdinalIgnoreCase));
            if (d.TryGetValue("vinBegin", out var vins) && vins is object[] va)
                p.VinPrefixes = va.Select(x => Convert.ToString(x)).ToList();
            if (d.TryGetValue("modules", out var mods) && mods is Dictionary<string, object> md)
                foreach (var kv in md) p.Modules[Hex(kv.Key)] = Convert.ToString(kv.Value);
            if (d.TryGetValue("foutcodes", out var codes) && codes is Dictionary<string, object> cd)
                foreach (var kv in cd) p.Codes[kv.Key.Trim().ToUpperInvariant()] = Convert.ToString(kv.Value);
            if (d.TryGetValue("dids", out var dids) && dids is object[] da)
                foreach (var o in da.OfType<Dictionary<string, object>>())
                    p.Dids.Add(new ProfileDid
                    {
                        Did = Convert.ToString(o["did"]).Replace(" ", "").ToUpperInvariant(),
                        Name = o.TryGetValue("naam", out var n) ? Convert.ToString(n) : "",
                        Format = o.TryGetValue("formaat", out var f) ? Convert.ToString(f) : "ascii",
                    });
            return p;
        }

        public string ToJson()
        {
            string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            string hexFmt = IsBmw ? "X2" : "X3";
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"naam\": {Q(Name)},");
            sb.AppendLine($"  \"omschrijving\": {Q(Description)},");
            sb.AppendLine($"  \"adressering\": {Q(Addressing)},");
            sb.AppendLine($"  \"scanVan\": {Q(ScanFrom.ToString(hexFmt))},");
            sb.AppendLine($"  \"scanTot\": {Q(ScanTo.ToString(hexFmt))},");
            sb.AppendLine($"  \"msCan\": {(MsCan ? "true" : "false")},");
            sb.AppendLine($"  \"can29\": {(Can29 ? "true" : "false")},");
            sb.AppendLine("  \"modules29\": {" + string.Join(", ", Modules29.OrderBy(m => m.Key).Select(m => $"{Q(m.Key.ToString("X2"))}: {Q(m.Value)}")) + "},");
            sb.AppendLine($"  \"vinBegin\": [{string.Join(", ", VinPrefixes.Select(Q))}],");
            sb.AppendLine($"  \"codeWeergave\": {Q(CodeFormat)},");
            sb.AppendLine($"  \"kwpLezen\": {Q(KwpRead)},");
            sb.AppendLine($"  \"kwpWissen\": {Q(KwpClear)},");
            sb.AppendLine($"  \"udsWissen\": {Q(UdsClear)},");
            sb.AppendLine("  \"modules\": {");
            sb.AppendLine(string.Join(",\r\n", Modules.OrderBy(m => m.Key).Select(m => $"    {Q(m.Key.ToString(hexFmt))}: {Q(m.Value)}")));
            sb.AppendLine("  },");
            sb.AppendLine("  \"foutcodes\": {");
            sb.AppendLine(string.Join(",\r\n", Codes.OrderBy(c => c.Key).Select(c => $"    {Q(c.Key)}: {Q(c.Value)}")));
            sb.AppendLine("  },");
            sb.AppendLine("  \"dids\": [");
            sb.AppendLine(string.Join(",\r\n", Dids.Select(x => $"    {{ \"did\": {Q(x.Did)}, \"naam\": {Q(x.Name)}, \"formaat\": {Q(x.Format)} }}")));
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}

