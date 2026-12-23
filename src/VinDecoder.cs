using System;
using System.Collections.Generic;
using System.Linq;

namespace OBD2Scanner
{
    public sealed class VinInfo
    {
        public string Vin { get; set; }
        public bool Valid { get; set; }
        public string Error { get; set; }
        public string Manufacturer { get; set; }
        public string Country { get; set; }
        public string ModelYear { get; set; }
        public string Model { get; set; }
        public string CheckDigit { get; set; }

        public string Summary
        {
            get
            {
                if (!Valid) return Error;
                var parts = new List<string>();
                parts.Add((Manufacturer ?? "Onbekend merk") + (Model != null ? " " + Model : ""));
                if (ModelYear != null) parts.Add("modeljaar " + ModelYear);
                if (Country != null) parts.Add("fabrikantcode uit " + Country);
                if (CheckDigit != null) parts.Add(CheckDigit);
                return string.Join("  –  ", parts);
            }
        }
    }

    /// <summary>
    /// Offline VIN-decoder (ISO 3779): merk (WMI), land, modeljaar (10e teken) en – bij de VW-groep – het model.
    /// Het precieze model staat in het fabrikantspecifieke deel en is zonder database meestal niet te bepalen.
    /// </summary>
    public static class VinDecoder
    {
        private static readonly Dictionary<string, string> Wmi = new Dictionary<string, string>
        {
            // Duitsland
            ["WAU"] = "Audi", ["WA1"] = "Audi", ["WUA"] = "Audi (quattro GmbH)", ["TRU"] = "Audi",
            ["WBA"] = "BMW", ["WBS"] = "BMW M", ["WBY"] = "BMW i", ["5UX"] = "BMW", ["WMW"] = "Mini", ["WMZ"] = "Mini",
            ["WDB"] = "Mercedes-Benz", ["WDD"] = "Mercedes-Benz", ["WDC"] = "Mercedes-Benz", ["WDF"] = "Mercedes-Benz",
            ["W1K"] = "Mercedes-Benz", ["W1N"] = "Mercedes-Benz", ["W1V"] = "Mercedes-Benz", ["WME"] = "smart",
            ["WP0"] = "Porsche", ["WP1"] = "Porsche",
            ["WVW"] = "Volkswagen", ["WV1"] = "Volkswagen Bedrijfswagens", ["WV2"] = "Volkswagen Bedrijfswagens", ["WVG"] = "Volkswagen",
            ["WF0"] = "Ford (Duitsland)", ["W0L"] = "Opel", ["W0V"] = "Opel",
            // Frankrijk / Spanje / Italië / VK / Zweden / Tsjechië / Roemenië
            ["VF1"] = "Renault", ["VF3"] = "Peugeot", ["VF7"] = "Citroën", ["VR3"] = "Peugeot", ["VR7"] = "Citroën", ["VR1"] = "DS",
            ["VNK"] = "Toyota (Frankrijk)", ["UU1"] = "Dacia",
            ["VSS"] = "Seat", ["VS6"] = "Ford (Spanje)", ["VSK"] = "Nissan (Spanje)",
            ["ZFA"] = "Fiat", ["ZAR"] = "Alfa Romeo", ["ZLA"] = "Lancia", ["ZFF"] = "Ferrari", ["ZHW"] = "Lamborghini", ["ZAM"] = "Maserati",
            ["SAL"] = "Land Rover", ["SAJ"] = "Jaguar", ["SCC"] = "Lotus", ["SCF"] = "Aston Martin", ["SB1"] = "Toyota (VK)",
            ["SHH"] = "Honda (VK)", ["SJN"] = "Nissan (VK)",
            ["YV1"] = "Volvo", ["YV4"] = "Volvo", ["YS3"] = "Saab",
            ["TMB"] = "Škoda", ["TMA"] = "Hyundai (Tsjechië)", ["U5Y"] = "Kia (Slowakije)", ["NMT"] = "Toyota (Turkije)",
            // Azië
            ["JTD"] = "Toyota", ["JTE"] = "Toyota", ["JTN"] = "Toyota", ["JTM"] = "Toyota", ["JTH"] = "Lexus", ["JTJ"] = "Lexus",
            ["JHM"] = "Honda", ["JMZ"] = "Mazda", ["JM1"] = "Mazda", ["JMB"] = "Mitsubishi", ["JN1"] = "Nissan", ["JF1"] = "Subaru",
            ["JSA"] = "Suzuki", ["JS2"] = "Suzuki", ["KMH"] = "Hyundai", ["KNA"] = "Kia", ["KNE"] = "Kia",
            // Noord-Amerika / overig
            ["1FA"] = "Ford", ["1FM"] = "Ford", ["1G1"] = "Chevrolet", ["1HG"] = "Honda (VS)", ["2T1"] = "Toyota (Canada)",
            ["4T1"] = "Toyota (VS)", ["5YJ"] = "Tesla", ["LRW"] = "Tesla (China)", ["XP7"] = "Tesla (Duitsland)",
        };

