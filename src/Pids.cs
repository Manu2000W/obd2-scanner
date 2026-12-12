using System;
using System.Collections.Generic;
using System.Linq;

namespace OBD2Scanner
{
    /// <summary>Definitie van een live-data parameter (SAE J1979 mode 01).</summary>
    public sealed class PidDef
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public int Bytes { get; set; }
        public Func<byte[], double> Calc { get; set; }
        public string Format { get; set; } = "0.##";
        /// <summary>Voor statusparameters: tekst i.p.v. een getal (geen grafiek, geen min/max).</summary>
        public Func<byte[], string> Text { get; set; }
        public bool IsText => Text != null;

        public string Display => $"{Pid:X2}  {Name}";
        public override string ToString() => Display;

        public bool TryDecode(byte[] data, out double value)
        {
            value = 0;
            if (data == null || data.Length < Bytes) return false;
            try { value = Calc(data); return true; } catch { return false; }
        }
    }

    public static class Pids
    {
        private static double A(byte[] d) => d[0];
        private static double B(byte[] d) => d[1];
        private static double AB(byte[] d) => d[0] * 256 + d[1];
        private static double CD(byte[] d) => d[2] * 256 + d[3];
        private static double Pct(byte[] d) => d[0] * 100.0 / 255;
        private static double Temp(byte[] d) => d[0] - 40;
        private static double Trim(byte[] d) => (d[0] - 128) * 100.0 / 128;

        private static PidDef P(int pid, string name, string unit, int bytes, Func<byte[], double> f, string fmt = "0.##")
            => new PidDef { Pid = pid, Name = name, Unit = unit, Bytes = bytes, Calc = f, Format = fmt };

        public static readonly List<PidDef> All = Build();

        public static readonly Dictionary<int, PidDef> ByPid = All.ToDictionary(p => p.Pid);

        private static List<PidDef> Build()
        {
            var l = new List<PidDef>
            {
                P(0x04, "Berekende motorbelasting", "%", 1, Pct, "0.0"),
                P(0x05, "Koelvloeistoftemperatuur", "°C", 1, Temp, "0"),
                P(0x06, "Korte termijn brandstoftrim bank 1", "%", 1, Trim, "0.0"),
                P(0x07, "Lange termijn brandstoftrim bank 1", "%", 1, Trim, "0.0"),
                P(0x08, "Korte termijn brandstoftrim bank 2", "%", 1, Trim, "0.0"),
                P(0x09, "Lange termijn brandstoftrim bank 2", "%", 1, Trim, "0.0"),
                P(0x0A, "Brandstofdruk", "kPa", 1, d => A(d) * 3, "0"),
                P(0x0B, "Inlaatspruitstukdruk (MAP)", "kPa", 1, A, "0"),
                P(0x0C, "Motortoerental", "rpm", 2, d => AB(d) / 4, "0"),
                P(0x0D, "Voertuigsnelheid", "km/h", 1, A, "0"),
                P(0x0E, "Ontstekingstijdstip (vervroeging)", "° v. BDP", 1, d => A(d) / 2 - 64, "0.0"),
                P(0x0F, "Inlaatluchttemperatuur", "°C", 1, Temp, "0"),
                P(0x10, "Luchtmassa (MAF)", "g/s", 2, d => AB(d) / 100, "0.00"),
                P(0x11, "Gasklepstand", "%", 1, Pct, "0.0"),
                P(0x1F, "Looptijd sinds motorstart", "s", 2, AB, "0"),
                P(0x21, "Afstand gereden met MIL aan", "km", 2, AB, "0"),
                P(0x22, "Brandstofraildruk (t.o.v. vacuüm)", "kPa", 2, d => AB(d) * 0.079, "0.0"),
                P(0x23, "Brandstofraildruk (diesel/direct)", "kPa", 2, d => AB(d) * 10, "0"),
                P(0x2C, "Gevraagde EGR", "%", 1, Pct, "0.0"),
                P(0x2D, "EGR-afwijking", "%", 1, Trim, "0.0"),
                P(0x2E, "Gevraagde verdampingsspoeling (EVAP)", "%", 1, Pct, "0.0"),
                P(0x2F, "Brandstofniveau", "%", 1, Pct, "0.0"),
                P(0x30, "Opwarmcycli sinds wissen codes", "", 1, A, "0"),
                P(0x31, "Afstand sinds wissen codes", "km", 2, AB, "0"),
                P(0x32, "EVAP dampdruk", "Pa", 2, d => ((short)(d[0] << 8 | d[1])) / 4.0, "0.0"),
                P(0x33, "Barometrische druk", "kPa", 1, A, "0"),
                P(0x3C, "Katalysatortemperatuur B1S1", "°C", 2, d => AB(d) / 10 - 40, "0"),
                P(0x3D, "Katalysatortemperatuur B2S1", "°C", 2, d => AB(d) / 10 - 40, "0"),
                P(0x3E, "Katalysatortemperatuur B1S2", "°C", 2, d => AB(d) / 10 - 40, "0"),
                P(0x3F, "Katalysatortemperatuur B2S2", "°C", 2, d => AB(d) / 10 - 40, "0"),
                P(0x42, "Spanning regelmodule", "V", 2, d => AB(d) / 1000, "0.00"),
                P(0x43, "Absolute belasting", "%", 2, d => AB(d) * 100 / 255, "0.0"),
                P(0x44, "Gevraagde lambda", "λ", 2, d => AB(d) * 2 / 65536, "0.000"),
                P(0x45, "Relatieve gasklepstand", "%", 1, Pct, "0.0"),
                P(0x46, "Omgevingstemperatuur", "°C", 1, Temp, "0"),
                P(0x47, "Absolute gasklepstand B", "%", 1, Pct, "0.0"),
                P(0x48, "Absolute gasklepstand C", "%", 1, Pct, "0.0"),
                P(0x49, "Gaspedaalstand D", "%", 1, Pct, "0.0"),
                P(0x4A, "Gaspedaalstand E", "%", 1, Pct, "0.0"),
                P(0x4B, "Gaspedaalstand F", "%", 1, Pct, "0.0"),
                P(0x4C, "Gevraagde gasklepactuator", "%", 1, Pct, "0.0"),
                P(0x4D, "Tijd met MIL aan", "min", 2, AB, "0"),
                P(0x4E, "Tijd sinds wissen codes", "min", 2, AB, "0"),
                P(0x52, "Ethanolpercentage", "%", 1, Pct, "0.0"),
                P(0x53, "Absolute EVAP dampdruk", "kPa", 2, d => AB(d) / 200, "0.00"),
                P(0x59, "Brandstofraildruk (absoluut)", "kPa", 2, d => AB(d) * 10, "0"),
                P(0x5A, "Relatieve gaspedaalstand", "%", 1, Pct, "0.0"),
                P(0x5B, "Hybride accu resterende levensduur", "%", 1, Pct, "0.0"),
                P(0x5C, "Motorolietemperatuur", "°C", 1, Temp, "0"),
                P(0x5D, "Inspuittijdstip", "°", 2, d => AB(d) / 128 - 210, "0.00"),
                P(0x5E, "Brandstofverbruik", "L/h", 2, d => AB(d) / 20, "0.00"),
                P(0x61, "Gevraagd koppel (bestuurder)", "%", 1, d => A(d) - 125, "0"),
                P(0x62, "Werkelijk motorkoppel", "%", 1, d => A(d) - 125, "0"),
                P(0x63, "Referentiekoppel motor", "Nm", 2, AB, "0"),
                P(0xA6, "Kilometerstand", "km", 4, d => ((uint)d[0] << 24 | (uint)d[1] << 16 | (uint)d[2] << 8 | d[3]) / 10.0, "0.0"),
            };

            string[] o2 = { "B1S1", "B1S2", "B1S3", "B1S4", "B2S1", "B2S2", "B2S3", "B2S4" };
            l.Add(new PidDef { Pid = 0x03, Name = "Brandstofsysteemstatus", Unit = "", Bytes = 1, Calc = A, Text = FuelSystem });
            l.Add(new PidDef { Pid = 0x12, Name = "Secundaire lucht status", Unit = "", Bytes = 1, Calc = A, Text = SecondaryAir });
            l.Add(new PidDef
            {
                Pid = 0x13, Name = "Aanwezige O2-sensoren", Unit = "", Bytes = 1, Calc = A,
                Text = d => { var s = Enumerable.Range(0, 8).Where(i => (d[0] & (1 << i)) != 0).Select(i => o2[i]).ToList(); return s.Count == 0 ? "geen" : string.Join(", ", s); }
            });
            for (int i = 0; i < 8; i++)
            {
                l.Add(P(0x14 + i, $"O2-sensor {o2[i]} spanning", "V", 2, d => A(d) / 200, "0.000"));
                l.Add(P(0x24 + i, $"Breedband O2-sensor {i + 1} lambda (spanningstype)", "λ", 4, d => AB(d) * 2 / 65536, "0.000"));
                l.Add(P(0x34 + i, $"Breedband O2-sensor {i + 1} lambda (stroomtype)", "λ", 4, d => AB(d) * 2 / 65536, "0.000"));
            }
            return l.OrderBy(p => p.Pid).ToList();
        }

        public static string FuelSystemState(int v)
        {
            switch (v)
            {
                case 0: return "–";
                case 1: return "Open (motor koud)";
                case 2: return "Gesloten (lambda actief)";
                case 4: return "Open (vollast/uitrollen)";
                case 8: return "Open (storing)";
                case 16: return "Gesloten (fout terugkoppeling)";
                default: return $"Onbekend ({v:X2})";
            }
        }

        private static string FuelSystem(byte[] d)
        {
            string s = FuelSystemState(d[0]);
            if (d.Length >= 2 && d[1] != 0) s += "  |  2: " + FuelSystemState(d[1]);
            return s;
        }

        private static string SecondaryAir(byte[] d)
        {
            switch (d[0])
            {
                case 1: return "Vóór de katalysator";
                case 2: return "Na de katalysator";
                case 4: return "Buitenlucht of uit";
                case 8: return "Pomp aan voor diagnose";
                default: return $"Onbekend ({d[0]:X2})";
            }
        }
    }

    /// <summary>Readiness / keuringsgereedheid (mode 01 PID 01).</summary>
    public sealed class MonitorStatus
    {
        public bool Mil { get; private set; }
        public int DtcCount { get; private set; }
        public bool Diesel { get; private set; }
        public List<(string Name, bool Supported, bool Complete)> Monitors { get; } = new List<(string, bool, bool)>();

        public static MonitorStatus Parse(byte[] d)
        {
            if (d == null || d.Length < 4) return null;
            var s = new MonitorStatus
            {
                Mil = (d[0] & 0x80) != 0,
                DtcCount = d[0] & 0x7F,
                Diesel = (d[1] & 0x08) != 0
            };
            s.Monitors.Add(("Misfire (overslaan)", (d[1] & 0x01) != 0, (d[1] & 0x10) == 0));
            s.Monitors.Add(("Brandstofsysteem", (d[1] & 0x02) != 0, (d[1] & 0x20) == 0));
            s.Monitors.Add(("Overige componenten", (d[1] & 0x04) != 0, (d[1] & 0x40) == 0));

            string[] names = s.Diesel
                ? new[] { "NMHC-katalysator", "NOx/SCR-nabehandeling", null, "Turbodruksysteem", null, "Uitlaatgassensor", "Roetfilter (DPF)", "EGR / VVT-systeem" }
                : new[] { "Katalysator", "Verwarmde katalysator", "Dampopvang (EVAP)", "Secundaire lucht", "Airco-koudemiddel", "O2-sensor", "O2-sensorverwarming", "EGR / VVT-systeem" };
            for (int i = 0; i < 8; i++)
            {
                if (names[i] == null) continue;
                s.Monitors.Add((names[i], (d[2] & (1 << i)) != 0, (d[3] & (1 << i)) == 0));
            }
            return s;
        }
    }
}
