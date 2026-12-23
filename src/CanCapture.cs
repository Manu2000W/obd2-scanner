using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// CAN-verkeer opnemen: de adapter luistert alleen mee (stil, zonder zelf iets te sturen of te bevestigen) en
    /// alle frames gaan naar een tekstbestand. Bedoeld om te zien hoe een ander diagnoseapparaat met de auto praat
    /// (beide via een OBD-splitskabel aangesloten), of om te zien of er op de diagnosepinnen al normaal verkeer is.
    /// </summary>
    public sealed partial class MainForm
    {
        public static string CanCaptureFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OBD Scanner", "CAN-opnames");

        private async Task RecordCanAsync()
        {
            if (obd == null) throw new InvalidOperationException("Opnemen kan alleen met een OBD-2-adapter.");
            if (!elm.IsCan) throw new InvalidOperationException("Opnemen kan alleen bij een auto met CAN-diagnose (protocol 6–9). Jouw auto gebruikt: " + elm.ProtocolName);
            string s = Prompt("CAN-verkeer opnemen",
                "Hoeveel seconden opnemen? De adapter luistert alleen mee en stuurt zelf niets.\n\n" +
                "Tip: met een OBD-splitskabel (Y-kabel) kun je zien hoe een ander diagnoseapparaat met de auto praat: " +
                "start eerst hier de opname en daarna op het andere apparaat de scan.", "60", vin: false);
            if (s == null) return;
            if (!int.TryParse(s.Trim(), out int sec) || sec < 1 || sec > 600)
                throw new InvalidOperationException("Kies een aantal seconden tussen 1 en 600.");

            await StopLiveAsync();
            string raw;
            var started = DateTime.Now;
            try
            {
                // Ruwe frames met ID, geen filter, stil meeluisteren (geen ACK, geen eigen berichten).
                foreach (var cmd in new[] { "ATH1", "ATCAF0", "ATCSM1", "ATAR", "ATCRA" })
                    await elm.SendAsync(cmd, 1500);
                SetStatus(string.Format(Lang.T("CAN-verkeer opnemen ({0} s)… start nu eventueel het andere apparaat."), sec));
                raw = await elm.MonitorAsync(sec * 1000, logTraffic: false);
            }
            finally
            {
                await elm.RestoreSessionAsync();
            }

            var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var frames = lines.Where(l => l.Length >= 3 && Uri.IsHexDigit(l[0]) && l.IndexOf(' ') >= 2).ToList();
            var perId = frames.GroupBy(l => l.Substring(0, l.IndexOf(' '))).OrderBy(g => g.Key)
                              .Select(g => (Id: g.Key, Count: g.Count(), First: g.First())).ToList();

            var sb = new StringBuilder();
            sb.AppendLine("OBD Scanner – CAN-opname");
            sb.AppendLine($"Start: {started:yyyy-MM-dd HH:mm:ss}   Duur: {sec} s   Protocol: {elm.ProtocolName}   Adapter: {elm.AdapterVersion}");
            sb.AppendLine($"Frames: {frames.Count}   Verschillende ID's: {perId.Count}");
            sb.AppendLine();
            sb.AppendLine("Per ID (aantal, eerste frame):");
            foreach (var p in perId) sb.AppendLine($"  {p.Id,-8} {p.Count,6}x   {p.First}");
            sb.AppendLine();
            sb.AppendLine("Alle regels zoals de adapter ze gaf:");
            foreach (var l in lines) sb.AppendLine(l);

            Directory.CreateDirectory(CanCaptureFolder);
            string file = Path.Combine(CanCaptureFolder, $"can-{started:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
            Log($"CAN-opname: {frames.Count} frames, {perId.Count} ID's → {file}");
            if (perId.Count > 0) Log("ID's: " + string.Join(", ", perId.Select(p => $"{p.Id}({p.Count})")));
            if (lines.Any(l => l.Contains("BUFFER FULL"))) Log("Let op: de adapter meldde BUFFER FULL – er zijn frames gemist.");

            string summary = string.Format(Lang.T("{0} frames van {1} verschillende ID's opgenomen."), frames.Count, perId.Count) +
                             "\n\n" + Lang.T("Opgeslagen in:") + "\n" + file +
                             (frames.Count == 0 ? "\n\n" + Lang.T("Geen verkeer gezien: op deze pinnen is de bus stil zolang er geen diagnose plaatsvindt.") : "");
            if (Msg.Show(this, summary + "\n\n" + Lang.T("Map openen?"), "CAN-verkeer opnemen", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { }
        }
    }
}