        /// <summary>VW-groep: positie 7–8 is de modelcode.</summary>
        private static readonly Dictionary<string, string> VagModels = new Dictionary<string, string>
        {
            ["1J"] = "Golf IV / Bora", ["1K"] = "Golf V / Jetta", ["5K"] = "Golf VI", ["AU"] = "Golf VII", ["5G"] = "Golf VII", ["CD"] = "Golf 8",
            ["3C"] = "Passat (B6/B7)", ["3G"] = "Passat (B8)", ["6R"] = "Polo V", ["AW"] = "Polo VI", ["5N"] = "Tiguan I", ["AD"] = "Tiguan II",
            ["7L"] = "Touareg I", ["7P"] = "Touareg II", ["1T"] = "Touran", ["7N"] = "Sharan II", ["13"] = "Scirocco III",
            ["1Z"] = "Octavia II", ["5E"] = "Octavia III", ["NX"] = "Octavia IV", ["3T"] = "Superb II", ["3V"] = "Superb III",
            ["5J"] = "Fabia II", ["NJ"] = "Fabia III", ["1P"] = "Leon II", ["5F"] = "Leon III", ["6J"] = "Ibiza IV",
            ["8P"] = "A3 (8P)", ["8V"] = "A3 (8V)", ["8J"] = "TT (8J)", ["8E"] = "A4 (B6/B7)", ["8K"] = "A4 (B8)", ["8W"] = "A4 (B9)",
            ["4F"] = "A6 (C6)", ["4G"] = "A6 (C7)", ["8U"] = "Q3", ["8R"] = "Q5", ["4L"] = "Q7", ["4M"] = "Q7 II",
        };

        private const string YearChars = "ABCDEFGHJKLMNPRSTVWXY123456789";   // 1980..2009, daarna herhaald vanaf 2010

        public static VinInfo Decode(string vin)
        {
            vin = (vin ?? "").Trim().Replace(" ", "").ToUpperInvariant();
            var info = new VinInfo { Vin = vin };
            if (vin.Length != 17) { info.Error = $"Geen geldig VIN (17 tekens verwacht, {vin.Length} gevonden)."; return info; }
            if (vin.Any(c => !char.IsLetterOrDigit(c) || c == 'I' || c == 'O' || c == 'Q'))
            { info.Error = "Geen geldig VIN (bevat ongeldige tekens; I, O en Q komen niet voor)."; return info; }
            info.Valid = true;

            string wmi = vin.Substring(0, 3);
            info.Manufacturer = Wmi.TryGetValue(wmi, out var m) ? m
                              : vin.StartsWith("JT") ? "Toyota / Lexus"
                              : null;
            info.Country = Country(vin.Substring(0, 2));

            // Modeljaar (positie 10): alleen verplicht in Noord-Amerika (VIN begint met 1–5). Buiten Noord-Amerika
            // gebruiken de meeste merken die positie voor iets anders (bv. Mazda 'JMZ…1…' is geen 2001, BMW en Toyota
            // zetten er vaak een 0); alleen de VW-groep vult hem ook in Europa betrouwbaar in. Anders liever geen jaar
            // dan een verkeerd jaar.
            bool northAmerica = "12345".IndexOf(vin[0]) >= 0;
            bool vagEurope = new[] { "WVW", "WV1", "WV2", "WVG", "WAU", "WUA", "WA1", "TMB", "VSS", "TRU" }.Contains(wmi);
            int yi = northAmerica || vagEurope ? YearChars.IndexOf(vin[9]) : -1;
            if (yi >= 0)
            {
                int y = 1980 + yi;
                int maxYear = DateTime.Now.Year + 1;
                while (y + 30 <= maxYear) y += 30;
                info.ModelYear = y.ToString();
            }

            // Model (alleen VW-groep met bekende code)
            if (info.Manufacturer != null && new[] { "Volkswagen", "Audi", "Škoda", "Seat" }.Any(b => info.Manufacturer.StartsWith(b)))
                if (VagModels.TryGetValue(vin.Substring(6, 2), out var model)) info.Model = model;

            // Controlecijfer: alleen verplicht in Noord-Amerika
            if ("12345".IndexOf(vin[0]) >= 0)
                info.CheckDigit = CheckDigitOk(vin) ? "controlecijfer klopt" : "controlecijfer klopt NIET";
            return info;
        }

