using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace OBD2Scanner
{
    /// <summary>
    /// Licht of donker thema. Wordt bij het starten gekozen (instelling 'thema'); wisselen gaat via een herstart,
    /// net als de taal. In het donkere thema zet <see cref="ApplyTree"/> alle bestaande schermen om:
    /// lichte achtergronden worden donker, donkere tekst wordt licht, gekleurde accenten blijven herkenbaar.
    /// </summary>
    public static class Theme
    {
        /// <summary>Alleen voor tests: thema vastzetten, ongeacht de instelling van de gebruiker.</summary>
        public static bool? Force;
        public static bool Dark;

        public static Color Back => Dark ? Color.FromArgb(24, 26, 31) : Color.FromArgb(243, 246, 250);
        public static Color Surface => Dark ? Color.FromArgb(36, 39, 46) : Color.White;
        public static Color Input => Dark ? Color.FromArgb(30, 33, 39) : Color.White;
        public static Color ButtonBack => Dark ? Color.FromArgb(52, 56, 65) : SystemColors.Control;
        public static Color TopBar => Dark ? Color.FromArgb(30, 32, 38) : Color.FromArgb(242, 245, 250);
        public static Color Border => Dark ? Color.FromArgb(62, 66, 76) : Color.FromArgb(222, 226, 232);
        public static Color Text => Dark ? Color.FromArgb(232, 234, 238) : Color.FromArgb(30, 35, 45);
        public static Color SubText => Dark ? Color.FromArgb(160, 166, 178) : Color.FromArgb(105, 112, 125);
        public static Color Link => Dark ? Color.FromArgb(110, 175, 255) : Color.FromArgb(0, 102, 204);
        public static Color Selection => Dark ? Color.FromArgb(28, 84, 140) : SystemColors.Highlight;
        public static Color HeaderBack => Dark ? Color.FromArgb(44, 48, 56) : SystemColors.Control;
        public static Color NavBack => Dark ? Color.FromArgb(30, 32, 38) : Color.White;
        public static Color NavButton => Dark ? Color.FromArgb(34, 56, 84) : Color.FromArgb(232, 241, 251);
        public static Color NavButtonText => Dark ? Color.FromArgb(140, 195, 255) : Color.FromArgb(0, 102, 190);

        // ------------------------------------------------------------------
        //  Kleuren omzetten (alleen in het donkere thema). Beide functies zijn idempotent:
        //  een al omgezette kleur blijft gelijk, zodat het opnieuw toepassen niets verandert.
        // ------------------------------------------------------------------
        public static Color MapBack(Color c)
        {
            if (!Dark || c.IsEmpty || c.A < 255) return c;
            float l = c.GetBrightness(), s = c.GetSaturation(), h = c.GetHue();
            if (l < 0.5f) return c;                                    // al donker of een verzadigd accent (knoppen)
            if (s < 0.15f || l > 0.97f) return FromHsl(h, Math.Min(s, 0.12f), 0.11f + (l - 0.5f) * 0.16f);
            return FromHsl(h, Math.Min(s, 0.45f), 0.2f);               // licht getinte achtergrond → donker getint
        }

        public static Color MapFore(Color c)
        {
            if (!Dark || c.IsEmpty) return c;
            float l = c.GetBrightness(), s = c.GetSaturation(), h = c.GetHue();
            if (s < 0.15f) return l < 0.6f ? FromHsl(h, s, 0.92f - l * 0.62f) : c;   // grijs: donker → licht
            if (l < 0.6f) return FromHsl(h, Math.Min(1f, s), 0.68f);                  // gekleurd: lichter maken
            return c;
        }

        private static Color FromHsl(float h, float s, float l)
        {
            h /= 360f;
            float q = l < 0.5f ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            int Ch(float t)
            {
                if (t < 0) t += 1; if (t > 1) t -= 1;
                float v = t < 1f / 6 ? p + (q - p) * 6 * t : t < 0.5f ? q : t < 2f / 3 ? p + (q - p) * (2f / 3 - t) * 6 : p;
                return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
            }
            return Color.FromArgb(Ch(h + 1f / 3), Ch(h), Ch(h - 1f / 3));
        }

        // ------------------------------------------------------------------
        //  Toepassen op schermen
        // ------------------------------------------------------------------
        private static readonly HashSet<Control> done = new HashSet<Control>();
        private static bool busy;

        /// <summary>Zet een venster (en alles wat er later aan wordt toegevoegd) om naar het donkere thema.</summary>
        public static void ApplyTree(Control root)
        {
            if (!Dark || root == null) return;
            ApplyOne(root);
            foreach (Control c in root.Controls) ApplyTree(c);
        }

        /// <summary>Voor losse vensters (dialogen): thema plus donkere titelbalk.</summary>
        public static void ApplyForm(Form f)
        {
            if (!Dark) return;
            f.BackColor = Back;
            f.ForeColor = Text;
            ApplyTree(f);
        }

        private static void ApplyOne(Control c)
        {
            if (done.Contains(c)) return;
            done.Add(c);
            c.Disposed += (s, e) => done.Remove((Control)s);
            c.ControlAdded += (s, e) => ApplyTree(e.Control);

            switch (c)
            {
                case Form f:
                    f.BackColor = Back; f.ForeColor = Text;
                    if (f.IsHandleCreated) DarkTitleBar(f); else f.HandleCreated += (s, e) => DarkTitleBar((Form)s);
                    break;
                case TabPage tp:
                    tp.UseVisualStyleBackColor = false;
                    tp.BackColor = Back; tp.ForeColor = Text;
                    break;
                case TabControl tc when !(tc is HeaderlessTabControl):
                    DarkTabs(tc);
                    break;
                case ListView lv:
                    lv.BackColor = Surface; lv.ForeColor = Text;
                    DarkListView(lv);
                    break;
                case DataGridView g:
                    DarkGrid(g);
                    break;
                case Chart ch:
                    DarkChart(ch);
                    break;
                case LinkLabel ll:
                    ll.LinkColor = Link; ll.ActiveLinkColor = Link; ll.VisitedLinkColor = Link;
                    break;
                case ButtonBase b when !(b is CheckBox) && !(b is RadioButton):
                    if (b.UseVisualStyleBackColor || b.BackColor == SystemColors.Control)
                    {
                        b.UseVisualStyleBackColor = false;
                        b.BackColor = ButtonBack;
                        b.ForeColor = Text;
                    }
                    b.FlatStyle = FlatStyle.Flat;
                    if (b is Button btn) btn.FlatAppearance.BorderColor = Border;
                    break;
                case ComboBox cb:
                    cb.FlatStyle = FlatStyle.Flat;
                    cb.BackColor = Input; cb.ForeColor = Text;
                    break;
                case TextBoxBase _:
                case ListBox _:
                case NumericUpDown _:
                    c.BackColor = Input; c.ForeColor = Text;
                    if (c is TextBoxBase tb) tb.BorderStyle = BorderStyle.FixedSingle;
                    DarkScrollbars(c);
                    break;
                case StatusStrip ss:
                    ss.BackColor = TopBar; ss.ForeColor = Text;
                    ss.Renderer = new DarkStripRenderer();
                    break;
                case ToolStrip ts:
                    ts.BackColor = TopBar; ts.ForeColor = Text;
                    ts.Renderer = new DarkStripRenderer();
                    break;
            }

            // Expliciet gezette kleuren omzetten, ook als de code ze later nog verandert (bijv. het motorlampje).
            Remap(c);
            c.BackColorChanged += (s, e) => Remap((Control)s);
            c.ForeColorChanged += (s, e) => Remap((Control)s);
        }

        private static void Remap(Control c)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (c is HomeTile || c is CheckRow) return;   // tekent zelf in themakleuren
                Color b = c.BackColor, nb = MapBack(b);
                if (nb != b && !(c is ProgressBar)) c.BackColor = nb;
                Color f = c.ForeColor, nf = MapFore(f);
                if (nf != f) c.ForeColor = nf;
            }
            catch (ArgumentException) { }   // bijv. transparante achtergrond niet toegestaan
            finally { busy = false; }
        }

        // ---- Lijsten: eigen tekening van kolomkoppen en regels (de standaard tekent ze altijd licht) ----
        private static void DarkListView(ListView lv)
        {
            DarkScrollbars(lv);
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var b = new SolidBrush(HeaderBack)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Border))
                {
                    e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 3, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                }
                var r = new Rectangle(e.Bounds.X + 5, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, r, Text, Flags(e.Header.TextAlign));
            };
            lv.DrawItem += (s, e) => { e.DrawDefault = lv.View != View.Details; };
            lv.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                Color back = sel ? Selection : MapBack(e.Item.UseItemStyleForSubItems ? e.Item.BackColor : e.SubItem.BackColor);
                Color fore = sel ? Color.White : MapFore(e.Item.UseItemStyleForSubItems ? e.Item.ForeColor : e.SubItem.ForeColor);
                if (back.IsEmpty || back == SystemColors.Window) back = Surface;
                if (fore.IsEmpty || fore == SystemColors.WindowText) fore = Text;
                using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
                var font = e.Item.UseItemStyleForSubItems ? e.Item.Font : e.SubItem.Font;
                var r = new Rectangle(e.Bounds.X + (e.ColumnIndex == 0 ? 4 : 6), e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, font ?? lv.Font, r, fore, Flags(lv.Columns[e.ColumnIndex].TextAlign));
                if (lv.GridLines)
                    using (var p = new Pen(Border))
                    {
                        e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                        e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
                    }
            };
        }

        private static TextFormatFlags Flags(HorizontalAlignment a) =>
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            (a == HorizontalAlignment.Right ? TextFormatFlags.Right : a == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);

        private static void DarkGrid(DataGridView g)
        {
            g.BackgroundColor = Surface;
            g.GridColor = Border;
            g.EnableHeadersVisualStyles = false;
            g.BorderStyle = BorderStyle.FixedSingle;
            g.DefaultCellStyle.BackColor = Surface;
            g.DefaultCellStyle.ForeColor = Text;
            g.DefaultCellStyle.SelectionBackColor = Selection;
            g.DefaultCellStyle.SelectionForeColor = Color.White;
            g.AlternatingRowsDefaultCellStyle.BackColor = MapBack(g.AlternatingRowsDefaultCellStyle.BackColor.IsEmpty ? Color.Empty : g.AlternatingRowsDefaultCellStyle.BackColor);
            g.ColumnHeadersDefaultCellStyle.BackColor = HeaderBack;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Text;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = HeaderBack;
            g.RowHeadersDefaultCellStyle.BackColor = HeaderBack;
            g.RowHeadersDefaultCellStyle.ForeColor = Text;
            g.RowHeadersDefaultCellStyle.SelectionBackColor = Selection;
            void Cols()
            {
                foreach (DataGridViewColumn col in g.Columns)
                {
                    var st = col.DefaultCellStyle;
                    if (!st.ForeColor.IsEmpty) st.ForeColor = MapFore(st.ForeColor);
                    if (!st.BackColor.IsEmpty) st.BackColor = MapBack(st.BackColor);
                }
            }
            Cols();
            g.ColumnAdded += (s, e) => { var st = e.Column.DefaultCellStyle; if (!st.ForeColor.IsEmpty) st.ForeColor = MapFore(st.ForeColor); if (!st.BackColor.IsEmpty) st.BackColor = MapBack(st.BackColor); };
            g.CellFormatting += (s, e) =>
            {
                if (e.CellStyle == null) return;
                if (!e.CellStyle.ForeColor.IsEmpty) e.CellStyle.ForeColor = MapFore(e.CellStyle.ForeColor);
                if (!e.CellStyle.BackColor.IsEmpty) e.CellStyle.BackColor = MapBack(e.CellStyle.BackColor);
            };
            DarkScrollbars(g);
        }

        /// <summary>Grafiek donker; ook voor grafiekvlakken die later worden toegevoegd (live data).</summary>
        public static void DarkChart(Chart ch)
        {
            if (!Dark || ch == null) return;
            ch.BackColor = Back;
            foreach (var a in ch.ChartAreas) DarkArea(a);
            foreach (var l in ch.Legends) { l.BackColor = Back; l.ForeColor = Text; }
            foreach (var t in ch.Titles) t.ForeColor = Text;
        }

        public static void DarkArea(ChartArea a)
        {
            if (!Dark) return;
            a.BackColor = Surface;
            foreach (var ax in a.Axes)
            {
                ax.LineColor = Border;
                ax.MajorGrid.LineColor = Color.FromArgb(55, 60, 70);
                ax.MajorTickMark.LineColor = Border;
                ax.LabelStyle.ForeColor = SubText;
                ax.TitleForeColor = SubText;
            }
        }

        // ---- Tabbladen binnen pagina's (bijv. Oudere auto's, Mijn auto's) ----
        private static void DarkTabs(TabControl tc)
        {
            tc.DrawMode = TabDrawMode.OwnerDrawFixed;
            tc.DrawItem += (s, e) =>
            {
                var page = tc.TabPages[e.Index];
                bool sel = e.Index == tc.SelectedIndex;
                var r = tc.GetTabRect(e.Index);
                using (var b = new SolidBrush(sel ? Surface : TopBar)) e.Graphics.FillRectangle(b, r);
                if (sel) using (var b = new SolidBrush(Link)) e.Graphics.FillRectangle(b, r.X, r.Bottom - 3, r.Width, 3);
                TextRenderer.DrawText(e.Graphics, page.Text, tc.Font, r, sel ? Text : SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            };
        }

        // ---- Windows: donkere titelbalk en schuifbalken (Windows 10 1809+ / 11; anders gebeurt er niets) ----
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        private static void DarkTitleBar(Form f)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
            }
            catch { }
        }

        private static void DarkScrollbars(Control c)
        {
            void Set() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
            if (c.IsHandleCreated) Set(); else c.HandleCreated += (s, e) => Set();
        }

        private sealed class DarkStripRenderer : ToolStripProfessionalRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (var b = new SolidBrush(TopBar)) e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Text; base.OnRenderItemText(e); }
            protected override void OnRenderStatusStripSizingGrip(ToolStripRenderEventArgs e) { }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using (var p = new Pen(Border)) e.Graphics.DrawLine(p, e.Item.Width / 2, 2, e.Item.Width / 2, e.Item.Height - 2);
            }
        }
    }
}
