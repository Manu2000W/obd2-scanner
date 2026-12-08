using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Omschrijvingen van generieke foutcodes (SAE J2012 / ISO 15031-6).
    /// Aanvullen of overschrijven kan met een bestand 'foutcodes.csv' naast de .exe
    /// (regels in de vorm: P1234;Omschrijving).
    /// </summary>
    public static class DtcDatabase
    {
        private static readonly Dictionary<string, string> Codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string ExtraFile => Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? ".", "foutcodes.csv");
        public static int ExtraLoaded { get; private set; }

        static DtcDatabase()
        {
            foreach (var line in BuiltIn.Split('\n'))
            {
                int i = line.IndexOf('|');
                if (i == 5) Codes[line.Substring(0, 5)] = line.Substring(6).Trim();
            }
            Generate();
            LoadExtra();
        }

        private static void Generate()
        {
            for (int n = 1; n <= 12; n++)
            {
                Codes[$"P03{n:00}"] = $"Misfire (overslaan) gedetecteerd cilinder {n}";
                Codes[$"P02{n:00}"] = $"Injector circuit storing / open – cilinder {n}";
                Codes[$"P03{50 + n:00}"] = $"Bobine (ontstekingsspoel) {n} primair/secundair circuit storing";

                int lo = 261 + 3 * (n - 1);
                Codes[$"P0{lo:000}"] = $"Injector cilinder {n} circuit laag";
                Codes[$"P0{lo + 1:000}"] = $"Injector cilinder {n} circuit hoog";
                Codes[$"P0{lo + 2:000}"] = $"Cilinder {n} bijdrage/balans storing";
            }
            for (int n = 1; n <= 8; n++) Codes[$"P067{n}"] = $"Gloeibougie cilinder {n} circuit storing";

            var o2 = new (int Base, string Pos)[] { (130, "B1S1"), (136, "B1S2"), (142, "B1S3"), (150, "B2S1"), (156, "B2S2"), (162, "B2S3") };
            string[] kinds = { "circuit storing", "lage spanning", "hoge spanning", "trage reactie", "geen activiteit", "verwarming circuit storing" };
            foreach (var s in o2)
                for (int k = 0; k < kinds.Length; k++)
                    Codes[$"P0{s.Base + k:000}"] = $"O2-sensor {s.Pos}: {kinds[k]}";

            for (int g = 1; g <= 5; g++) Codes[$"P073{g}"] = $"Versnelling {g}: onjuiste overbrengingsverhouding";
            Codes["P0736"] = "Achteruitversnelling: onjuiste overbrengingsverhouding";
        }

        private static void LoadExtra()
        {
            try
            {
                if (!File.Exists(ExtraFile)) return;
                foreach (var line in File.ReadAllLines(ExtraFile, Encoding.UTF8))
                {
                    var parts = line.Split(new[] { ';', ',', '\t' }, 2);
                    if (parts.Length == 2 && parts[0].Trim().Length == 5)
                    {
                        Codes[parts[0].Trim().ToUpperInvariant()] = parts[1].Trim().Trim('"');
                        ExtraLoaded++;
                    }
                }
            }
            catch { /* negeer foutief bestand */ }
        }

        public static string Decode(byte a, byte b)
        {
            char sys = "PCBU"[a >> 6];
            return $"{sys}{(a >> 4) & 3}{a & 0xF:X}{b >> 4:X}{b & 0xF:X}";
        }

        public static bool IsManufacturerSpecific(string code)
        {
            char s = char.ToUpperInvariant(code[0]);
            char d = code[1];
            if (s == 'P') return d == '1' || (d == '3' && string.CompareOrdinal(code.Substring(1, 2), "34") < 0);
            return d == '1' || d == '2';
        }

        public static string SystemName(string code)
        {
            switch (char.ToUpperInvariant(code[0]))
            {
                case 'P': return "Aandrijving";
                case 'C': return "Chassis";
                case 'B': return "Carrosserie";
                case 'U': return "Netwerk";
                default: return "";
            }
        }

        public static string Describe(string code)
        {
            if (Codes.TryGetValue(code, out var d)) return d;
            string group = Group(code);
            if (IsManufacturerSpecific(code))
                return $"Fabrikantspecifieke code{(group != null ? " – " + group : "")} (zie werkplaatsinformatie van het merk)";
            return group != null ? $"{group} (geen omschrijving in database)" : "Onbekende code (geen omschrijving in database)";
        }

        private static string Group(string code)
        {
            if (char.ToUpperInvariant(code[0]) != 'P') return null;
            switch (char.ToUpperInvariant(code[2]))
            {
                case '0': return "Brandstof/lucht-meting en emissie-hulpregeling";
                case '1': return "Brandstof- en luchtmeting";
                case '2': return "Brandstof- en luchtmeting (injectorcircuit)";
                case '3': return "Ontstekingssysteem of misfire";
                case '4': return "Hulp-emissieregeling";
                case '5': return "Snelheid, stationair en ingangssignalen";
                case '6': return "Regelmodule en uitgangssignalen";
                case '7': case '8': case '9': return "Transmissie";
                case 'A': case 'B': case 'C': return "Hybride aandrijving";
                default: return null;
            }
        }

        private const string BuiltIn = @"