        /// <summary>VW-groep-modellen op platforms met VW TP 2.0-diagnose (PQ25/PQ35/PQ46 e.d., ±2004–2012).</summary>
        private static readonly HashSet<string> Tp20Models = new HashSet<string>
        {
            "8P", "8J", "1K", "5K", "5M", "1T", "3C", "1Z", "5J", "1P", "5P", "1F", "3T", "13", "2K", "7H", "7E", "5N", "7N", "6R", "6J", "5L", "1Q", "5C",
        };

        /// <summary>
        /// True voor een VW/Audi/Seat/Skoda uit ±2004–2012 waarvan de meeste modules alleen via VW TP 2.0 bereikbaar zijn
        /// (modelcode op positie 7–8, modeljaar op positie 10 t/m 2012).
        /// </summary>
        public static bool IsVagTp20Era(string vin)
        {
            vin = (vin ?? "").Trim().ToUpperInvariant();
            if (vin.Length != 17) return false;
            if (!new[] { "WVW", "WV1", "WV2", "WVG", "WAU", "WUA", "TMB", "VSS", "TRU" }.Contains(vin.Substring(0, 3))) return false;
            if (!Tp20Models.Contains(vin.Substring(6, 2))) return false;
            int yi = YearChars.IndexOf(vin[9]);
            if (yi < 0) return false;
            int y = 1980 + yi, maxYear = DateTime.Now.Year + 1;
            while (y + 30 <= maxYear) y += 30;
            return y >= 2003 && y <= 2012;
        }

        /// <summary>
        /// Het jaar dat oudere versies van de app (t/m 2.3.0) uit positie 10 haalden, ongeacht het land.
        /// Gebruikt om automatisch ingevulde, onbetrouwbare bouwjaren in 'Mijn auto's' op te ruimen.
        /// </summary>
        public static string LegacyYear(string vin)
        {
            vin = (vin ?? "").Trim().ToUpperInvariant();
            if (vin.Length != 17) return null;
            int yi = YearChars.IndexOf(vin[9]);
            if (yi < 0) return null;
            int y = 1980 + yi, maxYear = DateTime.Now.Year + 1;
            while (y + 30 <= maxYear) y += 30;
            return y.ToString();
        }

        public static bool CheckDigitOk(string vin)
        {
            int[] values = { 1, 2, 3, 4, 5, 6, 7, 8, 1, 2, 3, 4, 5, 7, 9, 2, 3, 4, 5, 6, 7, 8, 9 }; // A..Z zonder I,O,Q
            int[] weights = { 8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2 };
            const string letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
            int sum = 0;
            for (int i = 0; i < 17; i++)
            {
                char c = vin[i];
                int v = char.IsDigit(c) ? c - '0' : values[letters.IndexOf(c)];
                sum += v * weights[i];
            }
            int r = sum % 11;
            char expected = r == 10 ? 'X' : (char)('0' + r);
            return vin[8] == expected;
        }

        private static string Country(string p)
        {
            char a = p[0], b = p[1];
            switch (a)
            {
                case 'W': return "Duitsland";
                case 'J': return "Japan";
                case 'K': return b >= 'L' && b <= 'R' ? "Zuid-Korea" : null;
                case 'L': return "China";
                case 'Y': return b >= 'S' && b <= 'W' ? "Zweden" : b >= 'A' && b <= 'E' ? "België" : b >= 'F' && b <= 'K' ? "Finland" : null;
                case 'Z': return b >= 'A' && b <= 'R' ? "Italië" : null;
                case 'S': return b >= 'A' && b <= 'M' ? "Verenigd Koninkrijk" : null;
                case 'V': return b >= 'F' && b <= 'R' ? "Frankrijk" : b >= 'S' && b <= 'W' ? "Spanje" : null;
                case 'T': return b >= 'J' && b <= 'P' ? "Tsjechië" : b >= 'R' && b <= 'V' ? "Hongarije" : null;
                case 'U': return b >= 'U' && b <= 'Z' ? "Roemenië" : b >= '5' && b <= '7' ? "Slowakije" : null;
                case 'N': return b >= 'L' && b <= 'R' ? "Turkije" : null;
                case 'X': return b >= 'S' && b <= 'W' ? "Rusland" : b >= 'L' && b <= 'R' ? "Nederland" : null;
                case '1': case '4': case '5': return "Verenigde Staten";
                case '2': return "Canada";
                case '3': return "Mexico";
                default: return null;
            }
        }
    }
}


