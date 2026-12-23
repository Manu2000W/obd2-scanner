using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>Tabblad 'Oudere auto's → VW / Audi (KKL)': KWP1281 rechtstreeks via de KKL-kabel, los van de gewone verbinding.</summary>
    public sealed partial class MainForm
    {
        private TabPage pageKkl;
        private ListView lvKkl;
        private Label lblKkl;
        private CheckBox chkKklAll;
        private Button btnKklScan, btnKklClear, btnKklStop;
        private CancellationTokenSource kklCts;
        private List<Kwp1281Module> kklModules = new List<Kwp1281Module>();

        private TabPage BuildKklPage()
        {
            var page = new TabPage("VW / Audi (KKL, ±1995–2004)") { Padding = new Padding(S(6)) };
            var info = new Label
            {
                Dock = DockStyle.Top, Height = S(58), ForeColor = Color.DimGray,
                Text = "Voor VW, Audi, Seat en Skoda van ±1995–2004 (bijv. Golf 4, A3 8L, Passat B5) die alle modules via de K-line uitlezen (KWP1281). " +
                       "Nodig: een KKL-kabel (USB, FTDI) of een K+DCAN-kabel met de schakelaar op K-line. Kies de COM-poort bovenaan (niet verbinden), " +
                       "zet het contact aan en klik op 'Modules zoeken + lezen'. Een ELM327 of OBDLink werkt hiervoor niet."
            };
            btnKklScan = Btn("Modules zoeken + lezen", b => KklScanAsync(), needsConn: false);
            btnKklClear = Btn("Foutcodes wissen…", b => KklClearAsync(), needsConn: false);
            btnKklStop = Btn("Stoppen", b => { kklCts?.Cancel(); return Task.CompletedTask; }, needsConn: false);
            btnKklStop.Enabled = false;
            chkKklAll = new CheckBox { Text = "Alle adressen (01–7F, ±6 min)", AutoSize = true, Margin = new Padding(S(10), S(9), 0, 0) };
            lblKkl = new Label { AutoSize = true, Margin = new Padding(S(10), S(9), 0, 0), ForeColor = Color.DimGray };
            var bar = Bar(btnKklScan, btnKklClear, btnKklStop, chkKklAll, lblKkl);
            lvKkl = MakeList(("Module", 260), ("Code", 80), ("Status", 150), ("Omschrijving", -2));
            Stack(page, lvKkl, info, bar);
            return page;
        }

        private Func<IKLine> KklOpener()
        {
            if (obd != null || ds2 != null) throw new InvalidOperationException("Verbreek eerst de verbinding bovenaan: de KKL-kabel wordt hier rechtstreeks gebruikt.");
            if (chkDemo.Checked) { var sim = kklDemo ?? (kklDemo = new Kwp1281Simulator()); return () => new KeepOpen(sim); }
            if (!(cbPort.SelectedItem is PortItem p) || !p.IsSerial || p.IsBluetooth)
                throw new InvalidOperationException("Kies bovenaan bij 'Poort' de COM-poort van de KKL-kabel (USB).");
            return () => new SerialKLine(p.Port);
        }

        private Kwp1281Simulator kklDemo;

        /// <summary>Simulator blijft bestaan tussen zoeken en wissen (zodat gewiste codes ook echt weg zijn).</summary>
        private sealed class KeepOpen : IKLine
        {
            private readonly IKLine inner;
            public KeepOpen(IKLine inner) { this.inner = inner; }
            public string Description => inner.Description;
            public int Baud { get => inner.Baud; set => inner.Baud = value; }
            public void FiveBaudInit(byte a) => inner.FiveBaudInit(a);
            public void WriteByte(byte b) => inner.WriteByte(b);
            public int ReadByte(int t) => inner.ReadByte(t);
            public void Dispose() { }
        }

        private async Task KklScanAsync()
        {
            Func<IKLine> open;
            try { open = KklOpener(); }
            catch (Exception ex) { Msg.Show(this, ex.Message, "VW / Audi (KKL)", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            var addrs = chkKklAll.Checked ? Enumerable.Range(1, 0x7F).Select(i => (byte)i).ToList() : Kwp1281.Modules.Keys.OrderBy(a => a).ToList();
            kklCts = new CancellationTokenSource();
            SetKklBusy(true);
            var progress = new Progress<string>(t => lblKkl.Text = t);
            try
            {
                var ct = kklCts.Token;
                kklModules = await Task.Run(() => Kwp1281.Scan(open, addrs, ((IProgress<string>)progress).Report, ct));
                lblKkl.Text = Lang.T($"{kklModules.Count} module(s), {kklModules.Sum(m => m.Faults.Count)} foutcode(s)");
                Log("KKL/KWP1281: " + string.Join("; ", kklModules.Select(m => $"{m.Address:X2} {m.PartNumber} {m.Component}: " +
                    (m.Error ?? (m.Faults.Count == 0 ? "geen fouten" : string.Join(", ", m.Faults.Select(f => f.Code)))))));
            }
            catch (OperationCanceledException) { lblKkl.Text = Lang.T("Gestopt."); }
            catch (Exception ex)
            {
                lblKkl.Text = Lang.T("Fout: ") + ex.Message;
                Log("KKL/KWP1281: " + ex.Message);
                Msg.Show(this, ex.Message, "VW / Audi (KKL)", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                SetKklBusy(false);
                ShowKklModules();
            }
        }

        private async Task KklClearAsync()
        {
            if (!(lvKkl.SelectedItems.Count > 0 && lvKkl.SelectedItems[0].Tag is Kwp1281Module m))
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van een module.", "Foutcodes wissen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (Msg.Show(this, Lang.T($"Foutcodes van {m.Label} ({m.Component}) wissen?") + "\n\n" +
                    Lang.T("Zet het contact AAN en laat de motor UIT. Is de oorzaak niet opgelost, dan komt de storing terug."),
                    "Foutcodes wissen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var choice = ConfirmWipeFinal(Lang.T("de foutcodes van") + " " + m.Label);
            if (choice == WipeChoice.Cancel) return;
            if (choice == WipeChoice.SaveAndWipe)
            {
                var faults = m.Faults.Select(f => new SavedFault { Date = DateTime.Now, Source = "VW/Audi KKL", Module = m.Label, Code = f.Code, Status = f.Status, Description = f.Description }).ToList();
                if (!await SaveFaultsBeforeWipeAsync($"VW/Audi KKL {m.Label} – opgeslagen vóór wissen", faults)) return;
            }
            Func<IKLine> open;
            try { open = KklOpener(); }
            catch (Exception ex) { Msg.Show(this, ex.Message, "VW / Audi (KKL)", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            SetKklBusy(true);
            try
            {
                lblKkl.Text = Lang.T("Wissen: ") + m.Label;
                string err = await Task.Run(() => { using (var l = open()) return Kwp1281.ClearModule(l, m.Address, m.Baud); });
                var again = await Task.Run(() => { Thread.Sleep(400); using (var l = open()) return Kwp1281.ReadModule(l, m.Address); });
                if (again != null) kklModules[kklModules.IndexOf(m)] = again;
                Log($"KKL/KWP1281 wissen {m.Label}: " + (err ?? "gewist") + (again != null ? $", daarna {again.Faults.Count} code(s)" : ""));
                lblKkl.Text = err == null ? Lang.T("Gewist.") : Lang.T("Wissen mislukt: ") + err;
            }
            catch (Exception ex) { lblKkl.Text = Lang.T("Fout: ") + ex.Message; }
            finally
            {
                SetKklBusy(false);
                ShowKklModules();
            }
        }

        private void SetKklBusy(bool busy)
        {
            btnKklScan.Enabled = !busy;
            btnKklClear.Enabled = !busy;
            btnKklStop.Enabled = busy;
            chkKklAll.Enabled = !busy;
            UseWaitCursor = busy;
        }

        private void ShowKklModules()
        {
            lvKkl.BeginUpdate();
            lvKkl.Items.Clear();
            lvKkl.Groups.Clear();
            if (kklModules.Count == 0)
            {
                var it = new ListViewItem("—") { ForeColor = Color.DimGray };
                it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add(Lang.T("Nog geen modules gevonden."));
                lvKkl.Items.Add(it);
            }
            foreach (var m in kklModules)
            {
                var g = new ListViewGroup($"{Lang.T(m.Label)}   {m.PartNumber}   {m.Component}   –   " +
                                          (m.Error != null ? Lang.T("niet gelezen") : m.Faults.Count + Lang.T(" foutcode(s)")));
                lvKkl.Groups.Add(g);
                if (m.Error != null || m.Faults.Count == 0)
                {
                    var it = new ListViewItem(Lang.T(m.Label), g) { Tag = m, ForeColor = m.Error != null ? Color.DarkOrange : Color.DarkGreen };
                    it.SubItems.Add("—"); it.SubItems.Add(""); it.SubItems.Add(m.Error ?? Lang.T("Geen foutcodes"));
                    lvKkl.Items.Add(it);
                    continue;
                }
                foreach (var f in m.Faults)
                {
                    var it = new ListViewItem(Lang.T(m.Label), g) { Tag = m, ForeColor = Color.Firebrick };
                    it.SubItems.Add(f.Code); it.SubItems.Add(f.Status); it.SubItems.Add(f.Description);
                    lvKkl.Items.Add(it);
                }
            }
            lvKkl.EndUpdate();
            Lang.ApplyList(lvKkl);
        }
    }
}