P0010|Nokkenasverstelling (A) actuator circuit bank 1
P0011|Nokkenasstand (A) te ver vervroegd / systeemprestatie bank 1
P0012|Nokkenasstand (A) te ver verlaat bank 1
P0013|Nokkenasverstelling (B) actuator circuit bank 1
P0014|Nokkenasstand (B) te ver vervroegd / systeemprestatie bank 1
P0015|Nokkenasstand (B) te ver verlaat bank 1
P0016|Correlatie krukas/nokkenas positie bank 1 sensor A
P0017|Correlatie krukas/nokkenas positie bank 1 sensor B
P0018|Correlatie krukas/nokkenas positie bank 2 sensor A
P0019|Correlatie krukas/nokkenas positie bank 2 sensor B
P0020|Nokkenasverstelling (A) actuator circuit bank 2
P0021|Nokkenasstand (A) te ver vervroegd bank 2
P0022|Nokkenasstand (A) te ver verlaat bank 2
P0030|O2-sensor verwarming regelcircuit B1S1
P0031|O2-sensor verwarming circuit laag B1S1
P0032|O2-sensor verwarming circuit hoog B1S1
P0036|O2-sensor verwarming regelcircuit B1S2
P0037|O2-sensor verwarming circuit laag B1S2
P0038|O2-sensor verwarming circuit hoog B1S2
P0040|O2-sensorsignalen verwisseld bank 1 sensor 1 / bank 2 sensor 1
P0050|O2-sensor verwarming regelcircuit B2S1
P0051|O2-sensor verwarming circuit laag B2S1
P0052|O2-sensor verwarming circuit hoog B2S1
P0056|O2-sensor verwarming regelcircuit B2S2
P0057|O2-sensor verwarming circuit laag B2S2
P0058|O2-sensor verwarming circuit hoog B2S2
P0068|Correlatie MAP/MAF met gasklepstand
P0069|Correlatie MAP met barometrische druk
P0070|Omgevingstemperatuursensor circuit
P0087|Brandstofrail-/systeemdruk te laag
P0088|Brandstofrail-/systeemdruk te hoog
P0089|Brandstofdrukregelaar 1 prestatie
P0090|Brandstofdrukregelaar 1 regelcircuit
P0093|Brandstoflek gedetecteerd (groot)
P0097|Inlaatluchttemperatuursensor 2 circuit laag
P0098|Inlaatluchttemperatuursensor 2 circuit hoog
P0100|Luchtmassameter (MAF) circuit storing
P0101|Luchtmassameter (MAF) bereik/prestatie
P0102|Luchtmassameter (MAF) circuit laag
P0103|Luchtmassameter (MAF) circuit hoog
P0104|Luchtmassameter (MAF) circuit intermitterend
P0105|MAP/barometrische druk circuit storing
P0106|MAP/barometrische druk bereik/prestatie
P0107|MAP/barometrische druk circuit laag
P0108|MAP/barometrische druk circuit hoog
P0110|Inlaatluchttemperatuursensor circuit storing
P0111|Inlaatluchttemperatuursensor bereik/prestatie
P0112|Inlaatluchttemperatuursensor circuit laag
P0113|Inlaatluchttemperatuursensor circuit hoog
P0115|Koelvloeistoftemperatuursensor circuit storing
P0116|Koelvloeistoftemperatuursensor bereik/prestatie
P0117|Koelvloeistoftemperatuursensor circuit laag
P0118|Koelvloeistoftemperatuursensor circuit hoog
P0119|Koelvloeistoftemperatuursensor intermitterend
P0120|Gasklep-/pedaalpositiesensor A circuit storing
P0121|Gasklep-/pedaalpositiesensor A bereik/prestatie
P0122|Gasklep-/pedaalpositiesensor A circuit laag
P0123|Gasklep-/pedaalpositiesensor A circuit hoog
P0125|Koelvloeistoftemperatuur onvoldoende voor closed-loop regeling
P0128|Thermostaat: koelvloeistoftemperatuur onder regeltemperatuur
P0170|Brandstoftrim storing bank 1
P0171|Mengsel te arm bank 1
P0172|Mengsel te rijk bank 1
P0173|Brandstoftrim storing bank 2
P0174|Mengsel te arm bank 2
P0175|Mengsel te rijk bank 2
P0180|Brandstoftemperatuursensor A circuit
P0190|Brandstofraildruksensor circuit storing
P0191|Brandstofraildruksensor bereik/prestatie
P0192|Brandstofraildruksensor circuit laag
P0193|Brandstofraildruksensor circuit hoog
P0200|Injector circuit storing
P0217|Motor oververhit
P0219|Motor overtoeren
P0220|Gasklep-/pedaalpositiesensor B circuit storing
P0221|Gasklep-/pedaalpositiesensor B bereik/prestatie
P0222|Gasklep-/pedaalpositiesensor B circuit laag
P0223|Gasklep-/pedaalpositiesensor B circuit hoog
P0230|Brandstofpomp primair circuit storing
P0234|Turbo/compressor overboost
P0235|Turbodruksensor A circuit storing
P0236|Turbodruksensor A bereik/prestatie
P0237|Turbodruksensor A circuit laag
P0238|Turbodruksensor A circuit hoog
P0243|Turbo wastegate solenoïde A storing
P0245|Turbo wastegate solenoïde A laag
P0246|Turbo wastegate solenoïde A hoog
P0299|Turbo/compressor te weinig druk (underboost)
P0300|Willekeurige/meerdere cilinders misfire gedetecteerd
P0313|Misfire gedetecteerd bij lage brandstofstand
P0314|Misfire enkele cilinder (niet gespecificeerd)
P0320|Toerentalsignaal ontsteking/verdeler circuit
P0325|Klopsensor 1 circuit storing (bank 1)
P0326|Klopsensor 1 bereik/prestatie
P0327|Klopsensor 1 circuit laag
P0328|Klopsensor 1 circuit hoog
P0330|Klopsensor 2 circuit storing (bank 2)
P0332|Klopsensor 2 circuit laag
P0333|Klopsensor 2 circuit hoog
P0335|Krukaspositiesensor A circuit storing
P0336|Krukaspositiesensor A bereik/prestatie
P0337|Krukaspositiesensor A circuit laag
P0338|Krukaspositiesensor A circuit hoog
P0339|Krukaspositiesensor A intermitterend
P0340|Nokkenaspositiesensor A circuit storing (bank 1)
P0341|Nokkenaspositiesensor A bereik/prestatie (bank 1)
P0342|Nokkenaspositiesensor A circuit laag (bank 1)
P0343|Nokkenaspositiesensor A circuit hoog (bank 1)
P0344|Nokkenaspositiesensor A intermitterend (bank 1)
P0345|Nokkenaspositiesensor A circuit storing (bank 2)
P0380|Gloeibougie/verwarming circuit A storing
P0381|Gloeibougie-indicatielamp circuit
P0400|Uitlaatgasrecirculatie (EGR) doorstroming storing
P0401|EGR doorstroming onvoldoende
P0402|EGR doorstroming te groot
P0403|EGR regelcircuit storing
P0404|EGR regelcircuit bereik/prestatie
P0405|EGR sensor A circuit laag
P0406|EGR sensor A circuit hoog
P0410|Secundaire luchtinjectie systeem storing
P0411|Secundaire luchtinjectie onjuiste doorstroming
P0420|Katalysator rendement onder drempel bank 1
P0421|Opwarmkatalysator rendement onder drempel bank 1
P0430|Katalysator rendement onder drempel bank 2
P0440|Dampopvangsysteem (EVAP) storing
P0441|EVAP onjuiste spoelstroom
P0442|EVAP klein lek gedetecteerd
P0443|EVAP spoelklep regelcircuit
P0446|EVAP ontluchtingsregeling circuit
P0449|EVAP ontluchtingsklep/solenoïde circuit
P0451|EVAP druksensor bereik/prestatie
P0452|EVAP druksensor laag
P0453|EVAP druksensor hoog
P0455|EVAP groot lek gedetecteerd
P0456|EVAP zeer klein lek gedetecteerd
P0457|EVAP lek gedetecteerd (tankdop los of afwezig)
P0460|Brandstofniveausensor circuit storing
P0461|Brandstofniveausensor bereik/prestatie
P0462|Brandstofniveausensor circuit laag
P0463|Brandstofniveausensor circuit hoog
P0470|Uitlaatgasdruksensor storing
P0480|Koelventilator 1 regelcircuit
P0481|Koelventilator 2 regelcircuit
P0496|EVAP hoge spoelstroom
P0500|Voertuigsnelheidssensor A storing
P0501|Voertuigsnelheidssensor A bereik/prestatie
P0505|Stationair regelsysteem storing
P0506|Stationair toerental lager dan verwacht
P0507|Stationair toerental hoger dan verwacht
P0520|Oliedruksensor/-schakelaar circuit
P0521|Oliedruksensor bereik/prestatie
P0522|Oliedruksensor circuit laag
P0523|Oliedruksensor circuit hoog
P0530|Airco koudemiddeldruksensor circuit
P0560|Systeemspanning storing
P0562|Systeemspanning te laag
P0563|Systeemspanning te hoog
P0571|Remlichtschakelaar A circuit
P0600|Seriële communicatieverbinding storing
P0601|Interne regelmodule: geheugen checksumfout
P0602|Regelmodule: programmeerfout
P0603|Interne regelmodule: KAM-geheugenfout
P0604|Interne regelmodule: RAM-fout
P0605|Interne regelmodule: ROM-fout
P0606|Regelmodule: processorfout
P0607|Regelmodule prestatie
P0620|Dynamo (generator) regelcircuit
P0627|Brandstofpomp regelcircuit open
P0630|VIN niet geprogrammeerd of onjuist (ECM/PCM)
P0641|Sensor-referentiespanning A circuit open
P0650|Storingslamp (MIL) regelcircuit
P0651|Sensor-referentiespanning B circuit open
P0670|Gloeibougiemodule regelcircuit
P0685|Hoofdrelais (ECM/PCM-voeding) regelcircuit open
P0700|Transmissieregelsysteem storing (lees de codes van de transmissiemodule)
P0705|Keuzehendelstandsensor (PRNDL) circuit
P0710|Transmissievloeistoftemperatuursensor circuit
P0715|Ingaand toerental / turbinesensor circuit
P0720|Uitgaand toerentalsensor circuit
P0730|Onjuiste overbrengingsverhouding
P0740|Koppelomvormer lock-up koppeling circuit
P0741|Koppelomvormer lock-up koppeling prestatie / blijft open
P0750|Schakelsolenoïde A storing
P0755|Schakelsolenoïde B storing
P0760|Schakelsolenoïde C storing
P0765|Schakelsolenoïde D storing
P0770|Schakelsolenoïde E storing
P0780|Schakelstoring
P0841|Transmissievloeistofdruksensor bereik/prestatie
P0850|Park/neutraalschakelaar ingangscircuit
P2002|Roetfilter (DPF) rendement onder drempel bank 1
P2004|Inlaatspruitstuk wervelkleppen vast open bank 1
P2008|Inlaatspruitstuk wervelkleppen regelcircuit open bank 1
P2015|Inlaatspruitstuk wervelklep positiesensor bereik/prestatie bank 1
P2096|Na-kat brandstoftrim te arm bank 1
P2097|Na-kat brandstoftrim te rijk bank 1
P2100|Gasklepactuator motor circuit open
P2101|Gasklepactuator motor bereik/prestatie
P2110|Gasklepactuator: geforceerde toerentalbegrenzing (noodloop)
P2111|Gasklepactuator vast open
P2112|Gasklepactuator vast dicht
P2119|Gasklephuis bereik/prestatie
P2122|Gaspedaalsensor D circuit laag
P2123|Gaspedaalsensor D circuit hoog
P2127|Gaspedaalsensor E circuit laag
P2128|Gaspedaalsensor E circuit hoog
P2135|Gasklep-/pedaalsensor A/B spanningscorrelatie
P2138|Gaspedaalsensor D/E spanningscorrelatie
P2177|Mengsel te arm buiten stationair bank 1
P2178|Mengsel te rijk buiten stationair bank 1
P2187|Mengsel te arm bij stationair bank 1
P2188|Mengsel te rijk bij stationair bank 1
P2195|O2-sensor signaal blijft arm B1S1
P2196|O2-sensor signaal blijft rijk B1S1
P20EE|SCR NOx-katalysator rendement onder drempel bank 1
P2263|Turbo/compressor drukregeling prestatie
P2279|Inlaatluchtsysteem lek (valse lucht)
P242F|Roetfilter (DPF) beperking – asophoping
P2452|Roetfilter (DPF) druksensor A circuit
P2453|Roetfilter (DPF) druksensor A bereik/prestatie
P2458|Roetfilter (DPF) regeneratieduur
P2463|Roetfilter (DPF) beperking – roetophoping
P2563|Turbodruk regelpositiesensor bereik/prestatie
U0001|Hoge snelheid CAN-communicatiebus storing
U0073|Regelmodule communicatiebus A uit (bus off)
U0100|Communicatie verloren met motorregeling (ECM/PCM)
U0101|Communicatie verloren met transmissieregeling (TCM)
U0121|Communicatie verloren met ABS-module
U0140|Communicatie verloren met carrosseriemodule (BCM)
U0151|Communicatie verloren met airbagmodule
U0155|Communicatie verloren met instrumentenpaneel
U0401|Ongeldige gegevens ontvangen van ECM/PCM
";
    }
}
