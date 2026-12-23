using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace OBD2Scanner
{
    public sealed partial class MainForm : Form
    {
        // ---- Status ----
        private Elm327 elm;
        private ObdService obd;
        private SortedSet<int> supported = new SortedSet<int>();
        private CancellationTokenSource liveCts;
        private Task liveTask;
        private int actionsRunning;
        private volatile bool logAllTraffic = true;
        private readonly ConcurrentQueue<string> logQueue = new ConcurrentQueue<string>();
        private readonly List<Control> needConnection = new List<Control>();
        private readonly List<string> termHistory = new List<string>();
        private int termHistoryPos;
        private readonly float scale;

        private static readonly int[] DefaultLivePids = { 0x0C, 0x0D, 0x05, 0x04, 0x11, 0x0F, 0x10, 0x0B, 0x42, 0x03 };
        private static readonly Color[] Palette =
        {
            Color.FromArgb(31, 119, 180), Color.FromArgb(214, 39, 40), Color.FromArgb(44, 160, 44), Color.FromArgb(255, 127, 14)
        };

        // ---- Bediening ----
        private ComboBox cbPort, cbBaud, cbProtocol, cbLanguage, cbKind;
        private const int KindAuto = 0, KindObd = 1, KindDs2 = 2;
        private int Kind => cbKind?.SelectedIndex ?? KindAuto;
        private string chosenLanguage = Lang.Current;
        private static readonly string AutoPort = Lang.T("Automatisch zoeken (alle poorten)");
        private Button btnConnect, btnRefreshPorts;
        private CheckBox chkDemo;
        private ToolStripStatusLabel stState, stAdapter, stProtocol, stVoltage;
        private TabControl tabs;
        private Garage garage = new Garage();
        private GarageVehicle currentVehicle;
        private ListView lvGarage, lvHistory;
        private readonly Dictionary<string, TextBox> garageFields = new Dictionary<string, TextBox>();
        private ComboBox cbGarageProfile;
        private Label lblGarageInfo, lblGarageCurrent;
        private TabPage pageGarage;
        private TabPage pageOverview, pageDtc, pageModules, pageOlder, pageToyota, pageBmw, pageLive, pageAdvanced, pageLog, pageHelp;

        private ListView lvModules;
        private ComboBox cbProfile;
        private CheckBox chkQuickScan, chkSearchOnly;
        private Label lblProfile;
        private List<VehicleProfile> profiles = new List<VehicleProfile>();
        private VehicleProfile CurrentProfile => cbProfile?.SelectedItem as VehicleProfile;
        private Button btnModStop;
        private ProgressBar pbModules;
        private Label lblModProgress;
        private List<EcuModule> modules = new List<EcuModule>();
        private CancellationTokenSource modCts;

        private ComboBox cbBlinkSystem;
        private NumericUpDown numBlink;
        private Label lblBlinkResult;
        private ListView lvBlink;

        private Label lblMil;
        private readonly Dictionary<string, Label> info = new Dictionary<string, Label>();
        private ListView lvReady;

        private ListView lvDtc, lvFreeze;
        private GroupBox grpFreeze;
        private Label lblDtcInfo;

        private CheckedListBox clbPids;
        private CheckBox chkAllPids, chkCsv;
        private Button btnLive;
        private NumericUpDown numInterval;
        private DataGridView grid;
        private Chart chart;
        private Label lblRate;
        private readonly List<LiveItem> liveItems = new List<LiveItem>();

        private TextBox txtTerm, txtCmd, txtHeader, txtDid, txtDidResult;
        private ListBox lbEcus;

        private TextBox txtLog;

        private sealed class LiveItem
        {
            public PidDef Def;
            public DataGridViewRow Row;
            public double Min = double.MaxValue, Max = double.MinValue;
            public Series Series;
        }

        public MainForm()
        {
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = "OBD Scanner";
            Font = new Font("Segoe UI", 9F);
            Size = new Size(S(1240), S(800));
            MinimumSize = new Size(S(900), S(600));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            try { garage.Load(); } catch (Exception ex) { Log("Garage kon niet worden geladen: " + ex.Message); }
            Lang.TranslateData();
            Theme.Dark = Theme.Force ?? (ReadSetting("thema") == "donker");
            chosenDark = Theme.Dark;
            BuildUi();
            RefreshPorts();
            LoadSettings();
            ShowMoreConnection(cbBaud.SelectedIndex > 0 || cbProtocol.SelectedIndex > 0);
            UpdateConnectionUi();
            Lang.Apply(this);
            Theme.ApplyTree(this);
            Load += (s, e) => CreatePageHandles();

            var logTimer = new System.Windows.Forms.Timer { Interval = 250 };
            logTimer.Tick += (s, e) => FlushLog();
            logTimer.Start();

            var voltTimer = new System.Windows.Forms.Timer { Interval = 15000 };
            voltTimer.Tick += async (s, e) =>
            {
                if (elm == null || liveCts != null || actionsRunning > 0) return;
                try { await UpdateVoltageAsync(); } catch { }
            };
            voltTimer.Start();

            // Timers stoppen zodra het venster dicht is, anders schrijven ze naar al verwijderde controls.
            FormClosed += (s, e) =>
            {
                logTimer.Stop(); voltTimer.Stop(); logTimer.Dispose(); voltTimer.Dispose();
                // De grafiek zelf opruimen: MS Chart kan bij het opruimen een NullReferenceException geven als de grafiek
                // eerder is omgebouwd (grafiekvenster, vinkjes). Dat mag nooit een foutmelding bij het afsluiten opleveren.
                try
                {
                    chart.Series.Clear();
                    chart.ChartAreas.Clear();
                    chart.Parent?.Controls.Remove(chart);
                    chart.Dispose();
                }
                catch (NullReferenceException) { }
                catch (ObjectDisposedException) { }
            };

            Shown += async (s, e) =>
            {
                // Pas hier (niet in de constructor): zo schrijft het nooit naar een garage die nog vervangen wordt.
                CleanUnreliableVinYears();
                FillGarageList();
                if (Environment.GetCommandLineArgs().Contains("--na-update"))
                {
                    SetStatus($"Bijgewerkt naar versie {Updater.CurrentVersion}. Je gegevens zijn bewaard gebleven.");
                    Log($"Bijgewerkt naar versie {Updater.CurrentVersion}.");
                }
                else if (chkUpdateAuto.Checked && (DateTime.Now - updateLastCheck).TotalHours >= 20)
                    await CheckForUpdatesAsync(silent: true);
            };

            FormClosing += async (s, e) =>
            {
                SaveSettings();
                if (elm != null)
                {
                    liveCts?.Cancel();
                    elm.Dispose();
                }
                ds2?.Dispose();
                await Task.CompletedTask;
            };
        }

        private int S(int px) => (int)Math.Round(px * scale);

        // =====================================================================
        //  Opbouw van de gebruikersinterface
        // =====================================================================
        private void BuildUi()
        {
            // --- Bovenbalk: verbinding ---
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(S(6)), WrapContents = true, BackColor = Theme.TopBar };
            cbKind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(235) };
            cbKind.Items.AddRange(new object[] { "Automatisch", "OBD-2-adapter (ELM327, vLinker, OBDLink)", "BMW DS2-kabel (K+DCAN/KKL)" });
            cbKind.SelectedIndex = 0;
            cbKind.SelectedIndexChanged += (s, e) => UpdateConnectionUi();
            new ToolTip().SetToolTip(cbKind, Lang.T("Automatisch: de app zoekt zelf een OBD-2-adapter of een BMW DS2-kabel met een antwoordende auto."));
            cbPort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(260) };
            btnRefreshPorts = new Button { Text = "↻", Width = S(32), Height = S(25) };
            btnRefreshPorts.Click += (s, e) => RefreshPorts();
            cbPort.SelectedIndexChanged += (s, e) => OnPortChanged();
            new ToolTip().SetToolTip(btnRefreshPorts, Lang.T("Poortenlijst vernieuwen"));
            cbBaud = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(110) };
            cbBaud.Items.Add("Automatisch");
            foreach (var b in SerialLink.AutoBaudRates.OrderBy(x => x)) cbBaud.Items.Add(b.ToString());
            cbBaud.SelectedIndex = 0;
            cbProtocol = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(290) };
            foreach (var p in Elm327.Protocols) cbProtocol.Items.Add($"{p.Code} – {p.Name}");
            cbProtocol.SelectedIndex = 0;
            chkDemo = new CheckBox { Text = "Demo (zonder auto)", AutoSize = true, Margin = new Padding(S(12), S(7), 0, 0) };
            chkDemo.CheckedChanged += (s, e) => UpdateConnectionUi();
            btnConnect = new Button { Text = "Verbinden", Width = S(130), Height = S(28), Font = new Font(Font, FontStyle.Bold), BackColor = Color.FromArgb(0, 120, 215), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Margin = new Padding(S(12), S(2), 0, 0) };
            btnConnect.Click += async (s, e) => { if (obd != null || ds2 != null) await DisconnectAsync(); else await ConnectAsync(); };

            cbLanguage = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(110), Margin = new Padding(S(3), S(4), 0, 0) };
            var langs = Lang.Available();
            foreach (var l in langs) cbLanguage.Items.Add(l.Name);
            cbLanguage.SelectedIndex = Math.Max(0, langs.FindIndex(l => l.Code == Lang.Current));
            cbLanguage.Tag = "notranslate";
            cbLanguage.SelectedIndexChanged += (s, e) =>
            {
                string code = langs[cbLanguage.SelectedIndex].Code;
                if (code == chosenLanguage) return;
                chosenLanguage = code;
                SaveSettings();
                if (Msg.Show(this, "De taal wordt gewijzigd nadat het programma opnieuw is gestart. Nu opnieuw starten?", "Taal wijzigen",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    liveCts?.Cancel();
                    elm?.Dispose();
                    Application.Restart();
                }
            };
            // Rij 1: verbinding. Rij 2: instellingen die alleen voor een OBD-2-adapter gelden.
            // Baudrate en protocol zitten achter "Meer instellingen": bijna niemand hoeft ze te wijzigen.
            lnkMoreConn = new LinkLabel { Text = "Meer ▾", AutoSize = true, Margin = new Padding(S(10), S(8), 0, 0), Tag = "notranslate" };
            lnkMoreConn.LinkClicked += (s, e) => ShowMoreConnection(!moreConnShown);
            lblBaud = Lbl("Baudrate:"); lblProtocol = Lbl("Protocol:");
            top.Controls.AddRange(new Control[] { Lbl("Aansluiting:"), cbKind, Lbl("Poort:"), cbPort, btnRefreshPorts, chkDemo, btnConnect, Lbl("Taal:"), cbLanguage, BuildThemeButton(), lnkMoreConn,
                                                  lblBaud, cbBaud, lblProtocol, cbProtocol });
            top.SetFlowBreak(lnkMoreConn, true);
            btnConnect.TextChanged += (s, e) => UpdateHome();
            btnConnect.EnabledChanged += (s, e) => UpdateHome();

            // --- Statusbalk ---
            var status = new StatusStrip();
            stState = new ToolStripStatusLabel("Niet verbonden") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            stAdapter = new ToolStripStatusLabel("Adapter: –") { BorderSides = ToolStripStatusLabelBorderSides.Left };
            stProtocol = new ToolStripStatusLabel("Protocol: –") { BorderSides = ToolStripStatusLabelBorderSides.Left };
            stVoltage = new ToolStripStatusLabel("Accu: –") { BorderSides = ToolStripStatusLabelBorderSides.Left };
            status.Items.AddRange(new ToolStripItem[] { stState, stAdapter, stProtocol, stVoltage });

            tabs = new HeaderlessTabControl { Dock = DockStyle.Fill, Padding = new Point(S(14), S(5)) };
            pageOverview = BuildOverviewPage();
            pageGarage = BuildGaragePage();
            pageDtc = BuildDtcPage();
            pageTests = BuildTestsPage();
            pageModules = BuildModulesPage();
            pageOlder = BuildOlderCarsPage();
            pageLive = BuildLivePage();
            pageAdvanced = BuildAdvancedPage();
            pageLog = BuildLogPage();
            pageHelp = BuildHelpPage();
            // Het startscherm na de pagina's opbouwen (de tegels verwijzen ernaar), maar als eerste tonen.
            // (TabPages.Insert werkt niet betrouwbaar voordat het venster bestaat, daarom in deze volgorde toevoegen.)
            pageCheck = BuildCheckPage();
            pageHome = BuildHomePage();
            tabs.TabPages.AddRange(new[] { pageHome, pageCheck, pageOverview, pageGarage, pageDtc, pageTests, pageModules, pageOlder, pageLive, pageAdvanced, pageLog, pageHelp });
            tabs.SelectedTab = pageHome;
            tabs.SelectedIndexChanged += (s, e) => OnPageChanged();

            Controls.Add(tabs);
            Controls.Add(BuildNavBar());
            Controls.Add(top);
            Controls.Add(status);
        }

        private Label Lbl(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(S(8), S(8), S(2), 0) };

        private Button Btn(string text, Func<Button, Task> onClick, bool needsConn = true, int width = 0)
        {
            var b = new Button { Text = text, AutoSize = width == 0, Width = width > 0 ? S(width) : 0, Height = S(30), Padding = new Padding(S(6), 0, S(6), 0), Margin = new Padding(S(3)) };
            b.Click += async (s, e) => await onClick(b);
            if (needsConn) needConnection.Add(b);
            return b;
        }

        private FlowLayoutPanel Bar(params Control[] controls)
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(S(4)) };
            bar.Controls.AddRange(controls);
            return bar;
        }

        /// <summary>Voegt een vullend control en daarboven (in volgorde) balken toe.</summary>
        private static void Stack(Control parent, Control fill, params Control[] tops)
        {
            if (fill != null) parent.Controls.Add(fill);
            for (int i = tops.Length - 1; i >= 0; i--) parent.Controls.Add(tops[i]);
        }

        private ListView MakeList(params (string Title, int Width)[] cols)
        {
            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, HideSelection = false };
            foreach (var c in cols) lv.Columns.Add(c.Title, c.Width < 0 ? -2 : S(c.Width));
            return lv;
        }

        // ---------------- Overzicht ----------------
        private TabPage BuildOverviewPage()
        {
            var page = new TabPage("Overzicht") { Padding = new Padding(S(6)) };
            var btnOvRefresh = Btn("Vernieuwen", b => RunAsync("Overzicht vernieuwen", RefreshOverviewAsync, b));
            ds2Capable.Add(btnOvRefresh);
            var bar = Bar(btnOvRefresh,
                Btn("VIN decoderen…", b => { DecodeVinManually(); return Task.CompletedTask; }, needsConn: false),
                Btn("Online opzoeken…", b => { LookupVinOnline(); return Task.CompletedTask; }, needsConn: false));
            lblMil = new Label { Dock = DockStyle.Top, Height = S(46), TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 13F, FontStyle.Bold) };

            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(0, S(6), 0, 0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var grpInfo = new GroupBox { Text = "Voertuig en adapter", Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            var kv = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true };
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(170)));
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            string[] keys = { "VIN (chassisnummer)", "Voertuig", "Regelmodule", "Kalibratie-ID", "OBD-norm", "Brandstoftype", "Protocol", "Adapter", "Verbinding", "Accuspanning", "Ondersteunde PID's" };
            foreach (var k in keys)
            {
                kv.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                kv.Controls.Add(new Label { Text = k + ":", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(S(2), S(6), S(2), S(2)) });
                var v = new Label { Text = "–", AutoSize = true, Margin = new Padding(S(2), S(6), S(2), S(2)), MaximumSize = new Size(S(420), 0) };
                kv.Controls.Add(v);
                info[k] = v;
            }
            grpInfo.Controls.Add(kv);

            grpReady = new GroupBox { Text = ReadyTitle, Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            lvReady = MakeList(("Monitor", 250), ("Status", 200));
            lblReadyNote = new Label { Dock = DockStyle.Bottom, Height = S(52), ForeColor = Color.DimGray, Text = ReadyNote };
            grpReady.Controls.Add(lvReady);
            grpReady.Controls.Add(lblReadyNote);

            table.Controls.Add(grpInfo, 0, 0);
            table.Controls.Add(grpReady, 1, 0);
            Stack(page, table, bar, lblMil);
            return page;
        }

        private GroupBox grpReady;
        private Label lblReadyNote;
        private const string ReadyTitle = "Keuringsgereedheid (readiness-monitors)";
        private const string ReadyNote = "Na het wissen van foutcodes staan alle monitors weer op 'niet gereed' totdat de auto een aantal ritten " +
                                         "heeft gemaakt. Bij een keuring of uitleesapparatuur kan dat als 'niet gereed' gezien worden.";

        /// <summary>Rechterkant van het Overzicht terug naar readiness (na DS2).</summary>
        private void ShowReadinessFrame()
        {
            grpReady.Text = ReadyTitle;
            lblReadyNote.Text = ReadyNote;
            SetColumnText(lvReady, 0, Lang.T("Monitor"));
            SetColumnText(lvReady, 1, Lang.T("Status"));
        }

        /// <summary>
        /// Kolomkop veilig wijzigen. Een ListView die net voor het eerst getekend wordt (pagina pas zichtbaar
        /// via het startscherm) weigert dat soms met "ColumnInfo kan niet worden ingesteld"; dan na het tekenen opnieuw.
        /// </summary>
        private static void SetColumnText(ListView lv, int col, string text)
        {
            if (col >= lv.Columns.Count || lv.Columns[col].Text == text) return;
            try { lv.Columns[col].Text = text; }
            catch (InvalidOperationException)
            {
                if (lv.IsHandleCreated)
                    lv.BeginInvoke(new Action(() => { try { lv.Columns[col].Text = text; } catch (InvalidOperationException) { } }));
            }
        }

        // ---------------- Foutcodes ----------------
        private TabPage BuildDtcPage()
        {
            var page = new TabPage("Foutcodes") { Padding = new Padding(S(6)) };
            var btnRead = Btn("Foutcodes lezen", b => RunAsync("Foutcodes lezen", ReadDtcsAsync, b));
            var btnClear = Btn("Foutcodes wissen…", b => RunAsync("Foutcodes wissen", ClearDtcsAsync, b));
            btnClear.ForeColor = Color.Firebrick;
            var btnFreeze = Btn("Freeze frame lezen", b => RunAsync("Freeze frame lezen", ReadFreezeFrameAsync, b));
            var btnExport = Btn("Rapport opslaan…", b => { ExportReport(); return Task.CompletedTask; }, needsConn: false);
            var bar = Bar(btnRead, btnClear, btnFreeze, btnExport);

            lvDtc = MakeList(("Code", 90), ("Type", 120), ("Systeem", 110), ("Omschrijving", 700));
            lvDtc.Font = new Font("Segoe UI", 10F);
            lvDtc.DoubleClick += (s, e) =>
            {
                if (lvDtc.SelectedItems.Count == 0 || lvDtc.SelectedItems[0].Tag == null) return;
                string code = lvDtc.SelectedItems[0].Text;
                try { Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(code + " foutcode")); } catch { }
            };

            grpFreeze = new GroupBox { Text = "Freeze frame (momentopname van de motor toen de storing ontstond)", Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            lvFreeze = MakeList(("Parameter", 330), ("Waarde", 110), ("Eenheid", 90));
            grpFreeze.Controls.Add(lvFreeze);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(lvDtc);
            split.Panel2.Controls.Add(grpFreeze);
            page.HandleCreated += (s, e) => { };
            split.SizeChanged += (s, e) => { if (split.Height > S(300) && split.SplitterDistance < S(150)) split.SplitterDistance = (int)(split.Height * 0.55); };

            lblDtcInfo = new Label
            {
                Dock = DockStyle.Bottom, Height = S(40), ForeColor = Color.DimGray,
                Text = "Opgeslagen = bevestigde storing (lampje aan).  In afwachting = 1× gezien, nog niet bevestigd.  " +
                       "Permanent = kan alleen door de auto zelf gewist worden.  Dubbelklik op een code om online te zoeken."
            };
            Stack(page, split, bar);
            page.Controls.Add(lblDtcInfo);
            return page;
        }

        // ---------------- Sondes & testresultaten (mode 05/06) ----------------
        private TabPage pageTests;
        private ListView lvTests;
        private Label lblTests;

        private TabPage BuildTestsPage()
        {
            var page = new TabPage("Sondes & tests") { Padding = new Padding(S(6)) };
            var bar = Bar(Btn("Testresultaten lezen", b => RunAsync("Testresultaten lezen", ReadTestsAsync, b)));
            lvTests = MakeList(("Monitor", 190), ("Test", 260), ("Waarde", 90), ("Min", 80), ("Max", 80), ("Eenheid", 80), ("Resultaat", 140), ("Bron", 80));
            foreach (int c in new[] { 2, 3, 4 }) lvTests.Columns[c].TextAlign = HorizontalAlignment.Right;
            lblTests = new Label
            {
                Dock = DockStyle.Top, Height = S(58), ForeColor = Color.DimGray, Padding = new Padding(S(4), S(2), S(4), 0),
                Text = "De motorcomputer test zelf onder het rijden de lambdasondes, de katalysator, de EVAP en meer. Hier zie je de laatste " +
                       "meetwaarden met de grenzen van de fabrikant: zo zie je slijtage voordat het motorlampje aangaat. Na het wissen van " +
                       "foutcodes of een losgekoppelde accu zijn de resultaten leeg tot de auto weer een rit heeft gemaakt."
            };
            Stack(page, lvTests, bar, lblTests);
            return page;
        }

        private async Task ReadTestsAsync()
        {
            lvTests.Items.Clear();
            var all = new List<TestResult>();
            byte? sensors = null;
            if (supported.Contains(0x13))
            {
                var d = await obd.ReadPidAsync(0x13);
                if (d != null && d.Length > 0) sensors = d[0];
            }
            all.AddRange(await ObdTests.ReadMode06Async(elm, SetStatus));
            if (!elm.IsCan) all.AddRange(await ObdTests.ReadMode05Async(elm, sensors, SetStatus));

            lvTests.BeginUpdate();
            foreach (var r in all)
            {
                var it = new ListViewItem(r.Monitor);
                it.SubItems.Add(r.Test);
                it.SubItems.Add(r.NoResult ? "–" : r.Value.ToString(r.Format));
                it.SubItems.Add(r.Min?.ToString(r.Format) ?? "–");
                it.SubItems.Add(r.Max?.ToString(r.Format) ?? "–");
                it.SubItems.Add(r.Unit);
                it.SubItems.Add(r.NoResult ? "nog geen meting" : r.Passed == null ? "–" : r.Passed.Value ? "✓ binnen grenzen" : "✗ buiten grenzen");
                if (r.NoResult) it.ForeColor = Color.Gray;
                it.SubItems.Add(r.Source);
                if (r.Passed == false) it.ForeColor = Color.Firebrick;
                else if (r.Passed == true) it.ForeColor = Color.DarkGreen;
                lvTests.Items.Add(it);
            }
            lvTests.EndUpdate();
            Lang.ApplyList(lvTests);

            int bad = all.Count(r => r.Passed == false);
            int none = all.Count(r => r.NoResult);
            string summary = all.Count == 0
                ? "Geen testresultaten: de auto biedt mode 05/06 niet aan, of de tests zijn nog niet uitgevoerd (rijd eerst een rit)."
                : bad == 0 ? $"{all.Count} testresultaten, allemaal binnen de grenzen."
                : $"{all.Count} testresultaten, waarvan {bad} buiten de grenzen.";
            if (none > 0) summary += $" ({none} nog zonder meting)";
            SetStatus(summary);
            Log("Testresultaten: " + summary);
            if (!elm.IsCan && all.Any(r => r.Source.StartsWith("06")))
                Log("Let op: bij oudere protocollen (K-line) gebruikt mode 06 een schaal van de fabrikant; vergelijk de waarde alleen met de grens.");
        }

        // ---------------- Alle modules ----------------
        private TabPage BuildModulesPage()
        {
            var page = new TabPage("Alle modules") { Padding = new Padding(S(6)) };
            var btnScan = Btn("Modules zoeken + lezen", b => RunAsync("Modules zoeken", ScanModulesAsync, b));
            btnScan.Font = new Font(Font, FontStyle.Bold);
            var btnRead = Btn("Foutcodes opnieuw lezen", b => RunAsync("Foutcodes van modules lezen", ReadModulesAsync, b));
            var btnClear = Btn("Wissen: geselecteerde module…", b => RunAsync("Module wissen", ClearModuleAsync, b));
            btnClear.ForeColor = Color.Firebrick;
            btnModStop = Btn("Stop", b => { modCts?.Cancel(); return Task.CompletedTask; }, needsConn: false);
            btnModStop.Enabled = false;
            pbModules = new ProgressBar { Width = S(200), Height = S(20), Margin = new Padding(S(10), S(8), 0, 0) };
            lblModProgress = new Label { AutoSize = true, Margin = new Padding(S(6), S(10), 0, 0), ForeColor = Color.DimGray };
            var btnInfo = Btn("Module-info…", b => RunAsync("Module-info lezen", ReadModuleInfoAsync, b));
            var btnName = Btn("Naam geven…", b => { RenameModule(); return Task.CompletedTask; }, needsConn: false);
            var bar = Bar(btnScan, btnRead, btnClear, btnInfo, btnName, btnModStop, pbModules, lblModProgress);

            cbProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(290), Margin = new Padding(S(3), S(6), 0, 0) };
            cbProfile.SelectedIndexChanged += (s, e) =>
            {
                if (CurrentProfile == null) return;
                lblProfile.Text = CurrentProfile.Description + (CurrentProfile.SourceFile != null ? "   (bestand: " + Path.GetFileName(CurrentProfile.SourceFile) + ")" : "");
                if (modules.Count > 0 && modules[0].Extended != CurrentProfile.IsBmw) { modules = new List<EcuModule>(); ShowModules(); }
            };
            chkQuickScan = new CheckBox { Text = "Snel: alleen bekende adressen", AutoSize = true, Margin = new Padding(S(12), S(9), 0, 0) };
            var btnProfFolder = Btn("Profielenmap…", b => { OpenProfileFolder(); return Task.CompletedTask; }, needsConn: false);
            var btnProfReload = Btn("Herladen", b => { LoadProfiles(); return Task.CompletedTask; }, needsConn: false);
            lblProfile = new Label { AutoSize = true, MaximumSize = new Size(S(1100), 0), ForeColor = Color.DimGray, Margin = new Padding(S(8), S(4), 0, S(4)) };
            profBar = Bar(Lbl("Profiel:"), cbProfile, btnProfFolder, btnProfReload);
            profInfo = Bar(lblProfile);
            bar.Controls.Add(chkQuickScan);
            bar.Controls.SetChildIndex(chkQuickScan, 1);
            chkSearchOnly = new CheckBox { Text = "Alleen zoeken (foutcodes later lezen)", AutoSize = true, Margin = new Padding(S(8), S(9), 0, 0) };
            new ToolTip().SetToolTip(chkSearchOnly, Lang.T("Eerst alleen kijken welke modules er zijn. Uitlezen doe je daarna met 'Foutcodes opnieuw lezen'."));
            bar.Controls.Add(chkSearchOnly);
            bar.Controls.SetChildIndex(chkSearchOnly, 2);
            LoadProfiles();
            foreach (var b in new Control[] { btnScan, btnRead, btnClear, btnInfo }) ds2Capable.Add(b);

            lvModules = MakeList(("Module", 250), ("Code", 110), ("Status", 170), ("Omschrijving", 620));
            lvModules.Font = new Font("Segoe UI", 10F);
            lvModules.ShowGroups = true;
            lvDs2 = BuildDs2List();

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = S(58), ForeColor = Color.DimGray,
                Text = "Zoekt alle regelmodules (motor, automaat, ABS, airbag, instrumentenpaneel, …) en leest hun foutcodes: via UDS, KWP2000 of OBD " +
                       "bij auto's met CAN-diagnose (meestal vanaf ±2008), en via DS2 bij oudere BMW's met een K+DCAN-kabel. Zoeken duurt ±1–2 minuten. " +
                       "Modulenamen zijn een indicatie. Toyota/Lexus van vóór ±2005: knippercodes in het tabblad 'Oudere auto's'."
            };
            var lists = new Panel { Dock = DockStyle.Fill };
            lists.Controls.Add(lvModules);
            lists.Controls.Add(lvDs2);
            Stack(page, lists, profBar, profInfo, bar);
            page.Controls.Add(note);
            ShowModules();
            ShowDs2Modules();
            return page;
        }

        private FlowLayoutPanel profBar, profInfo;

        private void LoadProfiles()
        {
            string prev = CurrentProfile?.Name;
            profiles = VehicleProfile.LoadAll(w => Log(w));
            cbProfile.Items.Clear();
            foreach (var p in profiles) cbProfile.Items.Add(p);
            int i = profiles.FindIndex(p => p.Name == prev);
            cbProfile.SelectedIndex = i >= 0 ? i : 0;
        }

        private void OpenProfileFolder()
        {
            try
            {
                string dir = VehicleProfile.EnsureFolder();
                Process.Start("explorer.exe", "\"" + dir + "\"");
                Msg.Show(this,
                    "In deze map staan de profielen als JSON-bestanden. Je kunt ze met Kladblok aanpassen of een kopie maken voor een ander merk:\n\n" +
                    "• \"modules\": adres → naam\n• \"foutcodes\": code → omschrijving (bv. \"480A14\": \"...\")\n" +
                    "• \"dids\": gegevens die 'Module-info' leest\n• \"vinBegin\": begin van het chassisnummer voor automatische keuze\n\n" +
                    "Klik daarna op 'Herladen'.\n\nMap: " + dir, "Profielen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { Msg.Show(this, "Kan de profielenmap niet openen: " + ex.Message, "Profielen"); }
        }

        /// <summary>Kiest automatisch een profiel op basis van het chassisnummer.</summary>
        private void SelectProfileForVin(string vin)
        {
            var p = VehicleProfile.ForVin(profiles, vin);
            if (p == null || p == CurrentProfile) return;
            cbProfile.SelectedItem = p;
            Log($"Profiel automatisch gekozen op basis van VIN: {p.Name}");
        }

        private async Task ReadModuleInfoAsync()
        {
            if (ds2 != null) { ShowDs2ModuleInfo(); return; }
            if (!(lvModules.SelectedItems.Count > 0 && lvModules.SelectedItems[0].Tag is EcuModule m))
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van een module.", "Module-info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<(string Name, string Value)> items = null;
            await RunModuleJobAsync(async (scanner, ct) => items = await scanner.ReadInfoAsync(m));
            if (items == null) return;
            string text = items.Count == 0
                ? "De module gaf geen identificatiegegevens terug."
                : string.Join("\r\n", items.Select(x => $"{x.Name}:  {x.Value}"));
            Log($"Module-info {m.Label}: " + text.Replace("\r\n", " | "));
            string part = items.FirstOrDefault(x => x.Name == "BMW-onderdeelnummer").Value;
            if (part == null)
            {
                Msg.Show(this, $"{m.Label}  [{m.Method ?? "?"}]\n\n{text}", "Module-info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var answer = Msg.Show(this, $"{m.Label}  [{m.Method ?? "?"}]\n\n{text}\n\nOnderdeelnummer online opzoeken? Zo kun je zien welke module dit is.",
                "Module-info", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes)
                try { Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString("BMW " + part.Replace(" ", ""))); } catch { }
        }

        /// <summary>Geeft de geselecteerde module een eigen naam; bewaard per profiel in modulenamen.txt.</summary>
        private void RenameModule()
        {
            if (lvDs2.Visible) { RenameDs2Module(); return; }
            if (!(lvModules.SelectedItems.Count > 0 && lvModules.SelectedItems[0].Tag is EcuModule m) || CurrentProfile == null)
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van een module.", "Naam geven", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string current = CurrentProfile.Modules.TryGetValue(m.Address, out var n) ? n : "";
            string name = Prompt("Naam geven",
                $"Naam voor module {m.AddressText} in profiel '{Lang.T(CurrentProfile.Name)}'.\n" +
                "Tip: met 'Module-info…' zie je het onderdeelnummer, dat je online kunt opzoeken.\nLeeg laten = eigen naam verwijderen.",
                current, vin: false);
            if (name == null) return;
            try { VehicleProfile.SaveUserName(CurrentProfile.Name, m.Address, name); }
            catch (Exception ex) { Msg.Show(this, "Opslaan mislukt: " + ex.Message, "Naam geven", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            string prof = CurrentProfile.Name;
            LoadProfiles();                                    // ingebouwde naam terug als de eigen naam leeg is
            var p = profiles.FirstOrDefault(x => x.Name == prof);
            if (p != null) cbProfile.SelectedItem = p;
            foreach (var mod in modules.Where(x => x.Extended == CurrentProfile.IsBmw)) mod.Name = CurrentProfile.ModuleName(mod.Address);
            ShowModules();
            if (currentVehicle != null && modules.Count > 0)
            {
                currentVehicle.Modules = modules.Select(GarageModule.From).ToList();
                SaveGarage();
            }
            Log($"Module {m.AddressText} heet nu: {m.Name}");
        }

        private bool CheckModulesSupported()
        {
            if (new ModuleScanner(elm, CurrentProfile).Supported) return true;
            Msg.Show(this,
                "Deze functie werkt alleen bij auto's met CAN-diagnose (11 bit).\n\n" +
                $"Jouw auto gebruikt: {elm.ProtocolName}.\n\n" +
                "Bij oudere auto's (zoals Toyota/Lexus van vóór ±2005) lees je ABS en airbag uit met knippercodes: " +
                "zie het tabblad 'Oudere auto's'.", "Alle modules", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private Progress<(int Done, int Total, string Text)> ModProgress() => new Progress<(int Done, int Total, string Text)>(p =>
        {
            pbModules.Maximum = Math.Max(1, p.Total);
            pbModules.Value = Math.Min(pbModules.Maximum, p.Done);
            lblModProgress.Text = p.Text;
        });

        private async Task RunModuleJobAsync(Func<ModuleScanner, CancellationToken, Task> job)
        {
            if (!CheckModulesSupported()) return;
            await StopLiveAsync();
            modCts = new CancellationTokenSource();
            btnModStop.Enabled = true;
            try { await job(new ModuleScanner(elm, CurrentProfile), modCts.Token); }
            catch (OperationCanceledException) { lblModProgress.Text = "Gestopt."; }
            finally
            {
                modCts = null;
                btnModStop.Enabled = false;
                ShowModules();
            }
        }

        private Task ScanModulesAsync() => ScanModulesCoreAsync(read: !chkSearchOnly.Checked);

        /// <summary>Modules zoeken; met <paramref name="read"/> ook meteen de foutcodes lezen.</summary>
        private Task ScanModulesCoreAsync(bool read) => ds2 != null ? ScanDs2Async(read) : RunModuleJobAsync(async (scanner, ct) =>
        {
            modules = await scanner.ScanAsync(chkQuickScan.Checked, ModProgress(), ct);
            ShowModules();
            Log($"Modules gevonden ({CurrentProfile.Name}): {modules.Count}" + (modules.Count > 0 ? " → " + string.Join(", ", modules.Select(m => m.AddressText)) : ""));
            if (!read)
            {
                // Alleen zoeken: foutcodes later met 'Foutcodes opnieuw lezen'. Modules wel onthouden, geen geschiedenisregel.
                lblModProgress.Text = Lang.T($"{modules.Count} module(s) gevonden – klik 'Foutcodes opnieuw lezen' om ze uit te lezen");
                await RememberModulesAsync(recordHistory: false);
                return;
            }
            if (modules.Count > 0) await scanner.ReadDtcsAsync(modules, ModProgress(), ct);
            LogModuleSummary();
            await RememberModulesAsync();
        });

        private Task ReadModulesAsync()
        {
            if (ds2 != null) return ReadDs2FaultsAsync();
            if (modules.Count == 0) return ScanModulesCoreAsync(read: true);   // nog niets gezocht: zoeken én lezen
            return RunModuleJobAsync(async (scanner, ct) =>
            {
                await scanner.ReadDtcsAsync(modules, ModProgress(), ct);
                LogModuleSummary();
                await RememberModulesAsync();
            });
        }

        private async Task RememberModulesAsync(bool recordHistory = true)
        {
            var v = currentVehicle;
            if (v == null || modules.Count == 0) return;
            v.Modules = modules.Select(GarageModule.From).ToList();
            if (string.IsNullOrEmpty(v.ProfileName) && CurrentProfile != null) v.ProfileName = CurrentProfile.Name;
            if (recordHistory && modules.Any(m => m.Read))
            {
                await RecordHistoryAsync("Alle modules", modules.SelectMany(m => m.Dtcs.Select(d => $"{m.AddressText}:{d.Code}")));
                var read = modules.Where(m => m.Read && m.Error == null).ToList();
                StoreLastFaults("Alle modules", read.Select(m => m.Label), ModuleFaults(read));
            }
            else SaveGarage();
        }

        private void LogModuleSummary()
        {
            int n = modules.Sum(m => m.Dtcs.Count);
            lblModProgress.Text = $"{modules.Count} module(s), {n} foutcode(s)";
            foreach (var m in modules.Where(m => m.Dtcs.Count > 0))
                Log($"{m.Label}: " + string.Join(", ", m.Dtcs.Select(d => d.Code)));
        }

        private async Task ClearModuleAsync()
        {
            if (ds2 != null) { await ClearDs2Async(); return; }
            if (!(lvModules.SelectedItems.Count > 0 && lvModules.SelectedItems[0].Tag is EcuModule m))
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van de module die je wilt wissen.", "Module wissen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool airbag = m.Name.Contains("Airbag");
            var answer = Msg.Show(this,
                $"Foutcodes wissen in module {m.Label}?\n\n" +
                (airbag ? "LET OP – airbagsysteem: wis alleen als de oorzaak is verholpen. Gaat het airbaglampje daarna niet uit, " +
                          "dan werkt de airbag mogelijk niet. Laat het dan nakijken.\n\n" : "") +
                "Zet het contact AAN, maar laat de motor UIT staan. Is de oorzaak niet opgelost, dan komt de code terug.",
                "Module wissen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            var choice = ConfirmWipeFinal(Lang.T("de foutcodes van module") + " " + Lang.T(m.Label));
            if (choice == WipeChoice.Cancel) return;

            await RunModuleJobAsync(async (scanner, ct) =>
            {
                // Eerst (opnieuw) lezen: nodig om op te slaan, en om de leesmethode te kennen als de module nog niet gelezen was.
                if (choice == WipeChoice.SaveAndWipe || m.Method == null)
                {
                    await scanner.ReadDtcsAsync(new[] { m }, ModProgress(), ct);
                    ShowModules();
                }
                if (choice == WipeChoice.SaveAndWipe && !await SaveFaultsBeforeWipeAsync($"Module {m.Label} – opgeslagen vóór wissen", ModuleFaults(new[] { m })))
                    return;
                var (ok, msg) = await scanner.ClearDtcsAsync(m);
                Log($"Wissen {m.Label}: {msg}");
                await scanner.ReadDtcsAsync(new[] { m }, ModProgress(), ct);
                StoreLastFaults("Alle modules", new[] { m.Label }, ModuleFaults(new[] { m }));
                ShowModules();
                Msg.Show(this, ok ? $"Module {m.Label}: foutcodes gewist." + (m.Dtcs.Count > 0 ? $"\n\nEr staan nog/weer {m.Dtcs.Count} code(s): de storing is waarschijnlijk nog aanwezig." : "")
                                         : $"Module {m.Label}: {msg}",
                    "Module wissen", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            });
        }

        private void ShowModules()
        {
            lvModules.BeginUpdate();
            lvModules.Items.Clear();
            lvModules.Groups.Clear();
            if (modules.Count == 0)
            {
                var it = new ListViewItem("—") { ForeColor = Color.DimGray };
                it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add("Nog geen modules gezocht. Klik op 'Modules zoeken + lezen'.");
                lvModules.Items.Add(it);
            }
            foreach (var m in modules)
            {
                string method = m.Method == null ? "" : $"   [{m.Method}]";
                string own = string.IsNullOrEmpty(m.SystemName) ? "" : "   (" + Lang.T("module zegt") + ": " + m.SystemName + ")";
                string count = !m.Read ? Lang.T("niet gelezen") : m.NoDtcMemory ? Lang.T("geen foutgeheugen") : m.Dtcs.Count + Lang.T(" foutcode(s)");
                var g = new ListViewGroup($"{m.Route}   {Lang.T(m.Name)}{own}{method}   –   {count}");
                lvModules.Groups.Add(g);
                if (!m.Read || m.Error != null || m.Dtcs.Count == 0)
                {
                    var it = new ListViewItem(m.Label, g) { Tag = m };
                    it.SubItems.Add("—");
                    it.SubItems.Add("");
                    it.SubItems.Add(!m.Read ? "Nog niet gelezen" : m.NoDtcMemory ? "Geen foutgeheugen: deze module kan geen foutcodes geven (geen storing)" : m.Error ?? "Geen foutcodes");
                    it.ForeColor = !m.Read || m.NoDtcMemory ? Color.DimGray : m.Error != null ? Color.DarkOrange : Color.DarkGreen;
                    lvModules.Items.Add(it);
                    continue;
                }
                foreach (var d in m.Dtcs)
                {
                    var it = new ListViewItem(m.Label, g) { Tag = m };
                    it.SubItems.Add(d.Code);
                    it.SubItems.Add(d.Status);
                    it.SubItems.Add(d.Description);
                    it.ForeColor = d.Status.Contains("bevestigd") || d.Status == "opgeslagen" ? Color.Firebrick : Color.DarkOrange;
                    lvModules.Items.Add(it);
                }
            }
            lvModules.EndUpdate();
            Lang.ApplyList(lvModules);
        }

        // ---------------- Oudere auto's (container) ----------------
        private TabPage BuildOlderCarsPage()
        {
            var page = new TabPage("Oudere auto's") { Padding = new Padding(S(4)) };
            var inner = new TabControl { Dock = DockStyle.Fill, Padding = new Point(S(12), S(4)) };
            inner.TabPages.Add(pageToyota = BuildToyotaPage());
            inner.TabPages.Add(pageBmw = BuildBmwPage());
            page.Controls.Add(inner);
            return page;
        }

        // ---------------- BMW DS2 (K+DCAN/KKL-kabel) ----------------
        // Verbinden gaat via de bovenbalk (Aansluiting: BMW DS2 of Automatisch); de modules staan in 'Alle modules'.
        private Ds2Client ds2;
        private bool ds2Demo;
        private List<Ds2Module> ds2Modules = new List<Ds2Module>();
        private ListView lvDs2;
        private readonly HashSet<Control> ds2Capable = new HashSet<Control>();

        private ListView BuildDs2List()
        {
            var lv = MakeList(("Adres", 55), ("Module", 260), ("Identificatie", 330), ("Foutgeheugen", 520));
            lv.Font = new Font("Segoe UI", 10F);
            lv.Visible = false;
            return lv;
        }

        private const string Ds2NotFoundTips =
            "• BMW met ronde 20-polige stekker of tot ±2006: K+DCAN- of KKL-kabel, het schuifje van de kabel op K-line, contact AAN.\n" +
            "• Een K+DCAN-kabel in de D-CAN-stand (BMW vanaf ±2007) wordt niet ondersteund: gebruik daarvoor een OBD-2-adapter zoals vLinker of OBDLink.";

        /// <summary>Zoekt op de gegeven poorten (FTDI eerst) een DS2-kabel met een antwoordende auto.</summary>
        private Ds2SerialPort FindDs2(List<PortItem> ports)
        {
            foreach (var p in ports.OrderByDescending(p => (p.Friendly ?? "").IndexOf("USB Serial", StringComparison.OrdinalIgnoreCase) >= 0 || (p.Friendly ?? "").IndexOf("FTDI", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var d = Ds2SerialPort.Detect(p.Port, SetStatus);
                if (d != null) return d;
            }
            return null;
        }

        /// <summary>Maakt een geopende DS2-kabel (of de DS2-simulator) de actieve verbinding en zoekt de modules.</summary>
        private async Task ConnectDs2Async(IDs2Port port)
        {
            ds2 = new Ds2Client(port);
            ds2Demo = port is Ds2Simulator;
            ds2.Traffic += OnTraffic;
            ds2Modules = new List<Ds2Module>();
            Ds2.UserNames = VehicleProfile.LoadUserNames(Ds2.UserNamesProfile);
            string found = (port as Ds2SerialPort)?.PortName;
            if (found != null)
            {
                int fi = cbPort.Items.Cast<object>().ToList().FindIndex(o => (o as PortItem)?.Port == found);
                if (fi >= 0) cbPort.SelectedIndex = fi;
            }
            UpdateConnectionUi();
            SaveSettings();
            Log("Verbonden via BMW DS2: " + ds2.Description);
            ShowDs2Overview();
            ShowDs2Modules();
            tabs.SelectedTab = pageModules;
            await RunAsync("Modules zoeken", ScanModulesAsync);
        }

        /// <summary>Vult het Overzicht met wat DS2 over de auto vertelt (modules, onderdeelnummers, productiedatums).</summary>
        private void ShowDs2Overview()
        {
            if (ds2 == null) return;
            foreach (var l in info.Values) l.Text = "–";
            var v = currentVehicle;
            info["VIN (chassisnummer)"].Text = !string.IsNullOrEmpty(v?.Vin) ? v.Vin + "  (uit 'Mijn auto's')"
                : "(niet via DS2 – vul het in met 'VIN decoderen…')";
            string built = Ds2.BuildEstimate(ds2Modules);
            string car = v?.DisplayName ?? (ds2Modules.Count > 0 ? "BMW" : "–");
            if (v != null && !string.IsNullOrEmpty(v.Vin)) { var vi = VinDecoder.Decode(v.Vin); if (vi.Valid && vi.Summary != car) car += "   (" + vi.Summary + ")"; }
            info["Voertuig"].Text = car + (built != null ? $"\ngebouwd ±{built} (afgeleid uit de productiedatum van de modules)" : "");
            var dme = ds2Modules.FirstOrDefault(m => m.Address == 0x12);
            info["Regelmodule"].Text = dme == null ? "–" : Lang.T(dme.Name) + (dme.Part != null ? $" – onderdeelnr. {dme.Part}" : "");
            info["OBD-norm"].Text = "geen OBD-2-diagnose (BMW DS2)";
            info["Protocol"].Text = "BMW DS2 (K-line, 9600 baud)";
            info["Adapter"].Text = ds2Demo ? "Demo-modus" : "K+DCAN- of KKL-kabel";
            info["Verbinding"].Text = ds2.Description;
            info["Ondersteunde PID's"].Text = ds2Modules.Count > 0 ? $"– (DS2: {ds2Modules.Count} modules, zie 'Alle modules')" : "–";

            bool read = ds2Modules.Any(m => m.HasFaults != null);
            int bad = ds2Modules.Count(m => m.HasFaults == true);
            lblMil.Text = !read ? "BMW DS2: het foutgeheugen staat per module in 'Alle modules'"
                : bad > 0 ? $"⚠  BMW DS2: {bad} van {ds2Modules.Count} modules met fouten – details in 'Alle modules'"
                : $"✓  BMW DS2: geen fouten in {ds2Modules.Count} modules";
            lblMil.BackColor = !read ? Color.FromArgb(225, 235, 248) : bad > 0 ? Color.FromArgb(255, 228, 225) : Color.FromArgb(225, 245, 225);
            lblMil.ForeColor = !read ? Color.FromArgb(0, 70, 140) : bad > 0 ? Color.Firebrick : Color.DarkGreen;

            // Rechts: de modules in plaats van readiness (bestaat niet bij DS2).
            grpReady.Text = $"Regelmodules (BMW DS2) – {ds2Modules.Count}";
            lblReadyNote.Text = "De datum is de productieweek van de module. Een duidelijk latere datum dan de rest wijst meestal op een vervangen module.";
            SetColumnText(lvReady, 0, Lang.T("Module"));
            SetColumnText(lvReady, 1, Lang.T("Status"));
            lvReady.BeginUpdate();
            lvReady.Items.Clear();
            foreach (var m in ds2Modules)
            {
                var it = new ListViewItem(Lang.T(m.Label));
                // Eerst de status vertalen, dan pas de datum erbij (anders vertaalt de motor losse woorden).
                string st = Lang.T(m.HasFaults == true ? "fouten" : m.HasFaults == false ? "geen fouten" : "foutgeheugen niet gelezen");
                if (m.ProdText != null) st += "  ·  " + m.ProdText + (Ds2.LikelyReplaced(m, ds2Modules) ? " " + Lang.T("(later vervangen?)") : "");
                it.SubItems.Add(st);
                it.ForeColor = m.HasFaults == true ? Color.Firebrick : m.HasFaults == false ? Color.DarkGreen : Color.DimGray;
                lvReady.Items.Add(it);
            }
            lvReady.EndUpdate();
        }

        private async Task RunDs2JobAsync(Func<CancellationToken, Task> job)
        {
            if (ds2 == null) return;
            modCts = new CancellationTokenSource();
            btnModStop.Enabled = true;
            try { await job(modCts.Token); }
            catch (OperationCanceledException) { lblModProgress.Text = Lang.T("Gestopt."); }
            finally
            {
                modCts = null;
                btnModStop.Enabled = false;
                ShowDs2Modules();
                ShowDs2Overview();
            }
        }

        private Task ScanDs2Async(bool read) => RunDs2JobAsync(async ct =>
        {
            var addrs = chkQuickScan.Checked
                ? Ds2.Modules.Keys.Concat(Ds2.UserNames.Keys.Where(k => k <= 0xFF).Select(k => (byte)k)).Distinct().OrderBy(a => a).ToList()
                : Enumerable.Range(0, 256).Select(i => (byte)i).ToList();
            ds2Modules = await ds2.ScanAsync(addrs, ModProgress(), ct);
            ShowDs2Modules();
            Log($"DS2 modules gevonden: {ds2Modules.Count}" + (ds2Modules.Count > 0 ? " → " + string.Join(", ", ds2Modules.Select(m => m.Address.ToString("X2"))) : ""));
            if (ds2Modules.Count == 0)
            {
                lblModProgress.Text = Lang.T("Geen modules gevonden. Contact aan? Staat het schuifje van de kabel op K-line?");
                return;
            }
            if (read) await ReadDs2FaultsCoreAsync(ct);
            else lblModProgress.Text = Lang.T($"{ds2Modules.Count} module(s) gevonden – klik 'Foutcodes opnieuw lezen' om ze uit te lezen");
            await IdentifyDs2VehicleAsync();
        });

        private Task ReadDs2FaultsAsync()
        {
            if (ds2Modules.Count == 0) return ScanDs2Async(read: true);
            return RunDs2JobAsync(async ct =>
            {
                await ReadDs2FaultsCoreAsync(ct);
                await RecordDs2HistoryAsync();
            });
        }

        private async Task ReadDs2FaultsCoreAsync(CancellationToken ct)
        {
            for (int i = 0; i < ds2Modules.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                pbModules.Maximum = ds2Modules.Count;
                pbModules.Value = i;
                lblModProgress.Text = Lang.T("Foutgeheugen lezen: ") + Lang.T(ds2Modules[i].Label);
                await ds2.ReadFaultsAsync(ds2Modules[i]);
                ShowDs2Modules();
            }
            pbModules.Value = pbModules.Maximum;
            int n = ds2Modules.Count(m => m.HasFaults == true);
            lblModProgress.Text = Lang.T($"{ds2Modules.Count} module(s), {n} met fouten");
            foreach (var m in ds2Modules) Log($"DS2 {m.Label}: {m.Faults}");
        }

        /// <summary>Herkent de BMW in 'Mijn auto's' aan het onderdeelnummer van de motor (of EWS), of slaat hem nieuw op.</summary>
        private async Task IdentifyDs2VehicleAsync()
        {
            string Part(byte a) => ds2Modules.FirstOrDefault(x => x.Address == a)?.Part;
            string key = Part(0x12) ?? Part(0x44) ?? ds2Modules.Select(m => m.Part).FirstOrDefault(p => p != null);
            if (key == null) return;
            lastFingerprint = "DS2|" + key.Replace(" ", "");
            var v = garage.FindByFingerprint(lastFingerprint);
            bool isNew = v == null;
            if (isNew)
            {
                string dme = Part(0x12);
                v = new GarageVehicle
                {
                    Name = ds2Demo ? "Demo-BMW (DS2-simulator)" : "BMW" + (dme != null ? $" (DS2, motor {dme})" : " (DS2)"),
                    Make = "BMW", Fingerprint = lastFingerprint
                };
                garage.Vehicles.Add(v);
            }
            v.Protocol = "DS2";
            v.ProtocolName = "BMW DS2 (K-line)";
            v.LastSeen = DateTime.Now;
            currentVehicle = v;
            SaveGarage();
            Log(isNew ? $"Nieuwe auto opgeslagen in 'Mijn auto's': {v.DisplayName}" : $"Bekende auto herkend: {v.DisplayName}");
            info["Voertuig"].Text = v.DisplayName;
            FillGarageList(v);
            await RecordDs2HistoryAsync();
        }

        private Task RecordDs2HistoryAsync()
        {
            if (!ds2Modules.Any(m => m.HasFaults != null)) return Task.CompletedTask;   // nog niets gelezen: geen geschiedenisregel
            var read = ds2Modules.Where(m => m.HasFaults != null).ToList();
            StoreLastFaults("BMW DS2", read.Select(m => m.Label), Ds2Faults(read));
            return RecordHistoryAsync("BMW DS2", ds2Modules.Where(m => m.HasFaults == true).Select(m => $"{m.Address:X2}: {m.Faults}"));
        }

        private Task ClearDs2Async()
        {
            if (!(lvDs2.SelectedItems.Count > 0 && lvDs2.SelectedItems[0].Tag is Ds2Module m))
            {
                Msg.Show(this, "Klik eerst in de lijst op de module die je wilt wissen.", "Foutgeheugen wissen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return Task.CompletedTask;
            }
            bool airbag = m.Address == 0xA4;
            if (Msg.Show(this, $"Foutgeheugen wissen van {m.Label}?\n\n" +
                    (airbag ? "LET OP – airbagsysteem: wis alleen als de oorzaak is verholpen. Gaat het airbaglampje daarna niet uit, dan werkt de airbag mogelijk niet. Laat het dan nakijken.\n\n" : "") +
                    "Contact AAN, motor UIT. Is de oorzaak niet opgelost, dan komt de fout terug.",
                    "Foutgeheugen wissen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return Task.CompletedTask;
            var choice = ConfirmWipeFinal(Lang.T("het foutgeheugen van module") + " " + Lang.T(m.Label));
            if (choice == WipeChoice.Cancel) return Task.CompletedTask;
            return RunDs2JobAsync(async ct =>
            {
                if (choice == WipeChoice.SaveAndWipe)
                {
                    await ds2.ReadFaultsAsync(m);   // actueel foutgeheugen (ruwe data) opslaan
                    var faults = Ds2Faults(new[] { m });
                    if (faults.Count == 0) faults.Add(new SavedFault { Date = DateTime.Now, Source = "BMW DS2", Module = m.Label, Code = "—", Description = m.Faults });
                    if (!await SaveFaultsBeforeWipeAsync($"BMW DS2 {m.Label} – opgeslagen vóór wissen", faults)) return;
                }
                var (ok, msg) = await ds2.ClearFaultsAsync(m);
                Log($"DS2 wissen {m.Label}: {msg}");
                await ds2.ReadFaultsAsync(m);
                StoreLastFaults("BMW DS2", new[] { m.Label }, Ds2Faults(new[] { m }));
                ShowDs2Modules();
                await RecordHistoryAsync("BMW DS2 – gewist", new[] { $"{m.Address:X2}: {m.Faults}" });
                Msg.Show(this, ok ? $"{m.Label}: foutgeheugen gewist." : $"{m.Label}: {msg}", "Foutgeheugen wissen",
                    MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            });
        }

        private void ShowDs2ModuleInfo()
        {
            if (!(lvDs2.SelectedItems.Count > 0 && lvDs2.SelectedItems[0].Tag is Ds2Module m))
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van een module.", "Module-info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string text = $"Identificatie: {m.Ident}\nFoutgeheugen: {Lang.T(m.Faults)}";
            if (m.Part == null)
            {
                Msg.Show(this, $"{m.Label}  [DS2]\n\n{text}", "Module-info", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var answer = Msg.Show(this, $"{m.Label}  [DS2]\n\nBMW-onderdeelnummer: {m.Part}\n{text}\n\nOnderdeelnummer online opzoeken? Zo kun je zien welke module dit is.",
                "Module-info", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes)
                try { Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString("BMW " + m.Part.Replace(" ", ""))); } catch { }
        }

        private void RenameDs2Module()
        {
            if (!(lvDs2.SelectedItems.Count > 0 && lvDs2.SelectedItems[0].Tag is Ds2Module m))
            {
                Msg.Show(this, "Klik eerst in de lijst op een regel van een module.", "Naam geven", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string current = Ds2.UserNames.TryGetValue(m.Address, out var u) ? u : Ds2.Modules.TryGetValue(m.Address, out var n) ? n : "";
            string name = Prompt("Naam geven",
                $"Naam voor module {m.Address:X2} in profiel '{Ds2.UserNamesProfile}'.\n" +
                "Tip: met 'Module-info…' zie je het onderdeelnummer, dat je online kunt opzoeken.\nLeeg laten = eigen naam verwijderen.",
                current, vin: false);
            if (name == null) return;
            try { VehicleProfile.SaveUserName(Ds2.UserNamesProfile, m.Address, name); }
            catch (Exception ex) { Msg.Show(this, "Opslaan mislukt: " + ex.Message, "Naam geven", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Ds2.UserNames = VehicleProfile.LoadUserNames(Ds2.UserNamesProfile);
            ShowDs2Modules();
            Log($"Module {m.Address:X2} heet nu: {m.Name}");
        }

        private void ShowDs2Modules()
        {
            lvDs2.BeginUpdate();
            lvDs2.Items.Clear();
            foreach (var m in ds2Modules)
            {
                var it = new ListViewItem(m.Address.ToString("X2")) { Tag = m };
                it.SubItems.Add(Lang.T(m.Name));
                it.SubItems.Add(Lang.T(m.Ident));
                it.SubItems.Add(Lang.T(m.Faults));
                it.ForeColor = m.HasFaults == true ? Color.Firebrick : m.HasFaults == false ? Color.DarkGreen : Color.Black;
                lvDs2.Items.Add(it);
            }
            if (ds2Modules.Count == 0)
            {
                var it = new ListViewItem("—") { ForeColor = Color.DimGray };
                it.SubItems.Add(""); it.SubItems.Add("");
                it.SubItems.Add(Lang.T(ds2 == null ? "Niet verbonden via BMW DS2." : "Nog niet gezocht. Klik op 'Modules zoeken + lezen'."));
                lvDs2.Items.Add(it);
            }
            lvDs2.EndUpdate();
        }

        /// <summary>Toont in 'Alle modules' de DS2-lijst of de gewone modulelijst.</summary>
        private void UpdateModulesMode()
        {
            if (lvDs2 == null) return;
            bool showDs2 = ds2 != null || (obd == null && ds2Modules.Count > 0 && modules.Count == 0);
            lvDs2.Visible = showDs2;
            lvModules.Visible = !showDs2;
            profBar.Visible = profInfo.Visible = !showDs2;
        }

        // ---------------- BMW met ronde 20-polige stekker ----------------
        private TabPage BuildBmwPage()
        {
            var page = new TabPage("BMW (ronde 20-polige stekker, ±1987–2000)") { Padding = new Padding(S(6)) };

            var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, Font = new Font("Segoe UI", 10F), TabStop = false };
            txt.GotFocus += (s, e) => BeginInvoke(new Action(() => txt.Select(0, 0)));
            page.Enter += (s, e) => txt.Select(0, 0);
            txt.Text = string.Join("\r\n", new[]
            {
                "BMW MET RONDE 20-POLIGE DIAGNOSESTEKKER (bv. E39 tot ±2000, E38, E36, E34)",
                "Deze BMW's hebben een ronde stekker in de motorruimte. De regelmodules praten daar BMW's eigen taal 'DS2'.",
                "Een ELM327 of OBDLink kan geen DS2 spreken: de chip ondersteunt die snelheid en dataformaat niet.",
                "Dat is een beperking van de adapter, niet van deze app.",
                "",
                "WAT WEL KAN: DE MOTOR VIA GEWONE OBD-2",
                "Veel motorregelingen uit die tijd (bv. Siemens MS41 bij de M52-zescilinder, Bosch ME7.2 bij de V8)",
                "verstaan óók de gewone OBD-2-taal, ook bij Europese auto's zonder OBD-2-stekker in het interieur.",
                "Lukt dat, dan werken de tabbladen Overzicht, Foutcodes en Live data gewoon voor de motor.",
                "",
                "1. Draai de dop van de ronde stekker in de motorruimte, zet je 20→16-verloopstuk erop en steek de adapter erin.",
                "2. Contact AAN (of motor draaien).",
                "3. Klik rechts op 'Protocol: ISO 9141-2' en daarna bovenaan op Verbinden.",
                "4. Lukt het niet? Probeer protocol 'Automatisch', en daarna 4 en 5 (KWP).",
                "5. Nog steeds geen antwoord? Bij sommige motorregelingen loopt de motorlijn via pin 17 (TxD II)",
                "   in plaats van pin 20. Niet elk verloopstuk verbindt pin 17 door: controleer dat.",
                "",
                "WAT NIET KAN MET EEN ELM327 / OBDLINK",
                "ABS/ASC/DSC, airbag, instrumentenpaneel (IKE), automaat (EGS), klimaat, lichtmodule, ...: die praten alleen DS2.",
                "Daarvoor heb je een USB-kabel met FTDI-chip nodig (vaak 'K+DCAN-kabel' genoemd, schuifje op K-line).",
                "Kies bovenaan bij Aansluiting 'BMW DS2' of 'Automatisch' en klik op Verbinden: de modules verschijnen in 'Alle modules'.",
                "",
                "SERVICE-INDICATOR RESETTEN (E39)",
                "1. Sleutel op stand 0 (contact uit).",
                "2. Houd de resetknop van de dagteller (links in het instrumentenpaneel) ingedrukt en draai de sleutel naar stand 1.",
                "3. Blijf ±5 s drukken tot 'OIL SERVICE' of 'INSPECTION' verschijnt met 'RESET' of 'RE'.",
                "4. Laat los en druk binnen 5 s opnieuw ±5 s in tot 'RESET' knippert.",
                "5. Druk nog een keer kort in terwijl het knippert: de teller wordt gereset.",
                "Werkt dit niet, dan heeft jouw instrumentenpaneel een andere procedure: kijk in het instructieboekje.",
                "",
                "LET OP: de pinbezetting en procedures zijn gebaseerd op algemene BMW-gegevens en kunnen per model en bouwjaar",
                "afwijken. Meet bij twijfel na voordat je iets doorverbindt."
            });

            var right = new Panel { Dock = DockStyle.Right, Width = S(440), Padding = new Padding(S(8), 0, 0, 0) };
            var grpPins = new GroupBox { Text = "Ronde 20-polige stekker – belangrijkste pinnen", Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            var lvPins = MakeList(("Pin", 40), ("Functie", 265), ("Naar OBD-2-pin", 105));
            foreach (var (pin, func, obd2) in new[]
            {
                ("1", "Toerentalsignaal (TD)", "–"),
                ("7", "Service-interval reset (SIA)", "–"),
                ("14", "+12 V accu (KL30)", "16"),
                ("15", "RxD / L-lijn", "15"),
                ("16", "+12 V contact (KL15)", "–"),
                ("17", "TxD II (motorregeling, sommige modellen)", "verschilt"),
                ("19", "Massa (KL31)", "4 en 5"),
                ("20", "TxD / K-lijn (DS2, alle modules)", "7"),
            })
            {
                var it = new ListViewItem(pin);
                it.SubItems.Add(func);
                it.SubItems.Add(obd2);
                if (pin == "20" || pin == "17") it.ForeColor = Color.FromArgb(200, 100, 0);
                lvPins.Items.Add(it);
            }
            var pinNote = new Label { Dock = DockStyle.Bottom, Height = S(48), ForeColor = Color.DimGray, Text = "De doorverbinding hangt af van je verloopstuk. Pin 14 is altijd +12 V: niet kortsluiten." };
            grpPins.Controls.Add(lvPins);
            grpPins.Controls.Add(pinNote);

            var btnProto = Btn("Protocol: ISO 9141-2", b =>
            {
                if (obd != null) { Msg.Show(this, "Verbreek eerst de huidige verbinding.", "Protocol", MessageBoxButtons.OK, MessageBoxIcon.Information); return Task.CompletedTask; }
                cbProtocol.SelectedIndex = 3;
                SetStatus("Protocol ingesteld op ISO 9141-2. Klik op Verbinden.");
                return Task.CompletedTask;
            }, needsConn: false);
            var protoBar = Bar(btnProto, new Label { Text = "zet het protocol klaar voor de motor", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(S(4), S(10), 0, 0) });

            right.Controls.Add(grpPins);
            right.Controls.Add(protoBar);
            page.Controls.Add(txt);
            page.Controls.Add(right);
            return page;
        }

        // ---------------- Lexus / Toyota ----------------
        private TabPage BuildToyotaPage()
        {
            var page = new TabPage("Lexus / Toyota (±1998–2005)") { Padding = new Padding(S(6)) };

            var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, Font = new Font("Segoe UI", 10F), TabStop = false };
            txt.GotFocus += (s, e) => BeginInvoke(new Action(() => txt.Select(0, 0)));
            page.Enter += (s, e) => txt.Select(0, 0);
            txt.Text = string.Join("\r\n", new[]
            {
                "ABS, VSC EN AIRBAG UITLEZEN BIJ TOYOTA/LEXUS (±1998–2005) – ZONDER SCANNER",
                "Bij deze auto's praten ABS en airbag niet via de gewone OBD-2-taal. Je leest ze uit met knippercodes:",
                "je verbindt twee pinnen in de OBD-stekker en het waarschuwingslampje knippert de code.",
                "Nodig: een stukje draad of een paperclip. Haal eerst de OBD-adapter uit de stekker.",
                "",
                "ABS / VSC UITLEZEN",
                "1. Contact UIT.",
                "2. Verbind pin 13 (TC) met pin 4 (CG) – zie de tekening rechts.",
                "3. Contact AAN (motor niet starten).",
                "4. Na een paar seconden knippert het ABS-lampje (bij VSC mogelijk ook het VSC-/sliplampje).",
                "   • Geen storing: snel en gelijkmatig knipperen (±2× per seconde), steeds door.",
                "   • Storing: eerst de tientallen, korte pauze (±1,5 s), dan de eenheden.",
                "     Voorbeeld: 3× knipperen – pauze – 2× knipperen = code 32.",
                "     Tussen codes zit een langere pauze (±4 s). De reeks herhaalt zich.",
                "5. Vul de code rechts in en klik op Opzoeken.",
                "",
                "ABS-CODES WISSEN",
                "1. Laat de draad TC–CG zitten en zet het contact AAN.",
                "2. Trap het rempedaal minstens 8× in binnen 5 seconden.",
                "3. Het lampje toont nu het 'geen storing'-patroon. Contact UIT en draad verwijderen.",
                "4. Contact AAN: het ABS-lampje moet na een paar seconden uit gaan. Komt de code terug, dan is de storing er nog.",
                "",
                "AIRBAG (SRS) UITLEZEN",
                "1. Contact AAN en wacht ±20 seconden.",
                "2. Verbind pin 13 (TC) met pin 4 (CG).",
                "3. Het airbaglampje knippert de code(s), op dezelfde manier als bij ABS.",
                "Airbagcodes wissen kan niet met alleen een draadje: na herstel gaat de code soms vanzelf weg,",
                "anders is Techstream of een garage nodig.",
                "VEILIGHEID: accu los en minstens 90 seconden wachten voordat je aan airbag- of stuurstekkers komt.",
                "Meet nooit met een multimeter of testlampje aan een airbag of gordelspanner.",
                "",
                "VERWIJDER NA AFLOOP ALTIJD DE DRAAD TUSSEN TC EN CG.",
                "",
                "MOTORSTORINGSLAMPJE (CHECK ENGINE)",
                "Lees en wis je gewoon met deze app (tabblad Foutcodes): dat gaat wél via OBD-2.",
                "",
                "ONDERHOUDSLAMPJE ('MAINT REQD') RESETTEN",
                "1. Contact AAN, zet het display op de totale kilometerstand (ODO, niet TRIP).",
                "2. Contact UIT.",
                "3. Houd de knop van de dagteller ingedrukt en zet het contact AAN.",
                "4. Blijf drukken tot het lampje uit is / de teller op nul springt.",
                "Werkt dit niet, kijk dan in het instructieboekje: de procedure verschilt soms per bouwjaar.",
                "",
                "LET OP: deze procedures en codes zijn gebaseerd op algemene Toyota/Lexus-gegevens uit die periode en",
                "zijn indicatief. Controleer bij twijfel het werkplaatshandboek van jouw model.",
                "Eigen codes toevoegen of verbeteren: maak naast de .exe een bestand 'toyota_knippercodes.csv' met",
                "regels als   ABS;32;omschrijving   of   SRS;14;omschrijving"
            });

            var right = new Panel { Dock = DockStyle.Right, Width = S(460), Padding = new Padding(S(8), 0, 0, 0) };
            var pin = new Panel { Dock = DockStyle.Top, Height = S(230), BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            pin.Paint += (s, e) => DrawDlc(e.Graphics, pin.ClientRectangle);
            pin.Resize += (s, e) => pin.Invalidate();

            var grp = new GroupBox { Text = "Knippercode opzoeken", Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            cbBlinkSystem = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(140) };
            cbBlinkSystem.Items.AddRange(ToyotaBlinkCodes.Systems);
            cbBlinkSystem.SelectedIndex = 0;
            cbBlinkSystem.SelectedIndexChanged += (s, e) => { FillBlinkList(); LookupBlink(); };
            numBlink = new NumericUpDown { Minimum = 11, Maximum = 99, Value = 11, Width = S(60), Margin = new Padding(S(3), S(7), 0, 0) };
            numBlink.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LookupBlink(); } };
            var btnLookup = Btn("Opzoeken", b => { LookupBlink(); return Task.CompletedTask; }, needsConn: false);
            var lookBar = Bar(cbBlinkSystem, Lbl("Code:"), numBlink, btnLookup);
            lblBlinkResult = new Label { Dock = DockStyle.Top, Height = S(60), Font = new Font("Segoe UI", 10.5F, FontStyle.Bold), Padding = new Padding(S(4)) };
            lvBlink = MakeList(("Code", 55), ("Betekenis (indicatief)", 340));
            lvBlink.SelectedIndexChanged += (s, e) =>
            {
                if (lvBlink.SelectedItems.Count > 0 && int.TryParse(lvBlink.SelectedItems[0].Text, out int c)) { numBlink.Value = c; LookupBlink(); }
            };
            Stack(grp, lvBlink, lookBar, lblBlinkResult);
            right.Controls.Add(grp);
            right.Controls.Add(pin);

            page.Controls.Add(txt);
            page.Controls.Add(right);
            FillBlinkList();
            return page;
        }

        private void FillBlinkList()
        {
            lvBlink.BeginUpdate();
            lvBlink.Items.Clear();
            foreach (var (code, text) in ToyotaBlinkCodes.All(cbBlinkSystem.Text))
            {
                var it = new ListViewItem(code.ToString());
                it.SubItems.Add(text);
                lvBlink.Items.Add(it);
            }
            lvBlink.EndUpdate();
            Lang.ApplyList(lvBlink);
        }

        private void LookupBlink()
        {
            int code = (int)numBlink.Value;
            string t = ToyotaBlinkCodes.Lookup(cbBlinkSystem.Text, code);
            lblBlinkResult.ForeColor = t == null ? Color.DarkOrange : Color.Firebrick;
            lblBlinkResult.Text = t == null
                ? $"Code {code}: niet in de lijst. Controleer het werkplaatshandboek van jouw model."
                : $"Code {code}: {t}";
        }

        /// <summary>Tekent de 16-polige OBD-stekker (DLC3) met TC en CG gemarkeerd.</summary>
        private void DrawDlc(Graphics g, Rectangle area)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            using (var title = new Font("Segoe UI", 9.5F, FontStyle.Bold))
                g.DrawString(Lang.T("OBD-stekker in de auto (DLC3), vooraanzicht"), title, Brushes.Black, S(8), S(6));

            float w = Math.Min(area.Width - S(40), S(400)), h = S(100);
            float x0 = (area.Width - w) / 2f, y0 = S(34);
            float inset = w * 0.08f;
            var shape = new[] { new PointF(x0, y0), new PointF(x0 + w, y0), new PointF(x0 + w - inset, y0 + h), new PointF(x0 + inset, y0 + h) };
            using (var fill = new SolidBrush(Color.FromArgb(60, 60, 66))) g.FillPolygon(fill, shape);

            float pinW = S(22), pinH = S(30);
            using (var f = new Font("Segoe UI", 8F, FontStyle.Bold))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int row = 0; row < 2; row++)
                {
                    float rowW = w - 2 * inset - S(10) - (row == 1 ? inset * 0.4f : 0);
                    float startX = x0 + (w - rowW) / 2f;
                    float y = y0 + S(10) + row * (pinH + S(12));
                    for (int i = 0; i < 8; i++)
                    {
                        int n = row * 8 + i + 1;
                        float cx = startX + rowW * (i + 0.5f) / 8f;
                        var r = new RectangleF(cx - pinW / 2, y, pinW, pinH);
                        Color c = n == 4 ? Color.FromArgb(40, 170, 70) : n == 13 ? Color.FromArgb(245, 140, 20) : Color.FromArgb(200, 200, 205);
                        using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
                        g.DrawString(n.ToString(), f, n == 4 || n == 13 ? Brushes.White : Brushes.Black, r, fmt);
                    }
                }
            }

            float ly = y0 + h + S(12);
            using (var f = new Font("Segoe UI", 9F))
            using (var green = new SolidBrush(Color.FromArgb(40, 170, 70)))
            using (var orange = new SolidBrush(Color.FromArgb(245, 140, 20)))
            {
                g.FillRectangle(orange, S(14), ly + S(3), S(12), S(12));
                g.DrawString(Lang.T("Pin 13 = TC (diagnose)"), f, Brushes.Black, S(30), ly);
                g.FillRectangle(green, S(200), ly + S(3), S(12), S(12));
                g.DrawString(Lang.T("Pin 4 = CG (massa)"), f, Brushes.Black, S(216), ly);
                g.DrawString(Lang.T("Verbind 13 met 4 met een draadje. Pin 16 = +12 V: daar NIET aankomen."), f, Brushes.DimGray, S(14), ly + S(22));
                g.DrawString(Lang.T("Brede rij boven: pin 1–8, onder: 9–16. De nummers staan vaak"), f, Brushes.DimGray, S(14), ly + S(42));
                g.DrawString(Lang.T("klein op de stekker gedrukt: controleer die even."), f, Brushes.DimGray, S(14), ly + S(60));
            }
        }

        // ---------------- Live data ----------------
        private SplitContainer liveSplit;
        private Button btnChartPopup;
        private Form chartWindow;

        /// <summary>Zet de live-grafiek in een eigen, vrij te vergroten venster; bij sluiten gaat hij terug.</summary>
        private void PopOutChart()
        {
            var w = new Form
            {
                Text = Lang.T("Live data – grafiek"), Icon = Icon, Font = Font, StartPosition = FormStartPosition.CenterScreen,
                Size = new Size(S(1100), S(700)), MinimumSize = new Size(S(400), S(300)), Owner = this, ShowInTaskbar = true
            };
            var chkTop = new CheckBox { Text = "Altijd bovenop", AutoSize = true, Margin = new Padding(S(8), S(8), S(8), 0) };
            chkTop.CheckedChanged += (s, e) => w.TopMost = chkTop.Checked;
            var btnBack = new Button { Text = "Terug naar hoofdvenster ↙", AutoSize = true, Height = S(30), Margin = new Padding(S(3)) };
            btnBack.Click += (s, e) => w.Close();
            var hint = new Label { Text = "Kies in de tabel (kolom 'Grafiek') welke waarden je ziet. Maximaliseren of naar een tweede scherm slepen kan gewoon.", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(S(8), S(9), 0, 0) };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(S(4)) };
            bar.Controls.AddRange(new Control[] { btnBack, chkTop, hint });

            liveSplit.Panel2.Controls.Remove(chart);
            w.Controls.Add(chart);
            w.Controls.Add(bar);
            Theme.ApplyForm(w);
            liveSplit.Panel2Collapsed = true;          // tabel krijgt de volle hoogte
            btnChartPopup.Text = "Grafiek terughalen ↙";
            w.FormClosed += (s, e) =>
            {
                w.Controls.Remove(chart);
                liveSplit.Panel2.Controls.Add(chart);
                liveSplit.Panel2Collapsed = false;
                btnChartPopup.Text = "Grafiek in apart venster ↗";
                chartWindow = null;
            };
            chartWindow = w;
            Lang.Apply(w);
            w.Show();
        }

        private TabPage BuildLivePage()
        {
            var page = new TabPage("Live data") { Padding = new Padding(S(6)) };

            // links: keuze parameters
            var left = new Panel { Dock = DockStyle.Left, Width = S(330), Padding = new Padding(0, 0, S(6), 0) };
            btnLive = Btn("▶  Start", b => ToggleLiveAsync(), width: 110);
            btnLive.Font = new Font(Font, FontStyle.Bold);
            numInterval = new NumericUpDown { Minimum = 0, Maximum = 10000, Increment = 100, Value = 0, Width = S(70), Margin = new Padding(S(3), S(7), 0, 0) };
            var liveBar = Bar(btnLive, Lbl("Interval (ms):"), numInterval);
            chkCsv = new CheckBox { Text = "Opnemen naar CSV-bestand (Excel)", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(S(6), S(2), 0, S(2)) };
            chkAllPids = new CheckBox { Text = "Toon ook niet-ondersteunde parameters", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(S(6), S(2), 0, S(2)) };
            chkAllPids.CheckedChanged += (s, e) => FillPidList();
            var selBar = Bar(
                Btn("Alles", b => { for (int i = 0; i < clbPids.Items.Count; i++) clbPids.SetItemChecked(i, true); return Task.CompletedTask; }, false),
                Btn("Niets", b => { for (int i = 0; i < clbPids.Items.Count; i++) clbPids.SetItemChecked(i, false); return Task.CompletedTask; }, false),
                Btn("Standaard", b => { FillPidList(true); return Task.CompletedTask; }, false));
            clbPids = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
            Stack(left, clbPids, liveBar, chkCsv, chkAllPids, selBar);

            // rechts: tabel + grafiek
            lblRate = new Label { Dock = DockStyle.Top, Height = S(24), ForeColor = Color.DimGray, Text = "Vink parameters aan en klik op Start. Vink 'Grafiek' aan om maximaal 4 waarden te plotten." };
            grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.FixedSingle
            };
            grid.RowTemplate.Height = S(26);
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Chart", HeaderText = "Grafiek", FillWeight = 12 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pid", HeaderText = "PID", FillWeight = 8, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Parameter", FillWeight = 60, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Value", HeaderText = "Waarde", FillWeight = 20, ReadOnly = true,
                DefaultCellStyle = new DataGridViewCellStyle { Font = new Font("Segoe UI", 11F, FontStyle.Bold), Alignment = DataGridViewContentAlignment.MiddleRight, ForeColor = Color.FromArgb(0, 70, 140) }
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Unit", HeaderText = "Eenheid", FillWeight = 14, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Min", HeaderText = "Min", FillWeight = 14, ReadOnly = true, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, ForeColor = Color.DimGray } });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Max", HeaderText = "Max", FillWeight = 14, ReadOnly = true, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, ForeColor = Color.DimGray } });
            grid.CurrentCellDirtyStateChanged += (s, e) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellValueChanged += (s, e) => { if (e.ColumnIndex == 0 && e.RowIndex >= 0) RebuildChart(); };

            chart = new SafeChart { Dock = DockStyle.Fill, BackColor = Color.White };
            chart.Legends.Add(new Legend("L") { Docking = Docking.Top, Alignment = StringAlignment.Center, Font = new Font("Segoe UI", 9F), IsDockedInsideChartArea = false });

            var split = liveSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(grid);
            split.Panel2.Controls.Add(chart);
            split.SizeChanged += (s, e) => { if (split.Height > S(300) && split.SplitterDistance < S(150)) split.SplitterDistance = (int)(split.Height * 0.45); };
            chart.DoubleClick += (s, e) => { if (chartWindow == null) PopOutChart(); };

            btnChartPopup = Btn("Grafiek in apart venster ↗", b => { if (chartWindow == null) PopOutChart(); else chartWindow.Close(); return Task.CompletedTask; }, needsConn: false);
            btnChartPopup.Dock = DockStyle.Right;
            new ToolTip().SetToolTip(btnChartPopup, Lang.T("Toont de grafiek in een eigen venster dat je groot kunt maken of op een tweede scherm kunt zetten. Dubbelklikken op de grafiek kan ook."));
            var topRow = new Panel { Dock = DockStyle.Top, Height = S(34) };
            lblRate.Dock = DockStyle.Fill;
            topRow.Controls.Add(lblRate);
            topRow.Controls.Add(btnChartPopup);

            var right = new Panel { Dock = DockStyle.Fill };
            Stack(right, split, topRow);

            page.Controls.Add(right);
            page.Controls.Add(left);
            FillPidList(true);
            return page;
        }

        // ---------------- Geavanceerd ----------------
        private TabPage BuildAdvancedPage()
        {
            var page = new TabPage("Geavanceerd") { Padding = new Padding(S(6)) };

            // Terminal
            var grpTerm = new GroupBox { Text = "Terminal (ruwe ELM327 / OBD-commando's)", Dock = DockStyle.Fill, Padding = new Padding(S(8)) };
            txtTerm = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 10F), BackColor = Color.FromArgb(20, 24, 28), ForeColor = Color.FromArgb(120, 230, 140)
            };
            txtCmd = new TextBox { Dock = DockStyle.Fill, Font = new Font("Consolas", 11F) };
            txtCmd.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SendTerminalAsync(); }
                else if (e.KeyCode == Keys.Up && termHistory.Count > 0) { termHistoryPos = Math.Max(0, termHistoryPos - 1); txtCmd.Text = termHistory[termHistoryPos]; txtCmd.SelectionStart = txtCmd.Text.Length; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Down && termHistory.Count > 0) { termHistoryPos = Math.Min(termHistory.Count, termHistoryPos + 1); txtCmd.Text = termHistoryPos < termHistory.Count ? termHistory[termHistoryPos] : ""; e.SuppressKeyPress = true; }
            };
            var btnSend = Btn("Verstuur", b => SendTerminalAsync(), width: 100);
            var cmdPanel = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(40), ColumnCount = 2, Padding = new Padding(0, S(6), 0, 0) };
            cmdPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cmdPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            cmdPanel.Controls.Add(txtCmd, 0, 0);
            cmdPanel.Controls.Add(btnSend, 1, 0);
            needConnection.Add(txtCmd);
            grpTerm.Controls.Add(txtTerm);
            grpTerm.Controls.Add(cmdPanel);
            AppendTerm("Voorbeelden:  ATRV (accuspanning)   ATDP (protocol)   010C (toerental)   0902 (VIN)   03 (foutcodes)\r\n" +
                       "Pijltje omhoog/omlaag = vorige commando's.\r\n");

            // Rechterkolom
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, Width = S(400), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(S(6), 0, 0, 0) };
            int gw = S(380);

            var grpQuick = new GroupBox { Text = "Snelle commando's", Width = gw, Height = S(250), Padding = new Padding(S(6)) };
            var quick = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(110) };
            quick.Controls.Add(Btn("Accuspanning", b => QuickAsync("ATRV", b)));
            quick.Controls.Add(Btn("Protocol", b => QuickAsync("ATDP", b)));
            quick.Controls.Add(Btn("Adapterversie", b => QuickAsync("ATI", b)));
            quick.Controls.Add(Btn("Adapter-ID", b => QuickAsync("AT@1", b)));
            quick.Controls.Add(Btn("Regelmodules zoeken", b => RunAsync("Regelmodules zoeken", ScanEcusAsync, b)));
            lbEcus = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            grpQuick.Controls.Add(lbEcus);
            grpQuick.Controls.Add(quick);

            var grpDid = new GroupBox { Text = "Fabrikantspecifiek uitlezen (UDS service 22)", Width = gw, Height = S(260), Padding = new Padding(S(6)) };
            var didTable = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(70), ColumnCount = 4 };
            txtHeader = new TextBox { Width = S(80), Text = "" };
            txtDid = new TextBox { Width = S(80), Text = "F190" };
            didTable.Controls.Add(new Label { Text = "Header (bv. 7E0):", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) }, 0, 0);
            didTable.Controls.Add(txtHeader, 1, 0);
            didTable.Controls.Add(new Label { Text = "DID:", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) }, 0, 1);
            didTable.Controls.Add(txtDid, 1, 1);
            didTable.Controls.Add(Btn("Lezen", b => RunAsync("DID lezen", ReadDidAsync, b)), 2, 1);
            txtDidResult = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = new Font("Consolas", 9.5F), ScrollBars = ScrollBars.Vertical };
            var didNote = new Label { Dock = DockStyle.Bottom, Height = S(50), ForeColor = Color.DimGray, Text = "Leeg header-veld = standaard OBD-adres. F190 = VIN bij veel merken (VAG, BMW, Volvo, …). Alleen lezen; schrijven gebeurt niet via dit venster." };
            grpDid.Controls.Add(txtDidResult);
            grpDid.Controls.Add(didTable);
            grpDid.Controls.Add(didNote);

            var warn = new Label
            {
                Width = gw, Height = S(130), ForeColor = Color.Firebrick,
                Text = "Let op: commando's die iets in de auto wijzigen (bv. 04 wissen, 2E schrijven, 31 routines, 11 ECU-reset, " +
                       "27 beveiligingstoegang) vragen eerst om bevestiging. Gebruik ze alleen als je precies weet wat ze doen " +
                       "voor jouw auto: verkeerde waarden kunnen regelmodules ontregelen."
            };
            right.Controls.Add(grpQuick);
            right.Controls.Add(grpDid);
            right.Controls.Add(warn);

            page.Controls.Add(grpTerm);
            page.Controls.Add(right);
            return page;
        }

        // ---------------- Log ----------------
        private TabPage BuildLogPage()
        {
            var page = new TabPage("Log") { Padding = new Padding(S(6)) };
            var chkAll = new CheckBox { Text = "Al het adapterverkeer tonen", Checked = true, AutoSize = true, Margin = new Padding(S(8), S(8), S(8), 0) };
            chkAll.CheckedChanged += (s, e) => logAllTraffic = chkAll.Checked;
            txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9F), BackColor = Color.White };
            var bar = Bar(chkAll,
                Btn("Wissen", b => { txtLog.Clear(); return Task.CompletedTask; }, false),
                Btn("Opslaan…", b => { SaveText(txtLog.Text, "obd-log"); return Task.CompletedTask; }, false));
            Stack(page, txtLog, bar);
            return page;
        }

        // ---------------- Help ----------------
        private TabPage BuildHelpPage()
        {
            var page = new TabPage("Help") { Padding = new Padding(S(6)) };
            var t = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, Font = new Font("Segoe UI", 10F), TabStop = false };
            t.GotFocus += (s, e) => BeginInvoke(new Action(() => t.Select(0, 0)));
            page.Enter += (s, e) => t.Select(0, 0);
            t.Text = string.Join("\r\n", new[]
            {
                "VERBINDEN",
                "1. Steek de adapter in de OBD-poort (meestal onder het dashboard aan bestuurderszijde).",
                "2. Zet het contact AAN (motor mag ook draaien).",
                "3. USB-adapter: sluit aan op de laptop. Windows maakt een COM-poort aan (bv. 'USB-SERIAL CH340' of 'FTDI').",
                "   Werkt de poort niet? Installeer de driver van de chip (CH340/CH341, FTDI of CP210x).",
                "   Bluetooth-adapter: koppel hem eerst in Windows (Instellingen > Bluetooth, pincode meestal 1234 of 0000).",
                "   Windows maakt dan twee COM-poorten aan; gebruik de 'uitgaande'. Weet je niet welke, probeer beide.",
                "4. Kies de poort, laat baudrate en protocol op 'Automatisch' staan en klik op Verbinden.",
                "",
                "FOUTCODES",
                "• 'Foutcodes lezen' leest opgeslagen, wachtende en permanente codes van alle OBD-regelmodules.",
                "• 'Foutcodes wissen' wist codes, freeze-frame en readiness-status. Doe dit met contact aan, motor uit.",
                "• Codes die met P1, P3, B, C of U(1/2) beginnen zijn vaak merkspecifiek.",
                "• Eigen omschrijvingen toevoegen: maak naast de .exe een bestand 'foutcodes.csv' met regels als",
                "      P1234;Mijn omschrijving",
                "",
                "ALLE MODULES",
                "• Zoekt alle regelmodules (ABS, airbag, automaat, …) en leest/wist hun foutcodes.",
                "• Alleen voor auto's met CAN-diagnose (meestal vanaf ±2008). Oudere auto's: tabblad 'Oudere auto's'.",
                "",
                "LIVE DATA",
                "• Vink parameters aan en klik Start. Hoe minder parameters, hoe sneller ze verversen.",
                "• Vink in de tabel 'Grafiek' aan om een waarde te plotten (max. 4).",
                "• Met 'Opnemen naar CSV' wordt alles opgeslagen; het bestand opent direct in Excel.",
                "",
                "WAT KAN WEL EN NIET",
                "Generieke OBD-2 (wat elke auto sinds ±2001 benzine / ±2004 diesel moet ondersteunen) biedt:",
                "foutcodes lezen en wissen, live data, freeze-frame, readiness en voertuiginformatie.",
                "Instellingen aanpassen (codering, adaptaties, service-reset, injectorcodes, DPF-regeneratie) is merkspecifiek",
                "en vereist de juiste adressen en vaak beveiligingstoegang. Via 'Geavanceerd' kun je zulke commando's zelf sturen,",
                "maar alleen als je de juiste gegevens voor jouw auto hebt.",
                "",
                "PROBLEMEN",
                "• 'Geen ELM327-adapter gevonden': verkeerde poort, driver ontbreekt, of de adapter krijgt geen stroom.",
                "• 'Auto antwoordt niet': contact aan? Probeer een vast protocol (CAN 11 bit 500k voor de meeste auto's na 2008).",
                "• Goedkope klonen (vaak 'v2.1') zijn traag en ondersteunen soms niet alle protocollen. Kijk in het tabblad Log",
                "  wat de adapter precies terugstuurt.",
                "",
                "Demo-modus: vink 'Demo' aan om alles uit te proberen zonder auto.",
                "",
                "UPDATES",
                "• 'Nu controleren' kijkt op GitHub of er een nieuwere versie is (internet nodig). Bij 'Ja' wordt alleen het programma",
                "  vervangen en opnieuw gestart. Je auto's, geschiedenis, instellingen en profielen blijven staan; van de garage wordt",
                "  vooraf een reservekopie gemaakt (garage-voor-update-<versie>.json in %APPDATA%\\OBD2Scanner).",
                "• Privé-repository? Maak op GitHub een token: Settings > Developer settings > Personal access tokens > Fine-grained tokens,",
                "  alleen voor deze repository, met rechten 'Contents: Read-only'. Plak het in het tokenvak en klik 'Token opslaan'.",
                "  Het token wordt versleuteld opgeslagen en is alleen bruikbaar voor jouw Windows-account op deze pc.",
                "• Staat het programma in een beveiligde map (zoals Program Files), dan kan het zichzelf niet vervangen;",
                "  zet het dan bijvoorbeeld in Documenten of op het bureaublad."
            });
            page.Controls.Add(t);
            page.Controls.Add(BuildUpdateBox());
            return page;
        }

        // =====================================================================
        //  Verbinding
        // =====================================================================
        private static readonly string WifiOther = Lang.T("Wifi-adapter: ander adres…");
        private string wifiAddress = WifiLink.DefaultAddress;
        private bool refreshingPorts;

        private void RefreshPorts()
        {
            refreshingPorts = true;
            try
            {
                string prev = (cbPort.SelectedItem as PortItem)?.Port;
                cbPort.Items.Clear();
                cbPort.Items.Add(AutoPort);
                foreach (var p in PortInfo.GetPorts()) cbPort.Items.Add(p);
                cbPort.Items.Add(PortItem.Wifi(wifiAddress));   // wifi-adapter (ELM327 via TCP)
                cbPort.Items.Add(WifiOther);
                int idx = cbPort.Items.Cast<object>().ToList().FindIndex(o => (o as PortItem)?.Port == prev);
                cbPort.SelectedIndex = idx >= 0 ? idx : 0;
            }
            finally { refreshingPorts = false; }
        }

        /// <summary>'Wifi-adapter: ander adres…' gekozen: adres vragen en als wifi-poort selecteren.</summary>
        private void OnPortChanged()
        {
            if (refreshingPorts || !Equals(cbPort.SelectedItem, WifiOther)) return;
            string a = Prompt("Wifi-adapter",
                "Adres van de wifi-adapter (host:poort). Meestal 192.168.0.10:35000; sommige adapters gebruiken 192.168.4.1:35000. " +
                "Verbind de laptop eerst met het wifi-netwerk van de adapter.", wifiAddress, vin: false);
            if (!string.IsNullOrWhiteSpace(a)) wifiAddress = a.Trim();
            RefreshPorts();
            int wi = cbPort.Items.Cast<object>().ToList().FindIndex(o => (o as PortItem)?.IsWifi == true);
            if (wi >= 0) cbPort.SelectedIndex = wi;
            SaveSettings();
        }

        /// <summary>Opent een OBD-2-adapter op een COM-poort of via wifi.</summary>
        private IObdLink OpenObdLink(PortItem p, int baud)
            => p.IsWifi ? (IObdLink)WifiLink.Open(p.Port, SetStatus) : SerialLink.OpenAuto(p.Port, baud, SetStatus);

        private async Task ConnectAsync()
        {
            btnConnect.Enabled = false;
            UseWaitCursor = true;
            Elm327 e = null;
            try
            {
                bool autoPort = Equals(cbPort.SelectedItem, AutoPort);
                List<PortItem> ports = chkDemo.Checked ? new List<PortItem>()
                    : autoPort ? cbPort.Items.OfType<PortItem>().OrderBy(p => p.IsWifi ? 2 : p.IsBluetooth ? 1 : 0).ToList()   // USB, dan Bluetooth, dan wifi
                    : cbPort.SelectedItem is PortItem sel ? new List<PortItem> { sel }
                    : throw new InvalidOperationException("Kies eerst een COM-poort. Geen poort in de lijst? Sluit de adapter of kabel aan (of koppel hem via Bluetooth) en klik op ↻.");

                // --- BMW DS2 (K+DCAN/KKL-kabel) ---
                if (Kind == KindDs2)
                {
                    if (!chkDemo.Checked && !ports.Any(p => p.IsSerial))
                        throw new InvalidOperationException("Een BMW DS2-kabel zit op een COM-poort (USB). Kies die poort of 'Automatisch zoeken'.");
                    IDs2Port dp = chkDemo.Checked ? new Ds2Simulator()
                        : (IDs2Port)await Task.Run(() => FindDs2(ports.Where(p => p.IsSerial && !p.IsBluetooth).ToList()));
                    if (dp == null)
                        throw new IOException("Geen BMW DS2-kabel met een antwoordende auto gevonden.\n\n" + Ds2NotFoundTips);
                    await ConnectDs2Async(dp);
                    return;
                }

                // --- OBD-2 (ELM327-compatibele adapter) ---
                IObdLink link;
                if (chkDemo.Checked) link = new SimulatorLink();
                else
                {
                    int baud = cbBaud.SelectedIndex <= 0 ? 0 : int.Parse(cbBaud.Text);
                    var errors = new List<string>();
                    link = await Task.Run(() =>
                    {
                        foreach (var p in ports)
                        {
                            try { return OpenObdLink(p, baud); }
                            catch (Exception ex) { errors.Add(p.Port + ": " + ex.Message.Split('\n')[0]); }
                        }
                        return null;
                    });
                    if (link == null)
                    {
                        // Automatisch: geen OBD-2-adapter? Kijk of er een BMW DS2-kabel aan een auto hangt.
                        if (Kind == KindAuto)
                        {
                            var dp = await Task.Run(() => FindDs2(ports.Where(p => p.IsSerial && !p.IsBluetooth).ToList()));
                            if (dp != null)
                            {
                                Log("Geen OBD-2-adapter gevonden, wel een BMW DS2-kabel met een antwoordende auto op " + dp.PortName);
                                await ConnectDs2Async(dp);
                                return;
                            }
                        }
                        throw new IOException(
                            (Kind == KindAuto ? "Geen OBD-2-adapter en ook geen BMW DS2-kabel met een antwoordende auto gevonden." : "Geen ELM327-adapter gevonden.") +
                            "\n\n" + string.Join("\n", errors) +
                            "\n\nTips:\n• OBD-2-adapter: aangesloten (USB) of gekoppeld (Bluetooth), en contact aan? Bij Bluetooth zijn er vaak twee poorten: probeer beide.\n" +
                            "• Laat de baudrate op 'Automatisch' staan.\n" +
                            "• Wifi-adapter: verbind de laptop eerst met het wifi-netwerk van de adapter (bv. 'WiFi_OBDII' of 'V-LINK'); het adres is meestal 192.168.0.10:35000.\n" +
                            (Kind == KindAuto ? Ds2NotFoundTips : ""));
                    }
                    if (autoPort)
                    {
                        string found = link is WifiLink ? link.Description.Split(' ').Last() : link.Description.Split(' ')[0];
                        int fi = cbPort.Items.Cast<object>().ToList().FindIndex(o => (o as PortItem)?.Port == found);
                        if (fi >= 0) cbPort.SelectedIndex = fi;
                        Log("Adapter automatisch gevonden op " + found);
                    }
                }

                e = new Elm327(link);
                e.Traffic += OnTraffic;
                e.ConnectionLost += ex => BeginInvoke(new Action(() => OnConnectionLost(e, ex)));
                Log($"Verbinden via {link.Description}");

                string proto = Elm327.Protocols[Math.Max(0, cbProtocol.SelectedIndex)].Code;
                string hint = garage.MostRecent?.Protocol;
                if (hint != null && hint.Length != 1) hint = null;   // bv. "DS2": geen ELM-protocolnummer
                if (!string.IsNullOrEmpty(hint) && proto == "0") Log($"Eerst protocol {hint} proberen (laatst gebruikt bij {garage.MostRecent.DisplayName}).");
                await e.InitializeAsync(proto, SetStatus, hint);

                elm = e;
                obd = new ObdService(e);
                SetStatus("Ondersteunde parameters opvragen...");
                supported = await obd.GetSupportedPidsAsync();
                FillPidList();
                UpdateConnectionUi();
                SaveSettings();
                Log($"Verbonden: {e.AdapterVersion}, {e.ProtocolName}, {supported.Count} PID's ondersteund");
                tabs.SelectedTab = pageOverview;
                await RunAsync("Overzicht lezen", RefreshOverviewAsync);
            }
            catch (Exception ex)
            {
                if (elm == null) e?.Dispose();
                else { elm.Dispose(); elm = null; obd = null; }
                UpdateConnectionUi();
                SetStatus("Verbinden mislukt.");
                Log("Verbinden mislukt: " + ex.Message);
                Msg.Show(this, ex.Message, "Verbinden mislukt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                btnConnect.Enabled = true;
                UseWaitCursor = false;
            }
        }

        private async Task DisconnectAsync()
        {
            await StopLiveAsync();
            modCts?.Cancel();
            elm?.Dispose();
            elm = null; obd = null;
            if (ds2 != null) { ds2.Dispose(); ds2 = null; }
            UpdateConnectionUi();
            SetStatus("Verbinding verbroken.");
            Log("Verbinding verbroken door gebruiker.");
        }

        private void OnConnectionLost(Elm327 source, Exception ex)
        {
            if (source != elm) return;
            liveCts?.Cancel();
            elm.Dispose();
            elm = null; obd = null;
            UpdateConnectionUi();
            SetStatus("Verbinding met de adapter verloren: " + ex.Message);
        }

        private void UpdateConnectionUi()
        {
            bool obdC = obd != null, dsC = ds2 != null, c = obdC || dsC;
            btnConnect.Text = c ? "Verbreken" : "Verbinden";
            btnConnect.BackColor = c ? Color.FromArgb(200, 60, 50) : Color.FromArgb(0, 120, 215);
            cbKind.Enabled = !c;
            cbPort.Enabled = !c && !chkDemo.Checked;
            btnRefreshPorts.Enabled = !c && !chkDemo.Checked;
            cbBaud.Enabled = !c && !chkDemo.Checked && Kind != KindDs2;     // DS2 is altijd 9600 baud
            cbProtocol.Enabled = !c && Kind != KindDs2;
            chkDemo.Enabled = !c;
            // Bij DS2 werken alleen de modulefuncties; de OBD-2-functies (live data, readiness, …) niet.
            foreach (var ctl in needConnection) ctl.Enabled = obdC || (dsC && ds2Capable.Contains(ctl));
            if (liveCts != null) btnLive.Enabled = true;
            UpdateModulesMode();

            stAdapter.Text = obdC ? "Adapter: " + elm.AdapterVersion : dsC ? (ds2Demo ? "Adapter: demo (DS2)" : "Adapter: K+DCAN/KKL-kabel") : "Adapter: –";
            stProtocol.Text = obdC ? "Protocol: " + elm.ProtocolName : dsC ? "Protocol: BMW DS2 (9600 baud)" : "Protocol: –";
            if (!c)
            {
                stVoltage.Text = "Accu: –";
                lblMil.Text = "Niet verbonden";
                lblMil.BackColor = Color.Gainsboro;
                lblMil.ForeColor = Color.DimGray;
            }
            UpdateHome();
        }

        // =====================================================================
        //  Acties
        // =====================================================================
        private async Task RunAsync(string what, Func<Task> action, Control sender = null)
        {
            if (obd == null && ds2 == null) { Msg.Show(this, "Maak eerst verbinding met de adapter.", Text); return; }
            if (sender != null) sender.Enabled = false;
            actionsRunning++;
            UseWaitCursor = true;
            SetStatus(what + "...");
            try
            {
                await action();
                if (obd != null || ds2 != null) SetStatus(what + ": gereed.");
            }
            catch (Exception ex)
            {
                SetStatus(what + ": fout – " + ex.Message);
                Log($"{what}: {ex.Message}");
                Msg.Show(this, ex.Message, what, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                actionsRunning--;
                UseWaitCursor = false;
                if (sender != null) sender.Enabled = obd != null || (ds2 != null && ds2Capable.Contains(sender));
            }
        }

        private async Task RefreshOverviewAsync()
        {
            if (ds2 != null) { await ReadDs2FaultsAsync(); return; }   // DS2: foutgeheugens opnieuw lezen, Overzicht volgt vanzelf
            info["Protocol"].Text = elm.ProtocolName;
            info["Adapter"].Text = elm.AdapterVersion;
            info["Verbinding"].Text = elm.LinkDescription;
            info["Ondersteunde PID's"].Text = supported.Count > 0
                ? $"{supported.Count(p => p % 0x20 != 0)} (mode 01)"
                : "onbekend";

            string vin = await obd.ReadVinAsync();
            if (vin == null && !elm.IsDemo)
            {
                vin = await obd.ReadVinFromEcuAsync();
                if (vin != null) Log("VIN niet via OBD mode 09, wel rechtstreeks uit de motorcomputer gelezen: " + vin);
            }
            info["VIN (chassisnummer)"].Text = vin ?? "(niet beschikbaar – gebruik 'VIN decoderen…')";
            ShowVehicle(vin);
            if (!elm.IsDemo) SelectProfileForVin(vin);
            info["Regelmodule"].Text = await obd.ReadEcuNameAsync() ?? "(niet beschikbaar)";
            string calId = await obd.ReadCalibrationIdAsync();
            info["Kalibratie-ID"].Text = calId ?? "(niet beschikbaar)";
            IdentifyVehicle(vin, calId);

            info["OBD-norm"].Text = "–";
            if (supported.Contains(0x1C))
            {
                var d = await obd.ReadPidAsync(0x1C);
                if (d != null && d.Length > 0) info["OBD-norm"].Text = ObdStandard(d[0]);
            }
            info["Brandstoftype"].Text = "–";
            if (supported.Contains(0x51))
            {
                var d = await obd.ReadPidAsync(0x51);
                if (d != null && d.Length > 0) info["Brandstoftype"].Text = FuelType(d[0]);
            }

            await UpdateVoltageAsync();

            var ms = await obd.ReadMonitorStatusAsync();

            lastMonitor = ms;
            ShowReadinessFrame();
            lvReady.BeginUpdate();
            lvReady.Items.Clear();
            if (ms == null)
            {
                lblMil.Text = "Status motorstoringslampje onbekend";
                lblMil.BackColor = Color.Gainsboro;
            }
            else
            {
                if (info["Brandstoftype"].Text == "–") info["Brandstoftype"].Text = ms.Diesel ? "Diesel (compressieontsteking)" : "Benzine (vonkontsteking)";
                lblMil.Text = ms.Mil
                    ? $"⚠  Motorstoringslampje (MIL) AAN  –  {ms.DtcCount} bevestigde foutcode(s)"
                    : $"✓  Motorstoringslampje (MIL) UIT  –  {ms.DtcCount} bevestigde foutcode(s)";
                lblMil.BackColor = ms.Mil ? Color.FromArgb(255, 228, 225) : Color.FromArgb(225, 245, 228);
                lblMil.ForeColor = ms.Mil ? Color.Firebrick : Color.DarkGreen;
                foreach (var m in ms.Monitors)
                {
                    var it = new ListViewItem(m.Name);
                    it.SubItems.Add(!m.Supported ? "niet aanwezig" : m.Complete ? "✓ gereed" : "✗ niet gereed");
                    it.ForeColor = !m.Supported ? Color.Gray : m.Complete ? Color.DarkGreen : Color.DarkOrange;
                    lvReady.Items.Add(it);
                }
            }
            lvReady.EndUpdate();
            Lang.ApplyList(lvReady);
        }

        // =====================================================================
        //  Updates
        // =====================================================================
        private TextBox txtUpdateRepo, txtUpdateToken;
        private CheckBox chkUpdateAuto;
        private Label lblUpdateStatus, lblTokenState;
        private Button btnUpdateCheck;
        private DateTime updateLastCheck = DateTime.MinValue;

        private GroupBox BuildUpdateBox()
        {
            var grp = new GroupBox { Text = $"Updates  –  huidige versie {Updater.CurrentVersion}", Dock = DockStyle.Top, Height = S(130), Padding = new Padding(S(8)) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(150)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(300)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            txtUpdateRepo = new TextBox { Text = Updater.DefaultRepo, Dock = DockStyle.Fill };
            txtUpdateToken = new TextBox { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
            chkUpdateAuto = new CheckBox { Text = "Automatisch controleren bij opstarten (max. 1× per dag)", AutoSize = true, Checked = true };
            btnUpdateCheck = Btn("Nu controleren", b => CheckForUpdatesAsync(silent: false), needsConn: false);
            btnUpdateCheck.Font = new Font(Font, FontStyle.Bold);
            var btnTokSave = Btn("Token opslaan", b => { SaveTokenFromBox(); return Task.CompletedTask; }, needsConn: false);
            var btnTokDel = Btn("Verwijderen", b => { Updater.SaveToken(null); UpdateTokenState(); return Task.CompletedTask; }, needsConn: false);
            lblTokenState = new Label { AutoSize = true, Margin = new Padding(S(6), S(9), 0, 0) };
            lblUpdateStatus = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(S(6), S(9), 0, 0) };

            t.Controls.Add(new Label { Text = "GitHub-repository:", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) }, 0, 0);
            t.Controls.Add(txtUpdateRepo, 1, 0);
            t.Controls.Add(btnUpdateCheck, 2, 0);
            t.Controls.Add(lblUpdateStatus, 3, 0);
            t.Controls.Add(new Label { Text = "Token (bij privé-repo):", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) }, 0, 1);
            t.Controls.Add(txtUpdateToken, 1, 1);
            var tokBar = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            tokBar.Controls.AddRange(new Control[] { btnTokSave, btnTokDel, lblTokenState });
            t.Controls.Add(tokBar, 2, 1);
            t.SetColumnSpan(tokBar, 2);
            t.Controls.Add(chkUpdateAuto, 1, 2);
            t.SetColumnSpan(chkUpdateAuto, 3);
            for (int i = 0; i < 3; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grp.Controls.Add(t);
            UpdateTokenState();
            return grp;
        }

        private void UpdateTokenState()
        {
            bool has = Updater.LoadToken() != null;
            lblTokenState.Text = has ? "✓ token opgeslagen (versleuteld)" : "geen token";
            lblTokenState.ForeColor = has ? Color.DarkGreen : Color.DimGray;
        }

        private void SaveTokenFromBox()
        {
            if (string.IsNullOrWhiteSpace(txtUpdateToken.Text)) { Msg.Show(this, "Plak eerst het token in het vak.", "Token", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Updater.SaveToken(txtUpdateToken.Text);
            txtUpdateToken.Clear();
            UpdateTokenState();
            SetStatus("Token versleuteld opgeslagen.");
        }

        private async Task CheckForUpdatesAsync(bool silent)
        {
            btnUpdateCheck.Enabled = false;
            lblUpdateStatus.Text = "Controleren…";
            try
            {
                var u = await Updater.CheckAsync(txtUpdateRepo.Text, Updater.LoadToken());
                updateLastCheck = DateTime.Now;
                SaveSettings();
                if (u == null)
                {
                    lblUpdateStatus.Text = $"Je hebt de nieuwste versie ({Updater.CurrentVersion}).";
                    if (!silent) Msg.Show(this, $"Je hebt de nieuwste versie ({Updater.CurrentVersion}).", "Updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                lblUpdateStatus.Text = $"Nieuwe versie beschikbaar: {u.Version}";
                await InstallUpdateAsync(u);
            }
            catch (Exception ex)
            {
                string msg = ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException ? "Geen verbinding met GitHub (internet?)." : ex.Message;
                lblUpdateStatus.Text = "Controleren mislukt: " + msg;
                Log("Update controleren mislukt: " + ex.Message);
                if (!silent) Msg.Show(this, msg, "Updates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { btnUpdateCheck.Enabled = true; }
        }

        private async Task InstallUpdateAsync(UpdateInfo u)
        {
            string notes = (u.Notes ?? "").Trim();
            if (notes.Length > 1200) notes = notes.Substring(0, 1200) + "…";
            var answer = Msg.Show(this,
                $"Er is een nieuwe versie: {u.Version} (je hebt {Updater.CurrentVersion}).\n\n{notes}\n\n" +
                "Nu bijwerken? Alleen het programma wordt vervangen; je auto's, geschiedenis, instellingen en profielen blijven bewaard " +
                "(er wordt eerst een reservekopie van de garage gemaakt). Het programma start daarna opnieuw.",
                "Update beschikbaar", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) return;

            if (!Updater.CanWriteExeFolder())
            {
                Msg.Show(this, "Het programma staat in een map waarin het zichzelf niet mag vervangen (bijvoorbeeld Program Files).\n\n" +
                    "Download de nieuwe versie handmatig; de releasepagina wordt geopend.", "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                try { Process.Start(u.HtmlUrl); } catch { }
                return;
            }

            if (obd != null) await DisconnectAsync();
            UseWaitCursor = true;
            try
            {
                string file = await Updater.DownloadAsync(u, Updater.LoadToken(), new Progress<int>(p => SetStatus($"Update {u.Version} downloaden… {p}%")));
                string backup = Updater.BackupData();
                if (backup != null) Log("Reservekopie van de garage: " + backup);
                SaveSettings();
                SaveGarage();
                Updater.InstallAndRestart(file);
                Application.Exit();
            }
            catch (Exception ex)
            {
                SetStatus("Update mislukt: " + ex.Message);
                Log("Update mislukt: " + ex);
                Msg.Show(this, "De update is niet gelukt; de huidige versie blijft gewoon werken.\n\n" + ex.Message, "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
        }
        // =====================================================================
        //  Mijn auto's (garage)
        // =====================================================================
        private TabPage BuildGaragePage()
        {
            var page = new TabPage("Mijn auto's") { Padding = new Padding(S(6)) };
            var bar = Bar(
                Btn("Nieuwe auto…", b => { NewVehicle(); return Task.CompletedTask; }, needsConn: false),
                Btn("Koppel aan verbonden auto", b => { LinkToCurrentConnection(); return Task.CompletedTask; }, needsConn: true),
                Btn("Verwijderen…", b => { DeleteVehicle(); return Task.CompletedTask; }, needsConn: false),
                Btn("Exporteren…", b => { ExportGarage(); return Task.CompletedTask; }, needsConn: false),
                Btn("Importeren…", b => { ImportGarage(); return Task.CompletedTask; }, needsConn: false));
            lblGarageCurrent = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(S(10), S(10), 0, 0) };
            bar.Controls.Add(lblGarageCurrent);

            lvGarage = MakeList(("Naam", 200), ("Kenteken", 80), ("Merk / model", 170), ("Bouwjaar", 65), ("Laatst gezien", 115));
            lvGarage.MultiSelect = false;
            lvGarage.SelectedIndexChanged += (s, e) => ShowGarageVehicle(SelectedGarageVehicle);
            var left = new Panel { Dock = DockStyle.Left, Width = S(560), Padding = new Padding(0, 0, S(6), 0) };
            left.Controls.Add(lvGarage);

            // Details
            var grpDetails = new GroupBox { Text = "Gegevens", Dock = DockStyle.Top, Height = S(285), Padding = new Padding(S(8)) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(80)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(70)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            void Field(string key, int col, int row, int span = 1)
            {
                t.Controls.Add(new Label { Text = key + ":", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) }, col, row);
                var tb = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(S(2), S(3), S(8), S(3)) };
                if (key == "VIN") { tb.CharacterCasing = CharacterCasing.Upper; tb.MaxLength = 17; tb.Font = new Font("Consolas", 9.5F); }
                if (key == "Kenteken") tb.CharacterCasing = CharacterCasing.Upper;
                t.Controls.Add(tb, col + 1, row);
                if (span > 1) t.SetColumnSpan(tb, span);
                garageFields[key] = tb;
            }
            Field("Naam", 0, 0, 3);
            Field("Merk", 0, 1); Field("Model", 2, 1);
            Field("Bouwjaar", 0, 2); Field("Motor", 2, 2);
            Field("Kenteken", 0, 3); Field("VIN", 2, 3);
            t.Controls.Add(new Label { Text = "Profiel:", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) }, 0, 4);
            cbGarageProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(S(2), S(3), S(8), S(3)) };
            t.Controls.Add(cbGarageProfile, 1, 4);
            t.SetColumnSpan(cbGarageProfile, 3);
            t.Controls.Add(new Label { Text = "Notities:", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) }, 0, 5);
            var notes = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = S(40), Margin = new Padding(S(2), S(3), S(8), S(3)) };
            garageFields["Notities"] = notes;
            t.Controls.Add(notes, 1, 5);
            t.SetColumnSpan(notes, 3);
            var btnSave = Btn("Opslaan", b => { SaveGarageFields(); return Task.CompletedTask; }, needsConn: false);
            btnSave.Font = new Font(Font, FontStyle.Bold);
            var btnFromVin = Btn("Invullen uit VIN", b => { FillFieldsFromVin(); return Task.CompletedTask; }, needsConn: false);
            var saveBar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            saveBar.Controls.AddRange(new Control[] { btnSave, btnFromVin });
            t.Controls.Add(saveBar, 1, 6);
            t.SetColumnSpan(saveBar, 3);
            for (int i = 0; i < 7; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grpDetails.Controls.Add(t);

            lblGarageInfo = new Label { Dock = DockStyle.Top, Height = S(36), ForeColor = Color.DimGray, Padding = new Padding(S(4), S(4), 0, 0) };
            // Onder de gegevens: tabjes 'Laatste foutcodes' en 'Geschiedenis'
            garageTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(S(10), S(4)) };
            var tabFaults = new TabPage("Laatste foutcodes") { Padding = new Padding(S(4)) };
            lvLastFaults = MakeList(("Gelezen", 100), ("Module", 170), ("Code", 70), ("Status", 105), ("Omschrijving", 500));
            lvLastFaults.ShowGroups = false;
            var btnArchive = Btn("Map met opgeslagen foutcodes openen", b => { OpenFaultArchive(); return Task.CompletedTask; }, needsConn: false);
            var faultsBar = Bar(btnArchive);
            faultsBar.Dock = DockStyle.Bottom;
            tabFaults.Controls.Add(lvLastFaults);
            tabFaults.Controls.Add(faultsBar);
            var tabHist = new TabPage("Geschiedenis") { Padding = new Padding(S(4)) };
            lvHistory = MakeList(("Datum", 115), ("Wat", 110), ("Km-stand", 75), ("Foutcodes", 600));
            tabHist.Controls.Add(lvHistory);
            garageTabs.TabPages.Add(tabFaults);
            garageTabs.TabPages.Add(tabHist);

            var right = new Panel { Dock = DockStyle.Fill };
            right.Controls.Add(garageTabs);
            right.Controls.Add(lblGarageInfo);
            right.Controls.Add(grpDetails);

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = S(40), ForeColor = Color.DimGray,
                Text = "Auto's worden automatisch opgeslagen bij het verbinden (herkend aan het VIN, of zonder VIN aan protocol en kalibratie-ID). " +
                       "Alles staat alleen op deze pc, in %APPDATA%\\OBD2Scanner\\" + Path.GetFileName(garage.FilePath) + "."
            };
            page.Controls.Add(right);
            page.Controls.Add(left);
            page.Controls.Add(bar);
            page.Controls.Add(note);
            ShowGarageVehicle(null);
            FillGarageList();
            return page;
        }

        private GarageVehicle SelectedGarageVehicle => lvGarage.SelectedItems.Count > 0 ? lvGarage.SelectedItems[0].Tag as GarageVehicle : null;

        private void FillGarageList(GarageVehicle select = null)
        {
            if (lvGarage == null) return;
            select = select ?? SelectedGarageVehicle ?? currentVehicle;
            lvGarage.BeginUpdate();
            lvGarage.Items.Clear();
            foreach (var v in garage.Vehicles.OrderByDescending(v => v.LastSeen ?? v.FirstSeen))
            {
                var it = new ListViewItem(v.DisplayName) { Tag = v };
                it.SubItems.Add(v.Plate);
                it.SubItems.Add($"{v.Make} {v.Model}".Trim());
                it.SubItems.Add(v.Year);
                it.SubItems.Add(v.LastSeen?.ToString("dd-MM-yyyy HH:mm") ?? "");
                if (v == currentVehicle) it.Font = new Font(lvGarage.Font, FontStyle.Bold);
                lvGarage.Items.Add(it);
                if (v == select) it.Selected = true;
            }
            if (garage.Vehicles.Count == 0)
                lvGarage.Items.Add(new ListViewItem(Lang.T("Nog geen auto's – verbind met een auto of klik op 'Nieuwe auto…'")) { ForeColor = Color.DimGray });
            lvGarage.EndUpdate();
            lblGarageCurrent.Text = currentVehicle != null ? "Verbonden: " + currentVehicle.DisplayName
                                  : obd != null ? "Verbonden auto is (nog) niet gekoppeld" : "";
        }

        private void ShowGarageVehicle(GarageVehicle v)
        {
            foreach (var tb in garageFields.Values) { tb.Enabled = v != null; }
            cbGarageProfile.Enabled = v != null;
            cbGarageProfile.Items.Clear();
            cbGarageProfile.Items.Add(Lang.T("(automatisch)"));
            foreach (var p in profiles) cbGarageProfile.Items.Add(Lang.T(p.Name));
            cbGarageProfile.SelectedIndex = 0;
            lvHistory.Items.Clear();
            ShowLastFaults(v);
            if (v == null)
            {
                foreach (var tb in garageFields.Values) tb.Text = "";
                lblGarageInfo.Text = "Kies links een auto.";
                return;
            }
            garageFields["Naam"].Text = v.Name; garageFields["Merk"].Text = v.Make; garageFields["Model"].Text = v.Model;
            garageFields["Bouwjaar"].Text = v.Year; garageFields["Motor"].Text = v.Engine; garageFields["Kenteken"].Text = v.Plate;
            garageFields["VIN"].Text = v.Vin; garageFields["Notities"].Text = v.Notes;
            int pi = profiles.FindIndex(p => p.Name == v.ProfileName);
            cbGarageProfile.SelectedIndex = pi >= 0 ? pi + 1 : 0;
            lblGarageInfo.Text =
                Lang.T($"Protocol: {(string.IsNullOrEmpty(v.ProtocolName) ? Lang.T("nog onbekend") : v.ProtocolName)}") + "   •   " +
                Lang.T($"Bekende modules: {v.Modules.Count}   •   Eerst gezien: {v.FirstSeen:dd-MM-yyyy}") +
                (string.IsNullOrEmpty(v.Vin) && string.IsNullOrEmpty(v.Fingerprint) ? "\r\n" + Lang.T("Nog niet gekoppeld aan een auto: verbind en klik op 'Koppel aan verbonden auto'.") : "");
            foreach (var h in v.History.AsEnumerable().Reverse())
            {
                var it = new ListViewItem(h.Date.ToString("dd-MM-yyyy HH:mm"));
                it.SubItems.Add(Lang.T(h.Source));
                it.SubItems.Add(h.Odometer.HasValue ? h.Odometer.Value.ToString("N0") : "");
                it.SubItems.Add(h.Codes.Count == 0 ? Lang.T("geen") : Lang.T(string.Join(", ", h.Codes)));
                it.ForeColor = h.Codes.Count == 0 ? Color.DarkGreen : Color.Firebrick;
                lvHistory.Items.Add(it);
            }
        }

        private TabControl garageTabs;
        private ListView lvLastFaults;

        /// <summary>Tabje 'Laatste foutcodes': per module de laatst gelezen codes van deze auto.</summary>
        private void ShowLastFaults(GarageVehicle v)
        {
            if (lvLastFaults == null) return;
            lvLastFaults.BeginUpdate();
            lvLastFaults.Items.Clear();
            var list = v?.LastFaults ?? new List<SavedFault>();
            foreach (var f in list.OrderBy(f => f.Source == "Motor" ? 0 : 1).ThenBy(f => f.Module).ThenBy(f => f.Code))
            {
                var it = new ListViewItem(f.Date.ToString("dd-MM-yyyy HH:mm"));
                it.SubItems.Add(Lang.T(string.IsNullOrEmpty(f.Module) ? f.Source : f.Module));
                it.SubItems.Add(f.Code);
                it.SubItems.Add(Lang.T(f.Status));
                it.SubItems.Add(Lang.T(f.Description));
                it.ForeColor = f.Code == "—" ? Color.DarkGreen : Color.Firebrick;
                lvLastFaults.Items.Add(it);
            }
            if (list.Count == 0)
                lvLastFaults.Items.Add(new ListViewItem(v == null ? "" : Lang.T("Nog geen foutcodes gelezen bij deze auto.")) { ForeColor = Color.DimGray });
            lvLastFaults.EndUpdate();
        }

        private void OpenFaultArchive()
        {
            try
            {
                Directory.CreateDirectory(Garage.FaultArchiveFolder);
                Process.Start("explorer.exe", "\"" + Garage.FaultArchiveFolder + "\"");
            }
            catch (Exception ex) { Msg.Show(this, "Kan de map niet openen: " + ex.Message, "Foutcodes"); }
        }

        /// <summary>Werkt 'Laatste foutcodes' van de verbonden auto bij na een lezing.</summary>
        private void StoreLastFaults(string source, IEnumerable<string> modulesRead, List<SavedFault> faults)
        {
            var v = currentVehicle;
            if (v == null) return;
            // Module zonder foutcodes: één regel '—' zodat je ziet dat hij gelezen is en schoon was.
            var mods = modulesRead?.ToList();
            if (mods != null)
                foreach (var m in mods.Where(m => !faults.Any(f => f.Module == m)))
                    faults.Add(new SavedFault { Date = DateTime.Now, Source = source, Module = m, Code = "—", Status = "", Description = "geen foutcodes" });
            else if (faults.Count == 0)
                faults.Add(new SavedFault { Date = DateTime.Now, Source = source, Code = "—", Description = "geen foutcodes" });
            v.SetLastFaults(source, mods, faults);
            SaveGarage();
            if (SelectedGarageVehicle == v) ShowLastFaults(v);
        }

        private void SaveGarageFields()
        {
            var v = SelectedGarageVehicle;
            if (v == null) return;
            string vin = garageFields["VIN"].Text.Trim();
            if (vin.Length > 0 && !VinDecoder.Decode(vin).Valid)
            {
                Msg.Show(this, VinDecoder.Decode(vin).Error, "Opslaan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var other = vin.Length > 0 ? garage.FindByVin(vin) : null;
            if (other != null && other != v)
            {
                Msg.Show(this, $"Dit VIN hoort al bij '{other.DisplayName}'.", "Opslaan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            v.Name = garageFields["Naam"].Text.Trim(); v.Make = garageFields["Merk"].Text.Trim(); v.Model = garageFields["Model"].Text.Trim();
            v.Year = garageFields["Bouwjaar"].Text.Trim(); v.Engine = garageFields["Motor"].Text.Trim(); v.Plate = garageFields["Kenteken"].Text.Trim();
            v.Vin = vin; v.Notes = garageFields["Notities"].Text;
            v.ProfileName = cbGarageProfile.SelectedIndex > 0 && cbGarageProfile.SelectedIndex - 1 < profiles.Count ? profiles[cbGarageProfile.SelectedIndex - 1].Name : "";
            SaveGarage();
            FillGarageList(v);
            if (v == currentVehicle) { UpdateVehicleLabel(); ApplyVehicleProfile(); }
            SetStatus($"'{v.DisplayName}' opgeslagen.");
        }

        private void FillFieldsFromVin()
        {
            var vi = VinDecoder.Decode(garageFields["VIN"].Text);
            if (!vi.Valid) { Msg.Show(this, vi.Error, "Invullen uit VIN", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (vi.Manufacturer != null) garageFields["Merk"].Text = vi.Manufacturer;
            if (vi.Model != null) garageFields["Model"].Text = vi.Model;
            if (vi.ModelYear != null) garageFields["Bouwjaar"].Text = vi.ModelYear;
        }

        /// <summary>
        /// Oudere versies vulden het bouwjaar altijd uit positie 10 van het VIN, ook waar dat niet klopt (bv. Mazda
        /// voor Europa: 2001 i.p.v. 2014). Staat er precies dat automatisch afgeleide jaar en geeft het VIN nu geen
        /// betrouwbaar jaar, dan wordt het leeggemaakt. Een zelf ingevuld ander jaar blijft staan.
        /// </summary>
        private void CleanUnreliableVinYears()
        {
            bool changed = false;
            foreach (var v in garage.Vehicles)
            {
                if (string.IsNullOrEmpty(v.Vin) || string.IsNullOrEmpty(v.Year)) continue;
                if (v.Year == VinDecoder.LegacyYear(v.Vin) && VinDecoder.Decode(v.Vin).ModelYear == null)
                {
                    Log($"Bouwjaar {v.Year} van {v.DisplayName} verwijderd: dat kwam uit het VIN, maar dit merk zet daar geen bouwjaar in. Vul het zelf in bij 'Mijn auto's'.");
                    v.Year = "";
                    changed = true;
                }
            }
            if (changed) SaveGarage();
        }

        private static void FillFromVin(GarageVehicle v, VinInfo vi)
        {
            if (!vi.Valid) return;
            if (string.IsNullOrEmpty(v.Make) && vi.Manufacturer != null) v.Make = vi.Manufacturer;
            if (string.IsNullOrEmpty(v.Model) && vi.Model != null) v.Model = vi.Model;
            if (string.IsNullOrEmpty(v.Year) && vi.ModelYear != null) v.Year = vi.ModelYear;
        }

        private void NewVehicle()
        {
            string name = Prompt("Nieuwe auto", "Geef de auto een naam, bv. 'Lexus GS430' of 'BMW E39 528i'. De rest vul je daarna in.", "", vin: false);
            if (string.IsNullOrWhiteSpace(name)) return;
            var v = new GarageVehicle { Name = name.Trim() };
            garage.Vehicles.Add(v);
            SaveGarage();
            FillGarageList(v);
            if (obd != null && currentVehicle == null &&
                Msg.Show(this, $"Is '{v.Name}' de auto waarmee je nu verbonden bent?", "Nieuwe auto", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                LinkVehicle(v);
        }

        private void LinkToCurrentConnection()
        {
            var v = SelectedGarageVehicle;
            if (v == null) { Msg.Show(this, "Kies eerst links de auto waarmee je verbonden bent.", "Koppelen", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (currentVehicle != null && currentVehicle != v &&
                Msg.Show(this, $"De verbonden auto is nu gekoppeld aan '{currentVehicle.DisplayName}'. Toch koppelen aan '{v.DisplayName}'?",
                    "Koppelen", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            LinkVehicle(v);
        }

        private void LinkVehicle(GarageVehicle v)
        {
            if (!string.IsNullOrEmpty(lastVin) && string.IsNullOrEmpty(v.Vin) && garage.FindByVin(lastVin) == null) { v.Vin = lastVin; FillFromVin(v, VinDecoder.Decode(lastVin)); }
            if (!string.IsNullOrEmpty(lastFingerprint))
                foreach (var o in garage.Vehicles.Where(o => o != v && o.Fingerprint == lastFingerprint)) o.Fingerprint = "";
            currentVehicle = v;
            UpdateVehicleSeen(v);
            SaveGarage();
            FillGarageList(v);
            UpdateVehicleLabel();
            ApplyVehicleProfile();
            Log($"Verbonden auto gekoppeld aan '{v.DisplayName}'.");
        }

        private void DeleteVehicle()
        {
            var v = SelectedGarageVehicle;
            if (v == null) return;
            if (Msg.Show(this, $"'{v.DisplayName}' en de hele geschiedenis ervan verwijderen?\n\n(Er blijft één reservekopie van het vorige bestand bewaard: garage.json.bak.)",
                    "Verwijderen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            garage.Vehicles.Remove(v);
            if (currentVehicle == v) { currentVehicle = null; UpdateVehicleLabel(); }
            SaveGarage();
            FillGarageList();
            ShowGarageVehicle(null);
        }

        private void ExportGarage()
        {
            using (var dlg = new SaveFileDialog { Filter = "Garage (*.json)|*.json", FileName = $"mijn-autos-{DateTime.Now:yyyyMMdd}.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                garage.Export(dlg.FileName);
                SetStatus($"{garage.Vehicles.Count} auto('s) geëxporteerd naar {dlg.FileName}");
            }
        }

        private void ImportGarage()
        {
            using (var dlg = new OpenFileDialog { Filter = "Garage (*.json)|*.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var (added, updated) = garage.Import(dlg.FileName);
                    SaveGarage();
                    FillGarageList();
                    Msg.Show(this, $"{added} auto('s) toegevoegd, {updated} bijgewerkt.", "Importeren", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { Msg.Show(this, "Importeren mislukt: " + ex.Message, "Importeren", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        private void SaveGarage()
        {
            try { garage.Save(); }
            catch (Exception ex) { Log("Garage opslaan mislukt: " + ex.Message); SetStatus("Garage opslaan mislukt: " + ex.Message); }
        }

        private string lastFingerprint;

        /// <summary>Herkent de verbonden auto (VIN, anders vingerafdruk) of slaat hem nieuw op.</summary>
        private void IdentifyVehicle(string vin, string calId)
        {
            lastFingerprint = Garage.MakeFingerprint(elm.ProtocolNumber, calId, supported);
            var v = garage.FindByVin(vin) ?? (string.IsNullOrEmpty(vin) ? garage.FindByFingerprint(lastFingerprint) : null);
            bool isNew = false;
            if (v == null && !string.IsNullOrEmpty(vin) && VinDecoder.Decode(vin).Valid)
            {
                v = new GarageVehicle { Vin = vin, Name = elm.IsDemo ? "Demo-auto (simulator)" : "" };
                FillFromVin(v, VinDecoder.Decode(vin));
                garage.Vehicles.Add(v);
                isNew = true;
            }
            currentVehicle = v;
            if (v != null)
            {
                UpdateVehicleSeen(v);
                SaveGarage();
                Log(isNew ? $"Nieuwe auto opgeslagen in 'Mijn auto's': {v.DisplayName}" : $"Bekende auto herkend: {v.DisplayName}");
                ApplyVehicleProfile();
            }
            else Log("Auto niet herkend (geen VIN). Koppel hem in 'Mijn auto's' om hem de volgende keer te herkennen.");
            UpdateVehicleLabel();
            FillGarageList(v);
        }

        private void UpdateVehicleSeen(GarageVehicle v)
        {
            v.LastSeen = DateTime.Now;
            if (elm != null)
            {
                v.Protocol = elm.ProtocolNumber;
                v.ProtocolName = elm.ProtocolName;
                if (string.IsNullOrEmpty(v.Vin) && !string.IsNullOrEmpty(lastFingerprint)) v.Fingerprint = lastFingerprint;
            }
        }

        /// <summary>Kiest het profiel van de auto en zet de bekende modules klaar.</summary>
        private void ApplyVehicleProfile()
        {
            var v = currentVehicle;
            if (v == null || cbProfile == null) return;
            var p = profiles.FirstOrDefault(x => x.Name == v.ProfileName);
            if (p != null && p != CurrentProfile) cbProfile.SelectedItem = p;
            if (v.Modules.Count > 0 && CurrentProfile != null && v.Modules.All(m => m.Extended == CurrentProfile.IsBmw) && modCts == null)
            {
                modules = v.Modules.Select(m => m.ToModule()).ToList();
                ShowModules();
                lblModProgress.Text = $"{modules.Count} bekende module(s) van {v.DisplayName} – klik 'Foutcodes opnieuw lezen'";
            }
        }

        private async Task<double?> ReadOdometerAsync()
        {
            try
            {
                if (obd == null || !supported.Contains(0xA6) || !Pids.ByPid.TryGetValue(0xA6, out var def)) return null;
                return def.TryDecode(await obd.ReadPidAsync(0xA6), out double km) ? km : (double?)null;
            }
            catch { return null; }
        }

        private async Task RecordHistoryAsync(string source, IEnumerable<string> codes)
        {
            var v = currentVehicle;
            if (v == null) return;
            Garage.AddRecord(v, new GarageRecord { Date = DateTime.Now, Source = source, Odometer = await ReadOdometerAsync(), Codes = codes.ToList() });
            v.LastSeen = DateTime.Now;
            SaveGarage();
            if (SelectedGarageVehicle == v) ShowGarageVehicle(v);
            FillGarageList();
        }
        private string lastVin;

        private void ShowVehicle(string vin)
        {
            lastVin = vin;
            UpdateVehicleLabel();
        }

        private void UpdateVehicleLabel()
        {
            string dec = lastVin == null ? null : VinDecoder.Decode(lastVin).Summary;
            string name = currentVehicle?.DisplayName;
            info["Voertuig"].Text = name != null ? (dec != null && dec != name ? $"{name}   ({dec})" : name)
                : dec ?? (obd != null ? "Onbekende auto – koppel hem in het tabblad 'Mijn auto's'" : "–");
            UpdateHome();
        }

        private void DecodeVinManually()
        {
            string vin = Prompt("VIN decoderen",
                "Voer het chassisnummer (17 tekens) in. Je vindt het op het kentekenbewijs, onder de voorruit of in de deurstijl.",
                lastVin ?? "");
            if (vin == null) return;
            var vi = VinDecoder.Decode(vin);
            if (!vi.Valid) { Msg.Show(this, vi.Error, "VIN decoderen", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            info["VIN (chassisnummer)"].Text = vi.Vin + (obd == null ? "  (handmatig ingevoerd)" : "");
            bool connected = obd != null || ds2 != null;
            if (connected && currentVehicle != null && string.IsNullOrEmpty(currentVehicle.Vin))
            {
                currentVehicle.Vin = vi.Vin;
                FillFromVin(currentVehicle, vi);
                SaveGarage();
            }
            else if (!connected) currentVehicle = garage.FindByVin(vi.Vin);
            ShowVehicle(vi.Vin);
            if (ds2 == null)
            {
                SelectProfileForVin(vi.Vin);
                ApplyVehicleProfile();
            }
            FillGarageList();
            ShowDs2Overview();   // bij DS2: VIN en auto direct op het Overzicht
            tabs.SelectedTab = pageOverview;
        }

        private void LookupVinOnline()
        {
            if (string.IsNullOrEmpty(lastVin))
            {
                Msg.Show(this, "Er is nog geen VIN bekend. Verbind met de auto of gebruik 'VIN decoderen…'.", "Online opzoeken", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var answer = Msg.Show(this,
                "Het VIN wordt naar het klembord gekopieerd en de gratis VIN-decoder van de Amerikaanse NHTSA wordt in je browser geopend. " +
                "Plak het VIN daar (Ctrl+V) in het zoekveld.\n\n" +
                "De app stuurt zelf niets naar internet. De NHTSA-decoder is het meest compleet voor auto's voor de Amerikaanse markt; " +
                "bij Europese auto's geeft hij vaak alleen merk, model en motor.\n\nDoorgaan?",
                "Online opzoeken", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (answer != DialogResult.OK) return;
            try { Clipboard.SetText(lastVin); } catch { }
            try { Process.Start("https://vpic.nhtsa.dot.gov/decoder/"); } catch { }
        }

        /// <summary>Eenvoudig invoervenster.</summary>
        private string Prompt(string title, string text, string value, bool vin = true)
        {
            text = Lang.T(text);
            int textH = Math.Max(S(44), TextRenderer.MeasureText(text, Font, new Size(S(436), 0), TextFormatFlags.WordBreak).Height + S(6));
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(S(460), textH + S(106)), Font = Font })
            {
                var lbl = new Label { Text = text, Left = S(12), Top = S(10), Width = S(436), Height = textH };
                var tb = new TextBox
                {
                    Text = value, Left = S(12), Top = textH + S(16), Width = S(436),
                    CharacterCasing = vin ? CharacterCasing.Upper : CharacterCasing.Normal, MaxLength = vin ? 20 : 60,
                    Font = vin ? new Font("Consolas", 11F) : new Font("Segoe UI", 10F)
                };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = S(276), Top = textH + S(61), Width = S(80), Height = S(30) };
                var cancel = new Button { Text = "Annuleren", DialogResult = DialogResult.Cancel, Left = S(366), Top = textH + S(61), Width = S(82), Height = S(30) };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                Lang.Apply(f);
                Theme.ApplyForm(f);
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }
        private async Task UpdateVoltageAsync()
        {
            if (elm == null) return;
            var v = await elm.ReadVoltageAsync();
            lastVoltage = v;
            string txt = v.HasValue ? $"{v.Value:0.0} V" : "–";
            stVoltage.Text = "Accu: " + txt;
            if (info.TryGetValue("Accuspanning", out var l))
                l.Text = v.HasValue ? $"{txt}  ({(v < 12.0 ? "laag" : v > 13.2 ? "motor draait / laadt" : "contact aan, motor uit")})" : "–";
        }

        private static string ObdStandard(byte b)
        {
            switch (b)
            {
                case 1: return "OBD-II (CARB, VS)";
                case 2: return "OBD (EPA, VS)";
                case 3: return "OBD en OBD-II";
                case 4: return "OBD-I";
                case 5: return "Geen OBD-norm";
                case 6: return "EOBD (Europa)";
                case 7: return "EOBD en OBD-II";
                case 8: return "EOBD en OBD";
                case 9: return "EOBD, OBD en OBD-II";
                case 10: return "JOBD (Japan)";
                case 11: return "JOBD en OBD-II";
                case 12: return "JOBD en EOBD";
                case 13: return "JOBD, EOBD en OBD-II";
                case 17: return "EMD";
                case 18: return "EMD+";
                case 19: return "HD OBD-C";
                case 20: return "HD OBD";
                case 21: return "WWH OBD";
                case 23: return "HD EOBD-I";
                case 24: return "HD EOBD-I N";
                case 25: return "HD EOBD-II";
                case 26: return "HD EOBD-II N";
                case 28: return "OBDBr-1 (Brazilië)";
                case 29: return "OBDBr-2 (Brazilië)";
                case 33: return "EOBD (Euro 6)";
                default: return $"Code {b}";
            }
        }

        private static string FuelType(byte b)
        {
            string[] t = { "Niet beschikbaar", "Benzine", "Methanol", "Ethanol", "Diesel", "LPG", "CNG", "Propaan", "Elektrisch",
                           "Bi-fuel benzine", "Bi-fuel methanol", "Bi-fuel ethanol", "Bi-fuel LPG", "Bi-fuel CNG", "Bi-fuel propaan",
                           "Bi-fuel elektrisch", "Bi-fuel benzine/elektrisch", "Hybride benzine", "Hybride ethanol", "Hybride diesel",
                           "Hybride elektrisch", "Hybride gemengd", "Hybride regeneratief", "Bi-fuel diesel" };
            return b < t.Length ? t[b] : $"Code {b}";
        }

        // ---------- Foutcodes ----------
        private async Task ReadDtcsAsync()
        {
            var warnings = new List<string>();
            var list = await obd.ReadAllDtcsAsync(w => warnings.Add(w));
            lastEngineDtcs = list;
            lvDtc.BeginUpdate();
            lvDtc.Items.Clear();
            foreach (var d in list)
            {
                var it = new ListViewItem(d.Code) { Tag = d };
                it.SubItems.Add(d.Kind);
                it.SubItems.Add(DtcDatabase.SystemName(d.Code));
                it.SubItems.Add(d.Description);
                it.ForeColor = d.Kind == "Opgeslagen" ? Color.Firebrick : d.Kind == "Permanent" ? Color.Purple : Color.DarkOrange;
                lvDtc.Items.Add(it);
            }
            if (list.Count == 0)
            {
                var it = new ListViewItem("—") { ForeColor = Color.DarkGreen };
                it.SubItems.Add(""); it.SubItems.Add("");
                it.SubItems.Add("Geen foutcodes gevonden.");
                lvDtc.Items.Add(it);
            }
            lvDtc.EndUpdate();
            Lang.ApplyList(lvDtc);
            string summary = $"{list.Count(d => d.Kind == "Opgeslagen")} opgeslagen, {list.Count(d => d.Kind == "In afwachting")} in afwachting, {list.Count(d => d.Kind == "Permanent")} permanent";
            if (warnings.Count > 0) summary += "   (" + string.Join("; ", warnings) + ")";
            SetStatus("Foutcodes: " + summary);
            Log("Foutcodes gelezen: " + summary + (list.Count > 0 ? " → " + string.Join(", ", list.Select(d => d.Code)) : ""));
            await RecordHistoryAsync("Motor", list.Select(d => $"{d.Code} ({d.Kind.ToLowerInvariant()})"));
            StoreLastFaults("Motor", null, EngineFaults(list));

            var ms = await obd.ReadMonitorStatusAsync();

            lastMonitor = ms;
            if (ms != null)
            {
                lblMil.Text = ms.Mil ? $"⚠  Motorstoringslampje (MIL) AAN  –  {ms.DtcCount} bevestigde foutcode(s)" : $"✓  Motorstoringslampje (MIL) UIT  –  {ms.DtcCount} bevestigde foutcode(s)";
                lblMil.BackColor = ms.Mil ? Color.FromArgb(255, 228, 225) : Color.FromArgb(225, 245, 228);
                lblMil.ForeColor = ms.Mil ? Color.Firebrick : Color.DarkGreen;
            }
        }

        private async Task ClearDtcsAsync()
        {
            var answer = Msg.Show(this,
                "Weet je zeker dat je de foutcodes wilt wissen?\n\n" +
                "Dit wist in de motorregeling:\n" +
                "  • opgeslagen en wachtende foutcodes\n" +
                "  • freeze-frame gegevens\n" +
                "  • de status van alle readiness-monitors (keuringsgereedheid)\n\n" +
                "Zet het contact AAN, maar laat de motor UIT staan.\n\n" +
                "Is de oorzaak niet opgelost, dan komt de storing terug. Permanente codes kun je niet wissen; " +
                "die verdwijnen pas als de auto zelf vaststelt dat de storing weg is.",
                "Foutcodes wissen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            var choice = ConfirmWipeFinal("alle foutcodes van de motorregeling (opgeslagen en wachtend) en het freeze frame");
            if (choice == WipeChoice.Cancel) return;

            await StopLiveAsync();
            if (choice == WipeChoice.SaveAndWipe)
            {
                // Eerst actueel lezen en opslaan; lukt dat niet, dan niet wissen.
                var current = await obd.ReadAllDtcsAsync(null);
                var faults = EngineFaults(current);
                if (!await SaveFaultsBeforeWipeAsync("Motor – opgeslagen vóór wissen", faults)) return;
            }
            bool ok = await obd.ClearDtcsAsync();
            Log(ok ? "Foutcodes gewist (mode 04 bevestigd)." : "Wissen foutcodes niet bevestigd door de auto.");
            if (ok) await RecordHistoryAsync("Motor – gewist", new string[0]);
            if (ok)
            {
                await ReadDtcsAsync();
                lvFreeze.Items.Clear();
                Msg.Show(this, "De foutcodes zijn gewist.\n\nTip: start de motor en controleer of het storingslampje uit blijft.", "Foutcodes wissen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                Msg.Show(this, "De auto heeft het wissen niet bevestigd.\n\nVeel auto's weigeren dit als de motor draait. " +
                    "Zet de motor uit, het contact aan en probeer het opnieuw.", "Foutcodes wissen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ---------- Wissen: tweede bevestiging en opslaan vóór wissen ----------
        private enum WipeChoice { Cancel, WipeOnly, SaveAndWipe }

        /// <summary>
        /// Tweede, laatste bevestiging vóór het wissen, met de keuze om de foutcodes eerst op te slaan.
        /// 'Annuleren' is de standaardknop (Enter/Esc wist nooit).
        /// </summary>
        private WipeChoice ConfirmWipeFinal(string what)
        {
            string text = Lang.T("Laatste controle") + "\n\n" + Lang.T($"Je staat op het punt om te wissen: {what}.") + "\n\n" +
                          Lang.T("Wil je de foutcodes eerst opslaan? Ze komen dan als tekstbestand op deze computer en bij de auto in 'Mijn auto's'.") +
                          "\n\n" + Lang.T("Dit kan niet ongedaan worden gemaakt.");
            if (Msg.Suppress)
            {
                // Tests: nooit een venster; antwoord uit de testwachtrij (Yes = opslaan en wissen, No = alleen wissen).
                lock (Msg.Suppressed) Msg.Suppressed.Add("[" + Lang.T("Laatste controle") + "] " + text);
                var a = Msg.TestAnswers.Count > 0 ? Msg.TestAnswers.Dequeue() : DialogResult.Cancel;
                return a == DialogResult.Yes ? WipeChoice.SaveAndWipe : a == DialogResult.No ? WipeChoice.WipeOnly : WipeChoice.Cancel;
            }
            using (var f = new Form
            {
                Text = Lang.T("Laatste controle"), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font, ClientSize = new Size(S(520), S(230))
            })
            {
                var icon = new PictureBox { Image = SystemIcons.Warning.ToBitmap(), Left = S(16), Top = S(16), Width = S(32), Height = S(32), SizeMode = PictureBoxSizeMode.Zoom };
                var lbl = new Label { Text = text, Left = S(60), Top = S(14), Width = S(444), Height = S(150) };
                var btnSave = new Button { Text = Lang.T("Opslaan en wissen"), DialogResult = DialogResult.Yes, Left = S(60), Top = S(180), Width = S(150), Height = S(32) };
                var btnWipe = new Button { Text = Lang.T("Alleen wissen"), DialogResult = DialogResult.No, Left = S(220), Top = S(180), Width = S(130), Height = S(32), ForeColor = Color.Firebrick };
                var btnCancel = new Button { Text = Lang.T("Annuleren"), DialogResult = DialogResult.Cancel, Left = S(374), Top = S(180), Width = S(130), Height = S(32) };
                f.Controls.AddRange(new Control[] { icon, lbl, btnSave, btnWipe, btnCancel });
                f.CancelButton = btnCancel;
                f.AcceptButton = btnCancel;     // Enter = annuleren
                f.ActiveControl = btnCancel;
                Theme.ApplyForm(f);
                var r = f.ShowDialog(this);
                return r == DialogResult.Yes ? WipeChoice.SaveAndWipe : r == DialogResult.No ? WipeChoice.WipeOnly : WipeChoice.Cancel;
            }
        }

        private static List<SavedFault> EngineFaults(IEnumerable<DtcEntry> list)
            => list.Select(d => new SavedFault { Date = DateTime.Now, Source = "Motor", Code = d.Code, Status = d.Kind, Description = d.Description }).ToList();

        private static List<SavedFault> ModuleFaults(IEnumerable<EcuModule> mods)
            => mods.SelectMany(m => m.Dtcs.Select(d => new SavedFault { Date = DateTime.Now, Source = "Alle modules", Module = m.Label, Code = d.Code, Status = d.Status, Description = d.Description })).ToList();

        private static List<SavedFault> Ds2Faults(IEnumerable<Ds2Module> mods)
            => mods.Where(m => m.HasFaults == true)
                   .Select(m => new SavedFault { Date = DateTime.Now, Source = "BMW DS2", Module = m.Label, Code = "DS2", Status = "fouten", Description = m.Faults }).ToList();

        /// <summary>
        /// Slaat foutcodes op als tekstbestand en bij de auto (geschiedenis). Geeft false als opslaan mislukt;
        /// dan wordt er ook niet gewist.
        /// </summary>
        private async Task<bool> SaveFaultsBeforeWipeAsync(string what, List<SavedFault> faults)
        {
            try
            {
                double? km = await ReadOdometerAsync();
                string adapter = elm?.AdapterVersion ?? (ds2 != null ? "K+DCAN/KKL (DS2)" : null);
                string file = Garage.ArchiveFaults(currentVehicle, what, faults, km, adapter);
                if (currentVehicle != null)
                    await RecordHistoryAsync(what, faults.Select(f => (string.IsNullOrEmpty(f.Module) ? "" : f.Module.Split(' ')[0] + ":") + f.Code));
                Log($"Foutcodes opgeslagen vóór wissen: {file}");
                SetStatus(Lang.T("Opgeslagen in: ") + file);
                return true;
            }
            catch (Exception ex)
            {
                Msg.Show(this, "Opslaan is mislukt, daarom is er niets gewist:\n\n" + ex.Message, "Opslaan en wissen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private async Task ReadFreezeFrameAsync()
        {
            var (dtc, values) = await obd.ReadFreezeFrameAsync();
            lvFreeze.BeginUpdate();
            lvFreeze.Items.Clear();
            if (dtc == null)
            {
                grpFreeze.Text = "Freeze frame: geen gegevens opgeslagen";
            }
            else
            {
                grpFreeze.Text = $"Freeze frame – vastgelegd bij foutcode {dtc} ({DtcDatabase.Describe(dtc)})";
                foreach (var (def, v) in values)
                {
                    var it = new ListViewItem(def.Name);
                    it.SubItems.Add(def.IsText ? def.Text(new[] { (byte)v }) : v.ToString(def.Format));
                    it.SubItems.Add(def.Unit);
                    lvFreeze.Items.Add(it);
                }
            }
            lvFreeze.EndUpdate();
            Lang.ApplyList(lvFreeze);
        }

        private void ExportReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("OBD-2 DIAGNOSERAPPORT");
            sb.AppendLine("Datum: " + DateTime.Now.ToString("dd-MM-yyyy HH:mm"));
            sb.AppendLine(new string('=', 60));
            foreach (var kv in info) sb.AppendLine($"{kv.Key,-22}: {kv.Value.Text}");
            sb.AppendLine();
            sb.AppendLine(lblMil.Text);
            sb.AppendLine();
            sb.AppendLine("FOUTCODES");
            sb.AppendLine(new string('-', 60));
            foreach (ListViewItem it in lvDtc.Items)
                sb.AppendLine($"{it.Text,-7} {it.SubItems[1].Text,-14} {it.SubItems[3].Text}");
            if (lvDtc.Items.Count == 0) sb.AppendLine("(niet gelezen)");
            sb.AppendLine();
            sb.AppendLine(grpFreeze.Text.ToUpperInvariant());
            sb.AppendLine(new string('-', 60));
            foreach (ListViewItem it in lvFreeze.Items)
                sb.AppendLine($"{it.Text,-42} {it.SubItems[1].Text,10} {it.SubItems[2].Text}");
            sb.AppendLine();
            sb.AppendLine("READINESS-MONITORS");
            sb.AppendLine(new string('-', 60));
            foreach (ListViewItem it in lvReady.Items)
                sb.AppendLine($"{it.Text,-30} {it.SubItems[1].Text}");
            SaveText(Lang.T(sb.ToString()), "obd-rapport");
        }

        // ---------- Live data ----------
        private void FillPidList(bool defaults = false)
        {
            if (clbPids == null) return;
            var prev = new HashSet<int>(clbPids.CheckedItems.Cast<PidDef>().Select(p => p.Pid));
            bool useDefaults = defaults || prev.Count == 0;
            clbPids.BeginUpdate();
            clbPids.Items.Clear();
            foreach (var def in Pids.All)
            {
                bool isSupported = supported.Contains(def.Pid);
                if (supported.Count > 0 && !isSupported && !chkAllPids.Checked) continue;
                bool check = useDefaults ? DefaultLivePids.Contains(def.Pid) && (supported.Count == 0 || isSupported) : prev.Contains(def.Pid);
                clbPids.Items.Add(def, check);
            }
            clbPids.EndUpdate();
        }

        private async Task ToggleLiveAsync()
        {
            if (liveCts != null) { await StopLiveAsync(); return; }
            liveTask = RunLiveAsync();
            await liveTask;
        }

        private async Task StopLiveAsync()
        {
            if (liveCts == null) return;
            liveCts.Cancel();
            var t = liveTask;
            if (t != null) { try { await t; } catch { } }
        }

        private void BuildLiveGrid(List<PidDef> defs)
        {
            grid.Rows.Clear();
            liveItems.Clear();
            int charted = 0;
            foreach (var def in defs)
            {
                bool chartIt = charted < 2 && !def.IsText;
                int i = grid.Rows.Add(chartIt, $"{def.Pid:X2}", def.Name, "…", def.Unit, "", "");
                if (def.IsText)
                {
                    // Statustekst: kleiner lettertype, mag over twee regels lopen.
                    grid.Rows[i].Cells["Chart"].ReadOnly = true;
                    grid.Rows[i].Cells["Value"].Style = new DataGridViewCellStyle { Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), WrapMode = DataGridViewTriState.True, Alignment = DataGridViewContentAlignment.MiddleLeft };
                    grid.Rows[i].Height = S(40);
                }
                else charted++;
                var series = new Series("s" + def.Pid) { ChartType = SeriesChartType.FastLine, BorderWidth = 2, XValueType = ChartValueType.Double };
                liveItems.Add(new LiveItem { Def = def, Row = grid.Rows[i], Series = series });
            }
            RebuildChart();
        }

        private bool rebuildingChart;

        private void RebuildChart()
        {
            if (rebuildingChart) return;
            rebuildingChart = true;
            try { RebuildChartCore(); } finally { rebuildingChart = false; }
        }

        private void RebuildChartCore()
        {
            chart.Series.Clear();
            chart.ChartAreas.Clear();
            int idx = 0;
            foreach (var it in liveItems)
            {
                bool on = it.Row.Cells["Chart"].Value is bool b && b;
                if (on && it.Def.IsText) { it.Row.Cells["Chart"].Value = false; continue; }
                if (!on) continue;
                if (idx >= 4)
                {
                    it.Row.Cells["Chart"].Value = false;
                    continue;
                }
                var area = new ChartArea("a" + idx) { BackColor = Color.White };
                Theme.DarkArea(area);
                area.AxisX.LabelStyle.Format = "0";
                area.AxisX.MajorGrid.LineColor = Color.Gainsboro;
                area.AxisY.MajorGrid.LineColor = Color.Gainsboro;
                area.AxisX.IsMarginVisible = false;
                area.AxisY.IsStartedFromZero = false;
                area.AxisY.Title = it.Def.Unit;
                area.AxisY.TitleFont = new Font("Segoe UI", 8F);
                area.AxisY.TitleForeColor = Palette[idx];
                area.AxisX.LabelStyle.Font = area.AxisY.LabelStyle.Font = new Font("Segoe UI", 8F);
                area.AxisX.Title = idx == 0 ? Lang.T("tijd (s)") : "";
                chart.ChartAreas.Add(area);
                it.Series.ChartArea = area.Name;
                it.Series.Color = Palette[idx];
                it.Series.LegendText = $"{it.Def.Name} [{it.Def.Unit}]";
                chart.Series.Add(it.Series);
                idx++;
            }
        }

        private async Task RunLiveAsync()
        {
            var defs = clbPids.CheckedItems.Cast<PidDef>().ToList();
            if (defs.Count == 0) { Msg.Show(this, "Vink eerst één of meer parameters aan in de lijst links.", "Live data"); return; }

            StreamWriter csv = null;
            if (chkCsv.Checked)
            {
                using (var dlg = new SaveFileDialog { Filter = "CSV-bestand (*.csv)|*.csv", FileName = $"obd-live-{DateTime.Now:yyyyMMdd-HHmmss}.csv" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    csv = new StreamWriter(dlg.FileName, false, new UTF8Encoding(true));
                }
                string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
                csv.WriteLine("Tijd" + sep + "Seconden" + sep + string.Join(sep, defs.Select(d => $"{d.Name} [{d.Unit}]")));
            }

            BuildLiveGrid(defs);
            liveCts = new CancellationTokenSource();
            var token = liveCts.Token;
            btnLive.Text = "■  Stop";
            btnLive.ForeColor = Color.Firebrick;
            clbPids.Enabled = chkCsv.Enabled = chkAllPids.Enabled = false;
            var sw = Stopwatch.StartNew();
            Log($"Live data gestart: {defs.Count} parameters" + (csv != null ? " (met CSV-opname)" : ""));

            try
            {
                while (!token.IsCancellationRequested && obd != null)
                {
                    long cycleStart = sw.ElapsedMilliseconds;
                    var values = new string[liveItems.Count];
                    for (int i = 0; i < liveItems.Count && !token.IsCancellationRequested; i++)
                    {
                        var it = liveItems[i];
                        byte[] data = await obd.ReadPidAsync(it.Def.Pid);
                        double t = sw.Elapsed.TotalSeconds;
                        if (it.Def.IsText && data != null && data.Length >= it.Def.Bytes)
                        {
                            string txt = Lang.T(it.Def.Text(data));
                            it.Row.Cells["Value"].Value = txt;
                            values[i] = txt;
                        }
                        else if (it.Def.TryDecode(data, out double v))
                        {
                            it.Min = Math.Min(it.Min, v);
                            it.Max = Math.Max(it.Max, v);
                            it.Row.Cells["Value"].Value = v.ToString(it.Def.Format);
                            it.Row.Cells["Min"].Value = it.Min.ToString(it.Def.Format);
                            it.Row.Cells["Max"].Value = it.Max.ToString(it.Def.Format);
                            it.Series.Points.AddXY(t, v);
                            if (it.Series.Points.Count > 600) it.Series.Points.RemoveAt(0);
                            values[i] = v.ToString(it.Def.Format);
                        }
                        else
                        {
                            it.Row.Cells["Value"].Value = "geen data";
                            values[i] = "";
                        }
                    }
                    // Kopie: tijdens het herberekenen kan de grafiek opnieuw worden opgebouwd (grafiekvenster, vinkjes).
                    // Alleen cosmetisch (assen bijwerken): een fout hier mag live data nooit stoppen.
                    foreach (var a in chart.ChartAreas.ToList())
                    {
                        if (!chart.ChartAreas.Contains(a)) continue;
                        try { a.RecalculateAxesScale(); } catch (Exception) { }
                    }

                    if (csv != null)
                    {
                        string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
                        csv.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + sep + sw.Elapsed.TotalSeconds.ToString("0.000") + sep + string.Join(sep, values));
                    }

                    long cycleMs = sw.ElapsedMilliseconds - cycleStart;
                    lblRate.Text = $"Cyclus: {cycleMs} ms  –  {(cycleMs > 0 ? liveItems.Count * 1000.0 / cycleMs : 0):0.0} waarden/s" +
                                   (csv != null ? "   ●  opname loopt" : "");
                    int wait = (int)numInterval.Value - (int)cycleMs;
                    if (wait > 0) { try { await Task.Delay(wait, token); } catch (TaskCanceledException) { } }
                }
            }
            catch (Exception ex)
            {
                SetStatus("Live data gestopt: " + ex.Message);
                Log("Live data gestopt: " + ex.Message);
                Log("Details: " + ex.GetType().Name + " " + ex.StackTrace?.Replace("\r\n", " | "));
                if (obd == null) Msg.Show(this, "Live data gestopt: " + ex.Message, "Live data", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                csv?.Dispose();
                liveCts = null;
                liveTask = null;
                btnLive.Text = "▶  Start";
                btnLive.ForeColor = SystemColors.ControlText;
                btnLive.Enabled = obd != null;
                clbPids.Enabled = chkCsv.Enabled = chkAllPids.Enabled = true;
                Log("Live data gestopt.");
            }
        }

        // ---------- Geavanceerd ----------
        private static readonly string[] RiskyPrefixes = { "04", "08", "10", "11", "14", "27", "28", "2E", "2F", "31", "34", "35", "36", "37", "3B", "3D", "85", "ATPP", "ATBRD", "ATSD", "ATWS" };

        private async Task SendTerminalAsync()
        {
            string cmd = txtCmd.Text.Trim();
            if (cmd.Length == 0 || elm == null) return;
            string compact = cmd.Replace(" ", "").ToUpperInvariant();
            if (RiskyPrefixes.Any(p => compact.StartsWith(p)))
            {
                var a = Msg.Show(this,
                    $"Het commando '{cmd}' kan iets in de auto of de adapter wijzigen (wissen, schrijven, resetten of een routine starten).\n\n" +
                    "Weet je zeker dat je dit wilt versturen?", "Bevestigen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (a != DialogResult.Yes) return;
            }
            txtCmd.Clear();
            termHistory.Remove(cmd);
            termHistory.Add(cmd);
            termHistoryPos = termHistory.Count;
            AppendTerm("> " + cmd);
            try
            {
                string resp = await elm.SendAsync(cmd, 10000);
                AppendTerm(resp.Length == 0 ? "(leeg antwoord)" : resp);
                if (compact.StartsWith("ATH") || compact.StartsWith("ATS") || compact.StartsWith("ATE") || compact.StartsWith("ATCAF"))
                    AppendTerm(Lang.T("  ! Let op: deze instelling kan het uitlezen in de andere tabbladen verstoren. Verbind opnieuw om alles te herstellen."));
            }
            catch (Exception ex) { AppendTerm("!! " + ex.Message); }
            AppendTerm("");
        }

        private async Task QuickAsync(string cmd, Control sender)
        {
            if (elm == null) return;
            sender.Enabled = false;
            try
            {
                AppendTerm("> " + cmd);
                AppendTerm(await elm.SendAsync(cmd, 5000));
                AppendTerm("");
            }
            catch (Exception ex) { AppendTerm("!! " + ex.Message); }
            finally { sender.Enabled = elm != null; }
        }

        private async Task ScanEcusAsync()
        {
            await StopLiveAsync();
            lbEcus.Items.Clear();
            var ecus = await obd.ScanEcusAsync();
            foreach (var e in ecus) lbEcus.Items.Add(Lang.T(e));
            if (ecus.Count == 0) lbEcus.Items.Add(Lang.T("Geen regelmodules gevonden."));
            AppendTerm(Lang.T($"Regelmodules die op OBD antwoorden: {ecus.Count}"));
            foreach (var e in ecus) AppendTerm("   " + e);
            AppendTerm("");
        }

        private async Task ReadDidAsync()
        {
            await StopLiveAsync();
            txtDidResult.Text = "Bezig...";
            txtDidResult.Text = await obd.ReadDidAsync(txtHeader.Text.Trim(), txtDid.Text.Trim());
        }

        private void AppendTerm(string text)
        {
            txtTerm.AppendText(text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n") + "\r\n");
        }

        // =====================================================================
        //  Log, status en instellingen
        // =====================================================================
        private void OnTraffic(bool tx, string text)
        {
            if (!logAllTraffic) return;
            logQueue.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {(tx ? ">>" : "<<")} {text.Replace("\r\n", " ⏎ ")}");
        }

        private void Log(string text) => logQueue.Enqueue($"{DateTime.Now:HH:mm:ss.fff} ** {Lang.T(text)}");

        private void FlushLog()
        {
            if (logQueue.IsEmpty || txtLog == null || txtLog.IsDisposed || IsDisposed) return;
            var sb = new StringBuilder();
            while (logQueue.TryDequeue(out var line)) sb.AppendLine(line);
            if (txtLog.TextLength > 400000) txtLog.Text = txtLog.Text.Substring(txtLog.TextLength - 200000);
            txtLog.AppendText(sb.ToString());
        }

        private void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), text); return; }
            stState.Text = text;
        }

        private void SaveText(string text, string baseName)
        {
            using (var dlg = new SaveFileDialog { Filter = "Tekstbestand (*.txt)|*.txt", FileName = $"{baseName}-{DateTime.Now:yyyyMMdd-HHmmss}.txt" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, text, Encoding.UTF8);
                SetStatus("Opgeslagen: " + dlg.FileName);
            }
        }

        private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner", "instellingen.txt");

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsFile)) return;
                var d = File.ReadAllLines(SettingsFile).Select(l => l.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
                if (d.TryGetValue("wifi", out var wa) && wa.Trim().Length > 0 && wa.Trim() != wifiAddress) { wifiAddress = wa.Trim(); RefreshPorts(); }
                if (d.TryGetValue("poort", out var port))
                {
                    int i = cbPort.Items.Cast<object>().ToList().FindIndex(o => (o as PortItem)?.Port == port);
                    if (i >= 0) cbPort.SelectedIndex = i;
                }
                if (d.TryGetValue("baud", out var baud) && int.TryParse(baud, out int bi) && bi < cbBaud.Items.Count) cbBaud.SelectedIndex = bi;
                if (d.TryGetValue("protocol", out var pr) && int.TryParse(pr, out int pi) && pi < cbProtocol.Items.Count) cbProtocol.SelectedIndex = pi;
                if (d.TryGetValue("demo", out var demo)) chkDemo.Checked = demo == "1";
                if (d.TryGetValue("alleenZoeken", out var az)) chkSearchOnly.Checked = az == "1";
                if (d.TryGetValue("aansluiting", out var ak) && int.TryParse(ak, out int ki) && ki >= 0 && ki < cbKind.Items.Count) cbKind.SelectedIndex = ki;
                if (d.TryGetValue("updateRepo", out var ur) && ur.Trim().Length > 0) txtUpdateRepo.Text = ur.Trim();
                if (d.TryGetValue("updateAuto", out var ua)) chkUpdateAuto.Checked = ua == "1";
                if (d.TryGetValue("updateLastCheck", out var lc) && long.TryParse(lc, out long ticks)) updateLastCheck = new DateTime(ticks);
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile));
                File.WriteAllLines(SettingsFile, new[]
                {
                    "poort=" + ((cbPort.SelectedItem as PortItem)?.Port ?? ""),
                    "baud=" + cbBaud.SelectedIndex,
                    "protocol=" + cbProtocol.SelectedIndex,
                    "demo=" + (chkDemo.Checked ? "1" : "0"),
                    "aansluiting=" + cbKind.SelectedIndex,
                    "wifi=" + wifiAddress,
                    "alleenZoeken=" + (chkSearchOnly.Checked ? "1" : "0"),
                    "taal=" + chosenLanguage,
                    "thema=" + (chosenDark ? "donker" : "licht"),
                    "updateRepo=" + txtUpdateRepo.Text.Trim(),
                    "updateAuto=" + (chkUpdateAuto.Checked ? "1" : "0"),
                    "updateLastCheck=" + updateLastCheck.Ticks
                });
            }
            catch { }
        }
    }
}


























