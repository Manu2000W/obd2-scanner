using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Snelle check: verbindt (als dat nog niet zo is) en leest in één keer motor, foutcodes, keuringsgereedheid
    /// en de overige modules. Daarna één duidelijk oordeel met per onderdeel een regel en een link naar de details.
    /// Er wordt niets gewist of veranderd in de auto; alleen gelezen.
    /// </summary>
    public sealed partial class MainForm
    {
        private TabPage pageCheck;
        private bool quickCheckRunning;
        private Label lblCheckVerdict, lblCheckSub;
        private Panel checkVerdictBar;
        private Button btnCheckRun, btnCheckSave;
        private Panel checkRows;
        private readonly List<CheckRow> checkRowList = new List<CheckRow>();

        // Laatste resultaten, ingevuld door de bestaande leesfuncties.
        private MonitorStatus lastMonitor;
        private List<DtcEntry> lastEngineDtcs;
        private double? lastVoltage;

        private TabPage BuildCheckPage()
        {
            var page = new TabPage("Snelle check") { Padding = new Padding(S(14), S(10), S(14), S(10)) };

            var card = new RoundPanel { Dock = DockStyle.Top, Height = S(96), BackColor = Theme.Surface, Radius = S(12), Padding = new Padding(S(18), S(10), S(14), S(10)) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, BackColor = Theme.Surface };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(10)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            checkVerdictBar = new Panel { Dock = DockStyle.Fill, BackColor = Color.Silver, Margin = new Padding(0, S(4), S(4), S(4)) };
            lblCheckVerdict = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 16F, FontStyle.Bold), ForeColor = Theme.Text, TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true, Tag = "notranslate",
                Text = Lang.T("Nog niet gecontroleerd") };
            lblCheckSub = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F), ForeColor = Theme.SubText, TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true, Tag = "notranslate",
                Text = Lang.T("Klik op 'Controleren'. Er wordt alleen gelezen, niets gewist.") };
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, BackColor = Theme.Surface };
            btnCheckRun = new Button { Text = "Controleren", Size = new Size(S(170), S(44)), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 11F, FontStyle.Bold),
                ForeColor = Color.White, BackColor = Color.FromArgb(0, 120, 215), Cursor = Cursors.Hand, Margin = new Padding(S(6), 0, 0, 0) };
            btnCheckRun.FlatAppearance.BorderSize = 0;
            btnCheckRun.Click += async (s, e) => await QuickCheckAsync();
            btnCheckSave = new Button { Text = "Rapport opslaan…", Size = new Size(S(150), S(44)), Enabled = false, Margin = new Padding(S(6), 0, 0, 0) };
            btnCheckSave.Click += (s, e) => SaveText(CheckReport(), "snelle-check");
            buttons.Controls.Add(btnCheckSave);
            buttons.Controls.Add(btnCheckRun);
            t.Controls.Add(checkVerdictBar, 0, 0); t.SetRowSpan(checkVerdictBar, 2);
            t.Controls.Add(lblCheckVerdict, 1, 0);
            t.Controls.Add(lblCheckSub, 1, 1);
            t.Controls.Add(buttons, 2, 0); t.SetRowSpan(buttons, 2);
            card.Controls.Add(t);

            checkRows = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, S(10), 0, 0) };
            page.Controls.Add(checkRows);
            page.Controls.Add(card);
            return page;
        }

        private CheckRow AddCheckRow(string title, TabPage target)
        {
            if (InvokeRequired) return (CheckRow)Invoke(new Func<CheckRow>(() => AddCheckRow(title, target)));
            var row = new CheckRow(scale) { Title = Lang.T(title), Dock = DockStyle.Top, Height = S(78), Target = target };
            row.Open += (s, e) => { if (row.Target != null) tabs.SelectedTab = row.Target; };
            checkRows.Controls.Add(row);
            row.BringToFront();   // Dock=Top: laatst toegevoegde onderaan
            checkRowList.Add(row);
            Theme.ApplyTree(row);
            return row;
        }

        private void SetVerdict(CheckState state, string title, string sub)
        {
            if (InvokeRequired) { Invoke(new Action(() => SetVerdict(state, title, sub))); return; }
            lblCheckVerdict.Text = title;
            lblCheckSub.Text = sub;
            checkVerdictBar.BackColor = CheckRow.StateColor(state);
        }

        /// <summary>De hele check. Mag vanaf het startscherm, de tegel of de knop gestart worden.</summary>
        private async Task QuickCheckAsync()
        {
            if (quickCheckRunning) return;
            quickCheckRunning = true;
            btnCheckRun.Enabled = false;
            btnCheckSave.Enabled = false;
            tabs.SelectedTab = pageCheck;
            foreach (var r in checkRowList) r.Dispose();
            checkRowList.Clear();
            checkRows.Controls.Clear();
            SetVerdict(CheckState.Running, Lang.T("Bezig met controleren…"), Lang.T("Laat het contact aan staan. Dit duurt meestal minder dan een minuut."));
            try
            {
                // 1. Verbinding
                var rowConn = AddCheckRow("Verbinding en auto", pageOverview);
                rowConn.Set(CheckState.Running, Lang.T("Verbinden…"));
                bool justConnected = false;
                if (obd == null && ds2 == null)
                {
                    await ConnectAsync();
                    justConnected = true;
                    tabs.SelectedTab = pageCheck;
                }
                if (obd == null && ds2 == null)
                {
                    rowConn.Set(CheckState.Bad, Lang.T("Geen verbinding met de adapter of de auto. Controleer de kabel en of het contact aan staat."));
                    SetVerdict(CheckState.Bad, Lang.T("Geen verbinding"), Lang.T("Zonder verbinding kan er niets gecontroleerd worden."));
                    return;
                }

                actionsRunning++;
                try
                {
                    if (ds2 != null) await CheckDs2Async(rowConn);
                    else await CheckObdAsync(rowConn, justConnected);
                }
                finally { actionsRunning--; }

                // Eindoordeel
                int bad = checkRowList.Count(r => r.State == CheckState.Bad), warn = checkRowList.Count(r => r.State == CheckState.Warn);
                if (bad > 0)
                    SetVerdict(CheckState.Bad, string.Format(Lang.T("Let op: {0} punt(en) met storingen"), bad + warn),
                        Lang.T("Bekijk hieronder wat er gevonden is. Klik op 'Bekijken ›' voor de details."));
                else if (warn > 0)
                    SetVerdict(CheckState.Warn, string.Format(Lang.T("Bijna in orde: {0} aandachtspunt(en)"), warn),
                        Lang.T("Geen echte storingen, wel iets om in de gaten te houden."));
                else
                    SetVerdict(CheckState.Ok, Lang.T("Alles in orde"), Lang.T("Geen foutcodes gevonden en alles wat gecontroleerd kon worden is in orde."));
                btnCheckSave.Enabled = true;
                Log("Snelle check: " + lblCheckVerdict.Text);
            }
            catch (Exception ex)
            {
                SetVerdict(CheckState.Bad, Lang.T("Controle afgebroken"), ex.Message);
                Log("Snelle check afgebroken: " + ex.Message);
            }
            finally
            {
                quickCheckRunning = false;
                btnCheckRun.Enabled = true;
                btnCheckRun.Text = Lang.T("Opnieuw controleren");
            }
        }

        private async Task CheckObdAsync(CheckRow rowConn, bool justConnected)
        {
            await StopLiveAsync();
            if (!justConnected)
            {
                rowConn.Set(CheckState.Running, Lang.T("Auto-gegevens lezen…"));
                try { await RefreshOverviewAsync(); } catch (Exception ex) { Log("Snelle check, overzicht: " + ex.Message); }
            }
            string car = currentVehicle?.DisplayName ?? (lastVin != null ? VinDecoder.Decode(lastVin).Summary : null) ?? Lang.T("Onbekende auto");
            string volt = lastVoltage.HasValue ? $"{lastVoltage.Value:0.0} V" : "–";
            bool lowVolt = lastVoltage.HasValue && lastVoltage.Value < 12.0;
            rowConn.Set(lowVolt ? CheckState.Warn : CheckState.Ok,
                $"{car}\n{elm.AdapterVersion} · {elm.ProtocolName} · " + Lang.T("accu") + " " + volt +
                (lowVolt ? "  –  " + Lang.T("accuspanning laag: laden of motor laten draaien") : ""));

            // 2. Motor: lampje en foutcodes
            var rowEng = AddCheckRow("Motorstoringslampje en foutcodes", pageDtc);
            rowEng.Set(CheckState.Running, Lang.T("Foutcodes lezen…"));
            try
            {
                await ReadDtcsAsync();
                var list = lastEngineDtcs ?? new List<DtcEntry>();
                bool mil = lastMonitor?.Mil == true;
                var stored = list.Where(d => d.Kind == "Opgeslagen").ToList();
                var pending = list.Where(d => d.Kind == "In afwachting").ToList();
                var perm = list.Where(d => d.Kind == "Permanent").ToList();
                var parts = new List<string> { Lang.T(lastMonitor == null ? "Lampje: onbekend" : mil ? "Lampje AAN" : "Lampje uit") };
                if (list.Count == 0) parts.Add(Lang.T("geen foutcodes"));
                if (stored.Count > 0) parts.Add(Lang.T("opgeslagen") + ": " + Codes(stored.Select(d => d.Code)));
                if (pending.Count > 0) parts.Add(Lang.T("in afwachting") + ": " + Codes(pending.Select(d => d.Code)));
                if (perm.Count > 0) parts.Add(Lang.T("permanent") + ": " + Codes(perm.Select(d => d.Code)));
                string first = list.Count > 0 ? "\n" + list[0].Code + " – " + Lang.T(list[0].Description) : "";
                rowEng.Set(mil || stored.Count > 0 ? CheckState.Bad : list.Count > 0 ? CheckState.Warn : CheckState.Ok, string.Join("  ·  ", parts) + first);
            }
            catch (Exception ex) { rowEng.Set(CheckState.Bad, Lang.T("Lezen mislukt: ") + ex.Message); }

            // 3. Keuringsgereedheid
            var rowReady = AddCheckRow("Keuringsgereedheid (readiness)", pageOverview);
            if (lastMonitor == null) rowReady.Set(CheckState.Skip, Lang.T("Deze auto geeft geen readiness-status door."));
            else
            {
                var sup = lastMonitor.Monitors.Where(m => m.Supported).ToList();
                var notReady = sup.Where(m => !m.Complete).Select(m => Lang.T(m.Name)).ToList();
                string txt = string.Format(Lang.T("{0} van {1} monitors gereed"), sup.Count - notReady.Count, sup.Count);
                if (notReady.Count > 0) txt += "  ·  " + Lang.T("niet gereed") + ": " + string.Join(", ", notReady) +
                                              "\n" + Lang.T("Na wissen of een lege accu normaal; na een paar ritten zijn ze weer gereed.");
                rowReady.Set(notReady.Count == 0 ? CheckState.Ok : CheckState.Warn, txt);
            }

            // 4. Overige modules
            var rowMod = AddCheckRow("Overige modules (ABS, airbag, …)", pageModules);
            if (!new ModuleScanner(elm, CurrentProfile).Supported)
            {
                rowMod.Set(CheckState.Skip, Lang.T("Niet mogelijk bij dit protocol (geen CAN). Bij oudere Toyota/Lexus: zie 'Oudere auto's' voor knippercodes."));
                return;
            }
            rowMod.Set(CheckState.Running, Lang.T("Modules zoeken en lezen…"));
            void Progress(object s, EventArgs e) => rowMod.Set(CheckState.Running, lblModProgress.Text);
            lblModProgress.TextChanged += Progress;
            bool quick = chkQuickScan.Checked;
            try
            {
                chkQuickScan.Checked = true;   // snel: alleen de bekende adressen
                if (modules.Count > 0) await ReadModulesAsync(); else await ScanModulesCoreAsync(read: true);
            }
            catch (Exception ex) { rowMod.Set(CheckState.Bad, Lang.T("Lezen mislukt: ") + ex.Message); return; }
            finally
            {
                lblModProgress.TextChanged -= Progress;
                chkQuickScan.Checked = quick;
            }
            var read = modules.Where(m => m.Read && m.Error == null).ToList();
            var withFaults = read.Where(m => m.Dtcs.Count > 0).ToList();
            if (modules.Count == 0) rowMod.Set(CheckState.Skip, Lang.T("Geen andere modules gevonden."));
            else
                rowMod.Set(withFaults.Count > 0 ? CheckState.Bad : read.Count < modules.Count ? CheckState.Warn : CheckState.Ok,
                    string.Format(Lang.T("{0} module(s) gelezen, {1} met foutcodes"), read.Count, withFaults.Count) +
                    (read.Count < modules.Count ? "  ·  " + string.Format(Lang.T("{0} niet gelezen"), modules.Count - read.Count) : "") +
                    (withFaults.Count > 0 ? "\n" + string.Join(", ", withFaults.Select(m => $"{Lang.T(m.Name)} ({m.Dtcs.Count})")) : ""));
        }

        private async Task CheckDs2Async(CheckRow rowConn)
        {
            string car = currentVehicle?.DisplayName ?? "BMW (DS2)";
            rowConn.Set(CheckState.Ok, car + "\n" + ds2.Description + " · BMW DS2 (9600 baud)");
            var rowMod = AddCheckRow("Foutgeheugens van alle modules (BMW DS2)", pageModules);
            rowMod.Set(CheckState.Running, Lang.T("Modules zoeken en lezen…"));
            void Progress(object s, EventArgs e) => rowMod.Set(CheckState.Running, lblModProgress.Text);
            lblModProgress.TextChanged += Progress;
            bool quick = chkQuickScan.Checked;
            try
            {
                chkQuickScan.Checked = true;
                await ReadDs2FaultsAsync();
            }
            catch (Exception ex) { rowMod.Set(CheckState.Bad, Lang.T("Lezen mislukt: ") + ex.Message); return; }
            finally
            {
                lblModProgress.TextChanged -= Progress;
                chkQuickScan.Checked = quick;
            }
            var faults = ds2Modules.Where(m => m.HasFaults == true).ToList();
            if (ds2Modules.Count == 0) rowMod.Set(CheckState.Bad, Lang.T("Geen modules gevonden. Contact aan? Staat het schuifje van de kabel op K-line?"));
            else
                rowMod.Set(faults.Count > 0 ? CheckState.Bad : CheckState.Ok,
                    string.Format(Lang.T("{0} module(s) gelezen, {1} met foutcodes"), ds2Modules.Count, faults.Count) +
                    (faults.Count > 0 ? "\n" + string.Join(", ", faults.Select(m => Lang.T(m.Name))) : ""));
        }

        private static string Codes(IEnumerable<string> codes)
        {
            var l = codes.Distinct().ToList();
            return l.Count <= 5 ? string.Join(", ", l) : string.Join(", ", l.Take(5)) + $" (+{l.Count - 5})";
        }

        private string CheckReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine(Lang.T("Snelle check") + " – " + DateTime.Now.ToString("g"));
            if (currentVehicle != null) sb.AppendLine(Lang.T("Auto") + ": " + currentVehicle.DisplayName);
            if (!string.IsNullOrEmpty(lastVin)) sb.AppendLine("VIN: " + lastVin);
            sb.AppendLine();
            sb.AppendLine(lblCheckVerdict.Text);
            sb.AppendLine(lblCheckSub.Text);
            sb.AppendLine();
            foreach (var r in checkRowList)
            {
                sb.AppendLine($"[{CheckRow.StateText(r.State)}] {r.Title}");
                foreach (var line in (r.Detail ?? "").Split('\n')) sb.AppendLine("    " + line);
            }
            return sb.ToString();
        }
    }

    public enum CheckState { Pending, Running, Ok, Warn, Bad, Skip }

    /// <summary>Eén regel in de snelle check: statusicoon, titel, uitleg en een link naar de pagina met details.</summary>
    internal sealed class CheckRow : Control
    {
        public string Title = "", Detail = "";
        public CheckState State = CheckState.Pending;
        public TabPage Target;
        public event EventHandler Open;
        private readonly float scale;
        private readonly Font titleFont = new Font("Segoe UI", 11.5F, FontStyle.Bold), detailFont = new Font("Segoe UI", 9.5F), linkFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
        private Rectangle linkRect;
        private bool linkHover;

        public CheckRow(float scale)
        {
            this.scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Tag = "notranslate";
            Padding = new Padding(0, 0, 0, S(8));
        }

        private int S(int px) => (int)Math.Round(px * scale);

        public void Set(CheckState state, string detail)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => Set(state, detail))); return; }
            State = state; Detail = detail ?? "";
            Invalidate();
        }

        public static Color StateColor(CheckState s) =>
            s == CheckState.Ok ? Color.FromArgb(40, 160, 80) : s == CheckState.Warn ? Color.FromArgb(230, 140, 20) :
            s == CheckState.Bad ? Color.FromArgb(210, 60, 50) : s == CheckState.Running ? Color.FromArgb(0, 120, 215) : Color.FromArgb(140, 146, 158);

        public static string StateText(CheckState s) =>
            s == CheckState.Ok ? "OK" : s == CheckState.Warn ? Lang.T("LET OP") : s == CheckState.Bad ? Lang.T("STORING") : s == CheckState.Skip ? Lang.T("OVERGESLAGEN") : "…";

        private static string Symbol(CheckState s) =>
            s == CheckState.Ok ? "✓" : s == CheckState.Warn ? "!" : s == CheckState.Bad ? "✗" : s == CheckState.Skip ? "–" : "…";

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = Target != null && linkRect.Contains(e.Location);
            if (h != linkHover) { linkHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { if (linkHover) { linkHover = false; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (Target != null && linkRect.Contains(e.Location)) Open?.Invoke(this, EventArgs.Empty);
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Back);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1 - S(8));
            if (r.Height < 10) return;
            using (var path = HomeTile.Rounded(r, S(10)))
            using (var b = new SolidBrush(Theme.Surface))
            using (var p = new Pen(Theme.Border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            Color sc = StateColor(State);
            int d = S(36);
            var circle = new Rectangle(r.X + S(16), r.Y + (r.Height - d) / 2, d, d);
            using (var b = new SolidBrush(sc)) g.FillEllipse(b, circle);
            using (var f = new Font("Segoe UI", 13F, FontStyle.Bold))
                TextRenderer.DrawText(g, Symbol(State), f, circle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            string link = Target != null ? Lang.T("Bekijken ›") : "";
            var linkSize = TextRenderer.MeasureText(g, link, linkFont);
            linkRect = Target != null ? new Rectangle(r.Right - linkSize.Width - S(18), r.Y + (r.Height - linkSize.Height) / 2, linkSize.Width + S(4), linkSize.Height) : Rectangle.Empty;
            if (Target != null)
                TextRenderer.DrawText(g, link, linkFont, linkRect, linkHover ? Theme.Text : Theme.Link, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            int x = circle.Right + S(16), w = (Target != null ? linkRect.X - S(12) : r.Right - S(12)) - x;
            var tf = TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            int th = TextRenderer.MeasureText(g, Title, titleFont).Height;
            int dh = TextRenderer.MeasureText(g, Detail, detailFont, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int total = th + S(2) + Math.Min(dh, r.Height - th - S(12));
            int y = r.Y + Math.Max(S(6), (r.Height - total) / 2);
            TextRenderer.DrawText(g, Title, titleFont, new Rectangle(x, y, w, th), Theme.Text, tf);
            y += th + S(2);
            TextRenderer.DrawText(g, Detail, detailFont, new Rectangle(x, y, w, Math.Max(0, r.Bottom - y - S(4))), Theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { titleFont.Dispose(); detailFont.Dispose(); linkFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
