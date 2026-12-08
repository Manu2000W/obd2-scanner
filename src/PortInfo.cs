using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace OBD2Scanner
{
    public sealed class PortItem
    {
        public string Port { get; set; }
        public string Friendly { get; set; }
        public bool IsBluetooth => Friendly != null && Friendly.IndexOf("bluetooth", StringComparison.OrdinalIgnoreCase) >= 0;
        public override string ToString() => Friendly != null ? $"{Port}  –  {Friendly.Replace($"({Port})", "").Trim()}" : Port;
    }

    public static class PortInfo
    {
        public static List<PortItem> GetPorts()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string n = o["Name"] as string;
                        if (n == null) continue;
                        var m = Regex.Match(n, @"\((COM\d+)\)");
                        if (m.Success) names[m.Groups[1].Value] = n;
                    }
                }
            }
            catch { /* WMI niet beschikbaar: alleen poortnamen */ }

            return SerialPort.GetPortNames()
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(p => new PortItem { Port = p, Friendly = names.TryGetValue(p, out var f) ? f : null })
                .OrderBy(p => int.TryParse(Regex.Match(p.Port, @"\d+").Value, out int n) ? n : 999)
                .ToList();
        }
    }
}
