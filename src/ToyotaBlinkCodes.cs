using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Knippercodes (TC–CG-methode) van Toyota/Lexus van ±1998–2005.
    /// Indicatief: codes kunnen per model/bouwjaar afwijken. Aan te vullen of te overschrijven
    /// met 'toyota_knippercodes.csv' naast de .exe (regels: SYSTEEM;CODE;omschrijving, systeem = ABS of SRS).
    /// </summary>
    public static class ToyotaBlinkCodes
    {
        public static readonly string[] Systems = { "ABS / VSC", "SRS (airbag)" };

        private static readonly Dictionary<string, Dictionary<int, string>> Tables = new Dictionary<string, Dictionary<int, string>>
        {
            ["ABS"] = new Dictionary<int, string>
            {
                [11] = "Onderbreking in circuit van ABS-magneetklepcircuitrelais",
                [12] = "Kortsluiting in circuit van ABS-magneetklepcircuitrelais",
                [13] = "Onderbreking in circuit van ABS-pompmotorrelais",
                [14] = "Kortsluiting in circuit van ABS-pompmotorrelais",
                [21] = "Onderbreking/kortsluiting magneetklep rechtsvoor",
                [22] = "Onderbreking/kortsluiting magneetklep linksvoor",
                [23] = "Onderbreking/kortsluiting magneetklep rechtsachter",
                [24] = "Onderbreking/kortsluiting magneetklep linksachter",
                [31] = "Wielsnelheidssensor rechtsvoor: signaalstoring",
                [32] = "Wielsnelheidssensor linksvoor: signaalstoring",
                [33] = "Wielsnelheidssensor rechtsachter: signaalstoring",
                [34] = "Wielsnelheidssensor linksachter: signaalstoring",
                [35] = "Onderbreking in circuit wielsnelheidssensor (linksvoor of rechtsachter)",
                [36] = "Onderbreking in circuit wielsnelheidssensor (rechtsvoor of linksachter)",
                [37] = "Sensorrotor (getande ring) defect of verkeerde bandenmaat",
                [41] = "Accuspanning te laag of te hoog (laadsysteem / accu controleren)",
                [43] = "Storing vertragingssensor (G-sensor)",
                [44] = "Storing circuit vertragingssensor (G-sensor)",
                [49] = "Onderbreking in remlichtschakelaarcircuit",
                [51] = "Pompmotor blokkeert of onderbreking in massa van de pompmotor",
            },
            ["SRS"] = new Dictionary<int, string>
            {
                [11] = "Kortsluiting naar massa in ontstekerscircuit (squib) of frontale airbagsensor",
                [12] = "Kortsluiting naar plus in ontstekerscircuit (squib) of frontale airbagsensor",
                [13] = "Kortsluiting in ontstekercircuit airbag bestuurder",
                [14] = "Onderbreking in ontstekercircuit airbag bestuurder (vaak klokveer/spiraalkabel in stuur)",
                [15] = "Onderbreking in circuit frontale airbagsensor",
                [22] = "Storing in circuit van het SRS-waarschuwingslampje",
                [24] = "Kortsluiting in ontstekercircuit airbag passagier",
                [25] = "Onderbreking in ontstekercircuit airbag passagier",
                [31] = "Storing in de airbag-regeleenheid (sensorunit)",
                [53] = "Kortsluiting in circuit gordelspanner bestuurder",
                [54] = "Onderbreking in circuit gordelspanner bestuurder",
                [55] = "Kortsluiting in circuit gordelspanner passagier",
                [56] = "Onderbreking in circuit gordelspanner passagier",
            }
        };

        public static string ExtraFile => Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? ".", "toyota_knippercodes.csv");
        private static bool extraLoaded;

        private static string Key(string system) => system.StartsWith("SRS", StringComparison.OrdinalIgnoreCase) ? "SRS" : "ABS";

        private static void LoadExtra()
        {
            if (extraLoaded) return;
            extraLoaded = true;
            try
            {
                if (!File.Exists(ExtraFile)) return;
                foreach (var line in File.ReadAllLines(ExtraFile, Encoding.UTF8))
                {
                    var p = line.Split(new[] { ';', '\t', '|' }, 3);
                    if (p.Length < 3 || !int.TryParse(p[1].Trim(), out int code)) continue;
                    Tables[Key(p[0].Trim())][code] = p[2].Trim();
                }
            }
            catch { /* ongeldig bestand negeren */ }
        }

        public static IEnumerable<(int Code, string Text)> All(string system)
        {
            LoadExtra();
            return Tables[Key(system)].OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value));
        }

        public static string Lookup(string system, int code)
        {
            LoadExtra();
            return Tables[Key(system)].TryGetValue(code, out var t) ? t : null;
        }
    }
}
