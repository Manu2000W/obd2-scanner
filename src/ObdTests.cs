using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    /// <summary>Eén testresultaat van een boorddiagnose-monitor (mode 05 of 06).</summary>
    public sealed class TestResult
    {
        public string Monitor { get; set; }
        public string Test { get; set; }
        public double Value { get; set; }
        public double? Min { get; set; }
        public double? Max { get; set; }
        public string Unit { get; set; } = "";
        public string Format { get; set; } = "0.###";
        public string Source { get; set; }
        /// <summary>De monitor heeft (nog) geen meting gedaan.</summary>
        public bool NoResult { get; set; }
        /// <summary>Waarde binnen de grenzen? null = geen meting of geen grenzen bekend.</summary>
        public bool? Passed => NoResult || Min == null && Max == null ? (bool?)null
            : (Min == null || Value >= Min.Value - 1e-9) && (Max == null || Value <= Max.Value + 1e-9);
    }

    /// <summary>
    /// Testresultaten van de boorddiagnose volgens SAE J1979 / ISO 15031-5:
    /// mode 06 (alle protocollen; CAN met eenheden, oudere protocollen met fabrikantschaal)
    /// en mode 05 (lambdasondetests, alleen niet-CAN).
    /// </summary>
    public static class ObdTests
    {
        // ---------- Mode 06 op CAN: monitor-ID's (OBDMID) ----------
        private static readonly string[] SensorNames =
            { "B1S1", "B1S2", "B1S3", "B1S4", "B2S1", "B2S2", "B2S3", "B2S4", "B3S1", "B3S2", "B3S3", "B3S4", "B4S1", "B4S2", "B4S3", "B4S4" };

        public static string MidName(int mid)
        {
            if (mid >= 0x01 && mid <= 0x10) return "O2-sensor " + SensorNames[mid - 0x01];
            if (mid >= 0x21 && mid <= 0x24) return $"Katalysator bank {mid - 0x20}";
            if (mid >= 0x31 && mid <= 0x34) return $"EGR bank {mid - 0x30}";
            if (mid >= 0x35 && mid <= 0x38) return $"VVT bank {mid - 0x34}";
            switch (mid)
            {
                case 0x39: return "EVAP (lek 0,150\")";
                case 0x3A: return "EVAP (lek 0,090\")";
                case 0x3B: return "EVAP (lek 0,040\")";
                case 0x3C: return "EVAP (lek 0,020\")";
                case 0x3D: return "EVAP spoelstroom";
                case 0xA1: return "Misfire algemeen";
                case 0xB0: return "Roetfilter (DPF) bank 1";
                case 0xB1: return "Roetfilter (DPF) bank 2";
                case 0x90: return "NOx-opslagkatalysator bank 1";
                case 0x91: return "NOx-opslagkatalysator bank 2";
                case 0x98: return "NOx-katalysator bank 1";
                case 0x99: return "NOx-katalysator bank 2";
            }
            if (mid >= 0x41 && mid <= 0x50) return "O2-sensorverwarming " + SensorNames[mid - 0x41];
            if (mid >= 0x61 && mid <= 0x64) return $"Verwarmde katalysator bank {mid - 0x60}";
            if (mid >= 0x71 && mid <= 0x74) return $"Secundaire lucht {mid - 0x70}";
            if (mid >= 0x81 && mid <= 0x84) return $"Brandstofsysteem bank {mid - 0x80}";
            if (mid >= 0x85 && mid <= 0x86) return $"Turbodruk bank {mid - 0x84}";
            if (mid >= 0xA2 && mid <= 0xAD) return $"Misfire cilinder {mid - 0xA1}";
            return $"Monitor {mid:X2}";
        }

        public static string TidName(int mid, int tid)
        {
            if (mid >= 0xA1 && mid <= 0xAD)
            {
                if (tid == 0x0B) return "Misfires gemiddeld (laatste 10 ritten)";
                if (tid == 0x0C) return "Misfires laatste/huidige rit";
            }
            switch (tid)
            {
                case 0x01: return "Drempelspanning rijk → arm";
                case 0x02: return "Drempelspanning arm → rijk";
                case 0x03: return "Lage spanning voor schakeltijd";
                case 0x04: return "Hoge spanning voor schakeltijd";
                case 0x05: return "Schakeltijd rijk → arm";
                case 0x06: return "Schakeltijd arm → rijk";
                case 0x07: return "Minimale sensorspanning";
                case 0x08: return "Maximale sensorspanning";
                case 0x09: return "Tijd tussen overgangen";
                case 0x0A: return "Sensorperiode";
            }
            return tid >= 0x80 ? $"Fabrikanttest {tid:X2}" : $"Test {tid:X2}";
        }

        // ---------- Mode 06 op CAN: eenheden en schaal (Unit and Scaling ID) ----------
        private struct Uas
        {
            public double Scale, Offset; public string Unit, Format;
            public Uas(double s, string u, string f, double o = 0) { Scale = s; Unit = u; Format = f; Offset = o; }
        }

        private static readonly Dictionary<int, Uas> UasTable = new Dictionary<int, Uas>
        {
            [0x01] = new Uas(1, "", "0"), [0x02] = new Uas(0.1, "", "0.0"), [0x03] = new Uas(0.01, "", "0.00"),
            [0x04] = new Uas(0.001, "", "0.000"), [0x05] = new Uas(0.0000305, "", "0.00000"), [0x06] = new Uas(0.000305, "", "0.0000"),
            [0x07] = new Uas(0.25, "rpm", "0"), [0x08] = new Uas(0.01, "km/h", "0.00"), [0x09] = new Uas(1, "km/h", "0"),
            [0x0A] = new Uas(0.000122, "V", "0.0000"), [0x0B] = new Uas(0.001, "V", "0.000"), [0x0C] = new Uas(0.01, "V", "0.00"),
            [0x0D] = new Uas(0.00390625, "mA", "0.000"), [0x0E] = new Uas(0.001, "A", "0.000"), [0x0F] = new Uas(0.01, "A", "0.00"),
            [0x10] = new Uas(1, "ms", "0"), [0x11] = new Uas(100, "ms", "0"), [0x12] = new Uas(1, "s", "0"),
            [0x13] = new Uas(1, "mΩ", "0"), [0x14] = new Uas(1, "Ω", "0"), [0x15] = new Uas(1, "kΩ", "0"),
            [0x16] = new Uas(0.1, "°C", "0.0", -40), [0x17] = new Uas(0.01, "kPa", "0.00"), [0x18] = new Uas(0.0117, "kPa", "0.00"),
            [0x19] = new Uas(0.079, "kPa", "0.0"), [0x1A] = new Uas(1, "kPa", "0"), [0x1B] = new Uas(10, "kPa", "0"),
            [0x1C] = new Uas(0.01, "°", "0.00"), [0x1D] = new Uas(0.5, "°", "0.0"), [0x1E] = new Uas(0.0000305, "λ", "0.0000"),
            [0x1F] = new Uas(0.05, "AFR", "0.00"), [0x20] = new Uas(0.0039062, "", "0.000"), [0x21] = new Uas(1, "mHz", "0"),
            [0x22] = new Uas(1, "Hz", "0"), [0x23] = new Uas(1, "kHz", "0"), [0x24] = new Uas(1, "×", "0"), [0x25] = new Uas(1, "km", "0"),
            [0x26] = new Uas(0.1, "mV/ms", "0.0"), [0x27] = new Uas(0.01, "g/s", "0.00"), [0x28] = new Uas(1, "g/s", "0"),
            [0x29] = new Uas(0.25, "Pa/s", "0.00"), [0x2A] = new Uas(0.001, "kg/h", "0.000"), [0x2B] = new Uas(1, "×", "0"),
            [0x2C] = new Uas(0.01, "g/cil", "0.00"), [0x2D] = new Uas(0.01, "mg/slag", "0.00"), [0x2E] = new Uas(1, "", "0"),
            [0x2F] = new Uas(0.01, "%", "0.00"), [0x30] = new Uas(0.001526, "%", "0.000"), [0x31] = new Uas(0.001, "L", "0.000"),
            [0x33] = new Uas(0.00024414, "λ", "0.0000"), [0x34] = new Uas(1, "min", "0"), [0x35] = new Uas(10, "ms", "0"),
            [0x36] = new Uas(0.01, "g", "0.00"), [0x37] = new Uas(0.1, "g", "0.0"), [0x38] = new Uas(1, "g", "0"),
            [0x39] = new Uas(0.01, "%", "0.00", -327.68), [0x3A] = new Uas(0.001, "g", "0.000"), [0x3B] = new Uas(0.0001, "g", "0.0000"),
            [0x3D] = new Uas(0.01, "mA", "0.00"), [0x3F] = new Uas(0.01, "L", "0.00"), [0x40] = new Uas(1, "ppm", "0"),
            // Met teken (signed)
            [0x81] = new Uas(1, "", "0"), [0x82] = new Uas(0.1, "", "0.0"), [0x83] = new Uas(0.01, "", "0.00"),
            [0x84] = new Uas(0.001, "", "0.000"), [0x85] = new Uas(0.0000305, "", "0.00000"), [0x86] = new Uas(0.000305, "", "0.0000"),
            [0x8A] = new Uas(0.000122, "V", "0.0000"), [0x8B] = new Uas(0.001, "V", "0.000"), [0x8C] = new Uas(0.01, "V", "0.00"),
            [0x8D] = new Uas(0.00390625, "mA", "0.000"), [0x8E] = new Uas(0.001, "A", "0.000"), [0x90] = new Uas(1, "ms", "0"),
            [0x96] = new Uas(0.1, "°C", "0.0"), [0x9C] = new Uas(0.01, "°", "0.00"), [0x9D] = new Uas(0.5, "°", "0.0"),
            [0xA8] = new Uas(1, "g/s", "0"), [0xA9] = new Uas(0.25, "Pa/s", "0.00"), [0xAD] = new Uas(0.01, "mg/slag", "0.00"),
            [0xAF] = new Uas(0.01, "%", "0.00"), [0xB0] = new Uas(0.003052, "%", "0.000"), [0xB1] = new Uas(2, "mV/s", "0"),
            [0xFC] = new Uas(0.01, "kPa", "0.00"), [0xFD] = new Uas(0.001, "kPa", "0.000"), [0xFE] = new Uas(0.25, "Pa", "0.00"),
        };

        private static double Scale(int uas, int raw, out string unit, out string fmt)
        {
            if (uas >= 0x80) raw = (short)raw;
            if (UasTable.TryGetValue(uas, out var u)) { unit = u.Unit; fmt = u.Format; return raw * u.Scale + u.Offset; }
            unit = $"(schaal {uas:X2})"; fmt = "0";
            return raw;
        }

        // ---------- Ondersteunde ID's (bitmaskers 00, 20, 40, ...) ----------
        private static async Task<SortedSet<int>> SupportedAsync(Elm327 elm, Func<int, string> request, byte responseMode)
        {
            var set = new SortedSet<int>();
            for (int b = 0; b <= 0xE0; b += 0x20)
            {
                var r = await elm.QueryAsync(request(b), 6000);
                bool any = false;
                foreach (var p in r.Payloads(responseMode, (byte)b))
                {
                    if (p.Length < 4) continue;
                    any = true;
                    var m = p.Skip(p.Length - 4).ToArray();   // oudere protocollen hebben soms een extra byte vooraan
                    uint mask = (uint)(m[0] << 24 | m[1] << 16 | m[2] << 8 | m[3]);
                    for (int i = 0; i < 32; i++) if ((mask & (1u << (31 - i))) != 0) set.Add(b + i + 1);
                }
                if (!any || !set.Contains(b + 0x20)) break;
            }
            set.RemoveWhere(x => x % 0x20 == 0);
            return set;
        }

        // ---------- Mode 06 ----------
        public static async Task<List<TestResult>> ReadMode06Async(Elm327 elm, Action<string> progress)
        {
            var list = new List<TestResult>();
            var ids = await SupportedAsync(elm, b => $"06{b:X2}", 0x46);
            int n = 0;
            foreach (int id in ids)
            {
                progress?.Invoke($"Mode 06: {++n}/{ids.Count}");
                var r = await elm.QueryAsync($"06{id:X2}", 6000);
                if (elm.IsCan) ParseCan06(r, list);
                else ParseLegacy06(id, r, list);
            }
            return list;
        }

        /// <summary>CAN: na 0x46 volgen records van 9 bytes: MID TID UASID waarde(2) min(2) max(2).</summary>
        public static void ParseCan06(ObdResponse r, List<TestResult> list)
        {
            foreach (var m in r.Messages.Where(x => x.Length > 1 && x[0] == 0x46))
            {
                for (int i = 1; i + 9 <= m.Length; i += 9)
                {
                    int mid = m[i], tid = m[i + 1], uas = m[i + 2];
                    double v = Scale(uas, m[i + 3] << 8 | m[i + 4], out string unit, out string fmt);
                    double mn = Scale(uas, m[i + 5] << 8 | m[i + 6], out _, out _);
                    double mx = Scale(uas, m[i + 7] << 8 | m[i + 8], out _, out _);
                    // Volgens J1979 meldt een monitor die nog niet gedraaid heeft alles als 0.
                    bool none = m[i + 3] == 0 && m[i + 4] == 0 && m[i + 5] == 0 && m[i + 6] == 0 && m[i + 7] == 0 && m[i + 8] == 0;
                    list.Add(new TestResult { Monitor = MidName(mid), Test = TidName(mid, tid), Value = v, Min = mn, Max = mx, Unit = unit, Format = fmt, Source = $"06 {mid:X2}/{tid:X2}", NoResult = none });
                }
            }
        }

        /// <summary>Oudere protocollen: 46 TID CID waarde(2) grens(2). CID bit 7 = 1: grens is een minimum.</summary>
        public static void ParseLegacy06(int tid, ObdResponse r, List<TestResult> list)
        {
            foreach (var p in r.Payloads(0x46, (byte)tid))
            {
                if (p.Length < 5) continue;
                int cid = p[0];
                int value = p[1] << 8 | p[2], limit = p[3] << 8 | p[4];
                bool isMin = (cid & 0x80) != 0;
                list.Add(new TestResult
                {
                    Monitor = $"Component {cid & 0x7F:X2}",
                    Test = $"Test {tid:X2} (fabrikantschaal)",
                    Value = value,
                    Min = isMin ? limit : (double?)null,
                    Max = isMin ? (double?)null : limit,
                    Unit = "ruw", Format = "0",
                    Source = $"06 {tid:X2}",
                    NoResult = value == 0xFFFF   // o.a. Toyota: FFFF = test nog niet uitgevoerd

                });
            }
        }

        // ---------- Mode 05 (alleen niet-CAN) ----------
        private static readonly (string Name, double Scale, string Unit, string Fmt)[] Mode5 =
        {
            ("Drempelspanning rijk → arm", 0.005, "V", "0.000"),
            ("Drempelspanning arm → rijk", 0.005, "V", "0.000"),
            ("Lage spanning voor schakeltijd", 0.005, "V", "0.000"),
            ("Hoge spanning voor schakeltijd", 0.005, "V", "0.000"),
            ("Schakeltijd rijk → arm", 0.004, "s", "0.000"),
            ("Schakeltijd arm → rijk", 0.004, "s", "0.000"),
            ("Minimale sensorspanning", 0.005, "V", "0.000"),
            ("Maximale sensorspanning", 0.005, "V", "0.000"),
            ("Tijd tussen overgangen", 0.04, "s", "0.00"),
            ("Sensorperiode", 0.04, "s", "0.00"),
        };

        /// <param name="sensorsPresent">Inhoud van PID 13 (bit 0 = B1S1 … bit 7 = B2S4), of null.</param>
        public static async Task<List<TestResult>> ReadMode05Async(Elm327 elm, byte? sensorsPresent, Action<string> progress)
        {
            var list = new List<TestResult>();
            if (elm.IsCan) return list;
            var tids = await SupportedAsync(elm, b => $"05{b:X2}", 0x45);
            tids.RemoveWhere(t => t > 0x0A);   // fabrikanttests: schaal onbekend
            if (tids.Count == 0) return list;

            var sensors = Enumerable.Range(0, 8).Where(i => sensorsPresent == null ? i == 0 || i == 1 : (sensorsPresent.Value & (1 << i)) != 0).ToList();
            int n = 0, total = tids.Count * sensors.Count;
            foreach (int s in sensors)
                foreach (int tid in tids)
                {
                    progress?.Invoke($"Mode 05: {++n}/{total}");
                    var r = await elm.QueryAsync($"05{tid:X2}{s + 1:X2}", 6000);
                    var p = r.FirstPayload(0x45, (byte)tid, (byte)(s + 1));
                    if (p == null || p.Length < 1) continue;
                    var d = Mode5[tid - 1];
                    list.Add(new TestResult
                    {
                        Monitor = "O2-sensor " + SensorNames[s],
                        Test = d.Name,
                        Value = p[0] * d.Scale,
                        Min = p.Length >= 3 ? p[1] * d.Scale : (double?)null,
                        Max = p.Length >= 3 ? p[2] * d.Scale : (double?)null,
                        Unit = d.Unit, Format = d.Fmt,
                        Source = $"05 {tid:X2}/{s + 1:X2}"
                    });
                }
            return list;
        }
    }
}
