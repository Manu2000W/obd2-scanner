using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Startscherm met grote tegels in plaats van tabbladen. De pagina's zelf blijven TabPages in één
    /// TabControl (zo blijft alle bestaande code werken), alleen de tabjes bovenin worden verborgen.
    /// </summary>
    public sealed partial class MainForm
    {
        private TabPage pageHome;
        private Panel navBar, homeDot;
        private Label lblNavTitle, lblHomeState, lblHomeSub;
        private Button btnHomeConnect, btnNavBack;
        private readonly List<HomeTile> homeTiles = new List<HomeTile>();
        private Label lblBaud, lblProtocol;
        private LinkLabel lnkMoreConn;
        private bool moreConnShown;

        private static readonly Color HomeBack = Color.FromArgb(243, 246, 250);

        private TabPage BuildHomePage()
        {
            var page = new TabPage("Start") { BackColor = HomeBack, Padding = new Padding(S(18), S(14), S(18), S(14)) };

            // ---- Statuskaart: verbonden of niet, met welke auto, en één grote knop ----
            var card = new RoundPanel { Dock = DockStyle.Top, Height = S(104), BackColor = Color.White, Radius = S(12), Padding = new Padding(S(18), S(12), S(18), S(12)) };
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, BackColor = Color.Transparent };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(34)));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            homeDot = new DotPanel { Size = new Size(S(18), S(18)), Anchor = AnchorStyles.None, BackColor = Color.White, ForeColor = Color.Silver };
            lblHomeState = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 15F, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true, Text = "Niet verbonden" };
            lblHomeSub = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F), ForeColor = Color.DimGray, TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true,
                Text = "Sluit de adapter aan, zet het contact aan en klik op Verbinden." };
            btnHomeConnect = new Button { Text = "Verbinden", Size = new Size(S(190), S(52)), Anchor = AnchorStyles.Right, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 12F, FontStyle.Bold), ForeColor = Color.White, BackColor = Color.FromArgb(0, 120, 215), Cursor = Cursors.Hand };
            btnHomeConnect.FlatAppearance.BorderSize = 0;
            btnHomeConnect.Click += async (s, e) => { if (obd != null || ds2 != null) await DisconnectAsync(); else await ConnectAsync(); };
            t.Controls.Add(homeDot, 0, 0); t.SetRowSpan(homeDot, 2);
            t.Controls.Add(lblHomeState, 1, 0);
            t.Controls.Add(lblHomeSub, 1, 1);
            t.Controls.Add(btnHomeConnect, 2, 0); t.SetRowSpan(btnHomeConnect, 2);
            card.Controls.Add(t);

            // ---- Tegels ----
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, BackColor = HomeBack, Padding = new Padding(0, S(12), 0, 0) };
            for (int i = 0; i < 5; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            Color blue = Color.FromArgb(0, 120, 215), orange = Color.FromArgb(222, 110, 20), green = Color.FromArgb(30, 140, 70),
                  purple = Color.FromArgb(120, 70, 190), teal = Color.FromArgb(0, 140, 150), gray = Color.FromArgb(95, 105, 120), brown = Color.FromArgb(150, 95, 50);
            var defs = new (TabPage Page, char Glyph, Color Accent, string Desc)[]
            {
                (pageOverview, '', blue,   "Auto, VIN, motorlampje en readiness"),
                (pageDtc,      '', orange, "Motorstoring lezen en wissen"),
                (pageModules,  '', purple, "ABS, airbag, versnellingsbak en meer"),
                (pageLive,     '', teal,   "Toerental, temperaturen en grafieken"),
                (pageGarage,   '', green,  "Je auto's, geschiedenis en laatste foutcodes"),
                (pageTests,    '', blue,   "Lambdasondes en zelftests van de motor"),
                (pageOlder,    '', brown,  "Toyota/Lexus knippercodes en BMW DS2"),
                (pageAdvanced, '', gray,   "Eigen commando's voor kenners"),
                (pageLog,      '', gray,   "Alles wat de app met de auto uitwisselt"),
                (pageHelp,     '', gray,   "Uitleg, updates en over deze app"),
            };
            var iconFont = IconFont();
            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i];
                var tile = new HomeTile(scale)
                {
                    Title = Lang.T(d.Page.Text), Desc = Lang.T(d.Desc), Glyph = d.Glyph, Accent = d.Accent, IconFont = iconFont,
                    Dock = DockStyle.Fill, Margin = new Padding(S(6)), Name = "tile" + i, Target = d.Page
                };
                tile.Click += (s, e) => tabs.SelectedTab = ((HomeTile)s).Target;
                homeTiles.Add(tile);
                grid.Controls.Add(tile, i % 5, i / 5);
            }

            page.Controls.Add(grid);
            page.Controls.Add(card);
            return page;
        }

        /// <summary>Balk boven elke pagina behalve Start: terugknop en de naam van de pagina.</summary>
        private Panel BuildNavBar()
        {
            navBar = new Panel { Dock = DockStyle.Top, Height = S(44), BackColor = Color.White, Visible = false };
            btnNavBack = new Button { Text = "‹  Start", AutoSize = true, Height = S(32), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 10.5F, FontStyle.Bold), ForeColor = Color.FromArgb(0, 102, 190), BackColor = Color.FromArgb(232, 241, 251),
                Location = new Point(S(8), S(6)), Padding = new Padding(S(8), 0, S(8), 0) };
            btnNavBack.FlatAppearance.BorderSize = 0;
            btnNavBack.Click += (s, e) => GoHome();
            new ToolTip().SetToolTip(btnNavBack, Lang.T("Terug naar het startscherm (Alt+Home)"));
            lblNavTitle = new Label { AutoSize = true, Font = new Font("Segoe UI", 13F, FontStyle.Bold), ForeColor = Color.FromArgb(40, 45, 55), Location = new Point(S(130), S(9)), Tag = "notranslate" };
            var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Color.FromArgb(222, 226, 232) };
            navBar.Controls.Add(btnNavBack);
            navBar.Controls.Add(lblNavTitle);
            navBar.Controls.Add(line);
            btnNavBack.SizeChanged += (s, e) => lblNavTitle.Left = btnNavBack.Right + S(14);
            return navBar;
        }

        private void GoHome() => tabs.SelectedTab = pageHome;

        /// <summary>
        /// Alle pagina's meteen bij het openen aanmaken (op de UI-thread). Zonder tabjes wordt een pagina anders pas
        /// aangemaakt als hij voor het eerst getoond wordt, en dat kan midden in een actie (bijv. na verbinden) zijn.
        /// </summary>
        private void CreatePageHandles()
        {
            foreach (TabPage p in tabs.TabPages) CreateHandles(p);
            CreateHandles(navBar);
        }

        private static void CreateHandles(Control c)
        {
            if (!c.IsHandleCreated) { var _ = c.Handle; }
            foreach (Control k in c.Controls) CreateHandles(k);
        }

        private void OnPageChanged()
        {
            bool home = tabs.SelectedTab == pageHome;
            navBar.Visible = !home;
            if (!home)
            {
                lblNavTitle.Text = tabs.SelectedTab?.Text ?? "";
                lblNavTitle.Left = btnNavBack.Right + S(16);
            }
            if (home) UpdateHome();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Alt | Keys.Home) || (keyData == (Keys.Alt | Keys.Left) && tabs.SelectedTab != pageHome))
            {
                GoHome();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Werkt de statuskaart op het startscherm bij.</summary>
        private void UpdateHome()
        {
            if (lblHomeState == null) return;
            bool obdC = obd != null, dsC = ds2 != null, c = obdC || dsC;
            string car = currentVehicle?.DisplayName;
            if (string.IsNullOrEmpty(car) && lastVin != null) car = VinDecoder.Decode(lastVin).Summary;

            if (c)
            {
                lblHomeState.Text = string.IsNullOrEmpty(car) ? "Verbonden" : string.Format(Lang.T("Verbonden met {0}"), car);
                lblHomeSub.Text = obdC ? $"{elm.AdapterVersion} · {elm.ProtocolName}" : Lang.T("BMW DS2 (9600 baud)");
                ((DotPanel)homeDot).ForeColor = Color.FromArgb(40, 170, 80);
            }
            else
            {
                lblHomeState.Text = "Niet verbonden";
                lblHomeSub.Text = "Sluit de adapter aan, zet het contact aan en klik op Verbinden.";
                ((DotPanel)homeDot).ForeColor = Color.Silver;
            }
            homeDot.Invalidate();
            btnHomeConnect.Text = btnConnect.Text;
            btnHomeConnect.BackColor = btnConnect.BackColor;
            btnHomeConnect.Enabled = btnConnect.Enabled;
            foreach (var tile in homeTiles) tile.Invalidate();
        }

        /// <summary>Baudrate en protocol staan standaard verborgen (bijna niemand hoeft ze te wijzigen).</summary>
        private void ShowMoreConnection(bool show)
        {
            moreConnShown = show;
            foreach (Control c in new Control[] { lblBaud, cbBaud, lblProtocol, cbProtocol }) c.Visible = show;
            lnkMoreConn.Text = Lang.T(show ? "Minder ▴" : "Meer ▾");
        }

        private static Font IconFont()
        {
            using (var fonts = new InstalledFontCollection())
            {
                foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
                    if (fonts.Families.Any(f => f.Name == name)) return new Font(name, 22F, GraphicsUnit.Point);
            }
            return null;
        }
    }

    /// <summary>TabControl zonder zichtbare tabjes: de navigatie gaat via het startscherm.</summary>
    internal sealed class HeaderlessTabControl : TabControl
    {
        protected override void WndProc(ref Message m)
        {
            // TCM_ADJUSTRECT: de ruimte voor de tabjes weghalen, zodat de pagina het hele vlak vult.
            if (m.Msg == 0x1328 && !DesignMode) { m.Result = (IntPtr)1; return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>Paneel met afgeronde hoeken (voor de statuskaart).</summary>
    internal sealed class RoundPanel : Panel
    {
        public int Radius = 10;
        public RoundPanel() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? SystemColors.Control);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = HomeTile.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Radius))
            using (var b = new SolidBrush(BackColor))
            using (var p = new Pen(Color.FromArgb(222, 226, 232)))
            {
                e.Graphics.FillPath(b, path);
                e.Graphics.DrawPath(p, path);
            }
        }
    }

    /// <summary>Rond statuslampje (ForeColor = kleur).</summary>
    internal sealed class DotPanel : Panel
    {
        public DotPanel() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(ForeColor)) e.Graphics.FillEllipse(b, 1, 1, Width - 3, Height - 3);
        }
    }

    /// <summary>Grote klikbare tegel met icoon, titel en korte uitleg. Ook met Tab + Enter/spatie te bedienen.</summary>
    internal sealed class HomeTile : Control
    {
        public string Title = "", Desc = "";
        public char Glyph;
        public Color Accent = Color.SteelBlue;
        public Font IconFont;
        public TabPage Target;
        private readonly float scale;
        private bool hover, down;
        private Font titleFont, descFont;

        public HomeTile(float scale)
        {
            this.scale = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Tag = "notranslate";
            titleFont = new Font("Segoe UI", 12.5F, FontStyle.Bold);
            descFont = new Font("Segoe UI", 9.5F);
        }

        private int S(int px) => (int)Math.Round(px * scale);

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || keyData == Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); return; }
            base.OnKeyDown(e);
        }

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = Math.Max(2, radius * 2);
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? SystemColors.Control);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            if (r.Width < 20 || r.Height < 20) return;
            Color fill = down ? Mix(Color.White, Accent, 0.16f) : hover ? Mix(Color.White, Accent, 0.07f) : Color.White;
            using (var path = Rounded(r, S(12)))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(hover || Focused ? Accent : Color.FromArgb(222, 226, 232), hover || Focused ? S(2) : 1))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            // Inhoud verticaal centreren: icoon, titel, uitleg.
            int pad = S(12), w = r.Width - 2 * pad;
            int circle = Math.Min(S(60), (int)(r.Height * 0.36));
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            int titleH = TextRenderer.MeasureText(g, Title, titleFont, new Size(w, 0), flags).Height;
            int descH = TextRenderer.MeasureText(g, Desc, descFont, new Size(w, 0), flags).Height;
            int gap = S(8);
            int total = circle + gap + titleH + S(3) + descH;
            bool showDesc = total <= r.Height - S(12);
            if (!showDesc) total = circle + gap + titleH;
            int y = r.Y + Math.Max(S(6), (r.Height - total) / 2);

            var cRect = new Rectangle(r.X + (r.Width - circle) / 2, y, circle, circle);
            using (var cb = new SolidBrush(Mix(Color.White, Accent, 0.14f))) g.FillEllipse(cb, cRect);
            if (IconFont != null && Glyph != '\0')
            {
                using (var f = new Font(IconFont.FontFamily, circle * 0.42f, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, Glyph.ToString(), f, cRect, Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else
            {
                using (var f = new Font("Segoe UI", circle * 0.4f, FontStyle.Bold, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, Title.Length > 0 ? Title.Substring(0, 1) : "?", f, cRect, Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            y += circle + gap;
            TextRenderer.DrawText(g, Title, titleFont, new Rectangle(r.X + pad, y, w, titleH), Color.FromArgb(30, 35, 45), flags);
            y += titleH + S(3);
            if (showDesc)
                TextRenderer.DrawText(g, Desc, descFont, new Rectangle(r.X + pad, y, w, Math.Min(descH, r.Bottom - y - S(4))), Color.FromArgb(105, 112, 125), flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { titleFont?.Dispose(); descFont?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
