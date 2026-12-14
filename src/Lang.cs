using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Vertaling van de gebruikersinterface. De broncode is Nederlands; een taalbestand (Nederlands TAB vertaling)
    /// vertaalt wat op het scherm komt. Werkwijze per tekst: exacte match, anders per regel, anders sjablonen
    /// met {0}, anders bekende stukken binnen de regel. Ingebouwd: Engels. Extra talen: 'taal-xx.txt' naast de exe
    /// of in %APPDATA%\OBD2Scanner (eerste regel mag '#naam: Deutsch' zijn).
    /// </summary>
    public static class Lang
    {
        public static string Current { get; private set; } = "nl";
        public static bool Active => Current != "nl" && exact.Count > 0;

        private static readonly Dictionary<string, string> exact = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly List<(Regex Re, string To)> templates = new List<(Regex, string)>();
        private static readonly List<(Regex Re, string To)> segmentTemplates = new List<(Regex, string)>();
        private static List<(string From, string To)> segments = new List<(string, string)>();
        private static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.Ordinal);

        private static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner");
        private static string ExeDir => Path.GetDirectoryName(Application.ExecutablePath) ?? ".";

        /// <summary>Beschikbare talen: code en weergavenaam.</summary>
        public static List<(string Code, string Name)> Available()
        {
            var list = new List<(string, string)> { ("nl", "Nederlands"), ("en", "English") };
            foreach (var dir in new[] { ExeDir, DataDir }.Distinct())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "taal-*.txt"))
                {
                    string code = Path.GetFileNameWithoutExtension(f).Substring(5).ToLowerInvariant();
                    if (code.Length == 0 || list.Any(x => x.Item1 == code)) continue;
                    string name = code;
                    try
                    {
                        string first = File.ReadLines(f, Encoding.UTF8).FirstOrDefault() ?? "";
                        var m = Regex.Match(first, @"^#\s*naam:\s*(.+)$", RegexOptions.IgnoreCase);
                        if (m.Success) name = m.Groups[1].Value.Trim();
                    }
                    catch { }
                    list.Add((code, name));
                }
            }
            return list;
        }

        /// <summary>Leest de taalkeuze uit de instellingen en laadt het taalbestand. Aanroepen vóór het bouwen van het venster.</summary>
        public static void InitFromSettings()
        {
            string code = "nl";
            try
            {
                string file = Path.Combine(DataDir, "instellingen.txt");
                if (File.Exists(file))
                    foreach (var line in File.ReadAllLines(file))
                        if (line.StartsWith("taal=")) code = line.Substring(5).Trim();
            }
            catch { }
            Load(code);
        }

        public static void Load(string code)
        {
            Current = string.IsNullOrWhiteSpace(code) ? "nl" : code.Trim().ToLowerInvariant();
            exact.Clear(); templates.Clear(); segmentTemplates.Clear(); segments.Clear(); cache.Clear();
            if (Current == "nl") return;

            string text = null;
            foreach (var dir in new[] { ExeDir, DataDir })
            {
                string f = Path.Combine(dir, $"taal-{Current}.txt");
                if (File.Exists(f)) { text = File.ReadAllText(f, Encoding.UTF8); break; }
            }
            if (text == null)
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"lang.{Current}.txt"))
                    if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
            }
            if (text == null) { Current = "nl"; return; }
            Parse(text);
        }

        private static void Parse(string text)
        {
            var segs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string from = Unescape(line.Substring(0, tab)).Trim();
                string to = Unescape(line.Substring(tab + 1)).Trim();
                if (from.Length == 0 || to.Length == 0) continue;

                // Ook per regel opnemen als beide evenveel regels hebben.
                var fl = from.Split('\n'); var tl = to.Split('\n');
                if (fl.Length > 1 && fl.Length == tl.Length)
                    for (int i = 0; i < fl.Length; i++) Add(fl[i].Trim(), tl[i].Trim(), segs);
                Add(from, to, segs);
            }
            segments = segs.OrderByDescending(kv => kv.Key.Length).Select(kv => (kv.Key, kv.Value)).ToList();
        }

        private static void Add(string from, string to, Dictionary<string, string> segs)
        {
            if (from.Length == 0) return;
            exact[from] = to;
            if (Regex.IsMatch(from, @"\{\d+\}"))
            {
                string pattern = Regex.Escape(from).Replace(@"\{", "{");
                pattern = Regex.Replace(pattern, @"\{(\d+)}", m => $"(?<p{m.Groups[1].Value}>.*?)");
                templates.Add((new Regex("^" + pattern + "$", RegexOptions.Singleline), to));
                // Als deel van een langere regel alleen als het sjabloon met tekst begint en eindigt.
                string literal = Regex.Replace(from, @"\{\d+\}", "");
                if (literal.Length >= 10 && !from.StartsWith("{") && !from.EndsWith("}"))
                    segmentTemplates.Add((new Regex(pattern), to));
            }
            else if (from.Length >= 4)
                segs[from] = to;
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 'r') { sb.Append('\r'); i++; continue; }
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        //  Vertalen
        // ------------------------------------------------------------------
        public static string T(string s)
        {
            if (!Active || string.IsNullOrEmpty(s)) return s;
            lock (cache)
            {
                if (cache.TryGetValue(s, out var c)) return c;
                string r = Core(s);
                if (cache.Count < 20000) cache[s] = r;
                return r;
            }
        }

        private static string Core(string s)
        {
            if (exact.TryGetValue(s, out var e)) return e;
            if (s.IndexOf('\n') >= 0)
                return string.Join("\n", s.Split('\n').Select(l => l.EndsWith("\r") ? Line(l.Substring(0, l.Length - 1)) + "\r" : Line(l)));
            return Line(s);
        }

        private static string Line(string line)
        {
            int a = 0, b = line.Length;
            while (a < b && char.IsWhiteSpace(line[a])) a++;
            while (b > a && char.IsWhiteSpace(line[b - 1])) b--;
            if (a == b) return line;
            string lead = line.Substring(0, a), trail = line.Substring(b), core = line.Substring(a, b - a);

            if (exact.TryGetValue(core, out var e)) return lead + e + trail;
            foreach (var (re, to) in templates)
            {
                var m = re.Match(core);
                if (m.Success) return lead + Fill(re, m, to) + trail;
            }
            return lead + Segments(core) + trail;
        }

        private static string Fill(Regex re, Match m, string to)
            => Regex.Replace(to, @"\{(\d+)\}", x =>
            {
                var g = m.Groups["p" + x.Groups[1].Value];
                return g.Success ? Line(g.Value) : x.Value;
            });

        /// <summary>Vervangt bekende stukken binnen een regel (langste eerst, alleen op woordgrenzen).</summary>
        private static string Segments(string text)
        {
            var found = new List<string>();
            string Mark(string to) { found.Add(to); return "\u0001" + (found.Count - 1) + "\u0002"; }

            foreach (var (re, to) in segmentTemplates)
                if (re.IsMatch(text)) text = re.Replace(text, m => Mark(Fill(re, m, to)));

            foreach (var (from, to) in segments)
            {
                int idx = text.IndexOf(from, StringComparison.Ordinal);
                if (idx < 0) continue;
                var sb = new StringBuilder();
                int pos = 0;
                while (idx >= 0)
                {
                    bool startOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]) || !char.IsLetterOrDigit(from[0]);
                    int end = idx + from.Length;
                    bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]) || !char.IsLetterOrDigit(from[from.Length - 1]);
                    if (startOk && endOk) { sb.Append(text, pos, idx - pos).Append(Mark(to)); pos = end; }
                    idx = text.IndexOf(from, idx + 1, StringComparison.Ordinal);
                    if (idx >= 0 && idx < pos) idx = text.IndexOf(from, pos, StringComparison.Ordinal);
                }
                sb.Append(text, pos, text.Length - pos);
                text = sb.ToString();
            }
            if (found.Count == 0) return text;
            return Regex.Replace(text, "\u0001(\\d+)\u0002", m => found[int.Parse(m.Groups[1].Value)]);
        }

        // ------------------------------------------------------------------
        //  Toepassen op vensters
        // ------------------------------------------------------------------
        private static bool busy;

        /// <summary>Vertaalt alle teksten in een venster en houdt labels/knoppen bij als hun tekst later verandert.</summary>
        public static void Apply(Control root)
        {
            if (!Active || root == null) return;
            ApplyOne(root);
            foreach (Control c in root.Controls) Apply(c);
        }

        private static void Hook(Control c)
        {
            Set(c);
            c.TextChanged -= OnTextChanged;
            c.TextChanged += OnTextChanged;
        }

        private static void OnTextChanged(object sender, EventArgs e) => Set((Control)sender);

        private static void Set(Control c)
        {
            if (busy) return;
            string t = T(c.Text);
            if (t == c.Text) return;
            busy = true;
            try { c.Text = t; } finally { busy = false; }
        }

        private static void ApplyOne(Control c)
        {
            if (c.Tag as string == "notranslate") return;
            switch (c)
            {
                case TextBox tb:
                    if (tb.ReadOnly && tb.Multiline) tb.Text = T(tb.Text);
                    break;
                case ComboBox cb:
                    if (cb.DropDownStyle == ComboBoxStyle.DropDownList)
                        for (int i = 0; i < cb.Items.Count; i++)
                            if (cb.Items[i] is string s) { string t = T(s); if (t != s) cb.Items[i] = t; }
                    break;
                case ListBox lb when !(lb is CheckedListBox):
                    for (int i = 0; i < lb.Items.Count; i++)
                        if (lb.Items[i] is string s) { string t = T(s); if (t != s) lb.Items[i] = t; }
                    break;
                case ListView lv:
                    ApplyList(lv);
                    break;
                case DataGridView g:
                    foreach (DataGridViewColumn col in g.Columns) col.HeaderText = T(col.HeaderText);
                    foreach (DataGridViewRow row in g.Rows)
                        foreach (DataGridViewCell cell in row.Cells)
                            if (cell.Value is string s) cell.Value = T(s);
                    break;
                case StatusStrip ss:
                    foreach (ToolStripItem it in ss.Items) HookItem(it);
                    break;
                case Label _:
                case ButtonBase _:
                case GroupBox _:
                case TabPage _:
                case Form _:
                    Hook(c);
                    break;
            }
        }

        private static void HookItem(ToolStripItem it)
        {
            void Do(object s, EventArgs e)
            {
                if (busy) return;
                string t = T(it.Text);
                if (t == it.Text) return;
                busy = true;
                try { it.Text = t; } finally { busy = false; }
            }
            Do(null, null);
            it.TextChanged -= Do;
            it.TextChanged += Do;
        }

        /// <summary>Vertaalt kolomkoppen, groepen en (sub)items van een lijst. Aanroepen na het vullen.</summary>
        public static void ApplyList(ListView lv, bool items = true)
        {
            if (!Active || lv == null) return;
            foreach (ColumnHeader h in lv.Columns) h.Text = T(h.Text);
            // Groepskoppen niet hier: wijzigen na het aanmaken bouwt de lijst opnieuw op (crash in .NET 4.8). Vertaal ze bij het maken.
            if (!items) return;
            bool upd = lv.IsHandleCreated;
            if (upd) lv.BeginUpdate();
            foreach (ListViewItem it in lv.Items)
                foreach (ListViewItem.ListViewSubItem si in it.SubItems)
                {
                    string t = T(si.Text);
                    if (t != si.Text) si.Text = t;
                }
            if (upd) lv.EndUpdate();
        }

        /// <summary>Vertaalt vaste gegevens die op veel plekken getoond worden (PID-namen en eenheden).</summary>
        public static void TranslateData()
        {
            if (!Active) return;
            foreach (var p in Pids.All) { p.Name = T(p.Name); p.Unit = T(p.Unit); }
        }
    }

    /// <summary>MessageBox met vertaling van tekst en titel.</summary>
    public static class Msg
    {
        /// <summary>
        /// Alleen voor automatische tests: meldingen niet tonen maar bewaren in <see cref="Suppressed"/>,
        /// zodat een test nooit een venster op het scherm van de gebruiker zet. Antwoord: Cancel/No (veilig).
        /// </summary>
        public static bool Suppress { get; set; }
        public static System.Collections.Generic.List<string> Suppressed { get; } = new System.Collections.Generic.List<string>();
        /// <summary>Alleen voor tests (met Suppress): antwoorden die opeenvolgende meldingen 'krijgen'. Leeg = Cancel/No/OK.</summary>
        public static System.Collections.Generic.Queue<DialogResult> TestAnswers { get; } = new System.Collections.Generic.Queue<DialogResult>();

        private static DialogResult Do(Func<DialogResult> show, string text, string caption, MessageBoxButtons b)
        {
            if (!Suppress) return show();
            lock (Suppressed) Suppressed.Add($"[{caption}] {text}");
            if (TestAnswers.Count > 0 && b != MessageBoxButtons.OK) return TestAnswers.Dequeue();
            return b == MessageBoxButtons.OK ? DialogResult.OK : b == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.Cancel;
        }

        public static DialogResult Show(IWin32Window owner, string text)
            => Do(() => MessageBox.Show(owner, Lang.T(text)), Lang.T(text), "", MessageBoxButtons.OK);
        public static DialogResult Show(IWin32Window owner, string text, string caption)
            => Do(() => MessageBox.Show(owner, Lang.T(text), Lang.T(caption)), Lang.T(text), Lang.T(caption), MessageBoxButtons.OK);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons b)
            => Do(() => MessageBox.Show(owner, Lang.T(text), Lang.T(caption), b), Lang.T(text), Lang.T(caption), b);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons b, MessageBoxIcon i)
            => Do(() => MessageBox.Show(owner, Lang.T(text), Lang.T(caption), b, i), Lang.T(text), Lang.T(caption), b);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons b, MessageBoxIcon i, MessageBoxDefaultButton d)
            => Do(() => MessageBox.Show(owner, Lang.T(text), Lang.T(caption), b, i, d), Lang.T(text), Lang.T(caption), b);
        public static DialogResult Show(string text, string caption, MessageBoxButtons b, MessageBoxIcon i)
            => Do(() => MessageBox.Show(Lang.T(text), Lang.T(caption), b, i), Lang.T(text), Lang.T(caption), b);
    }
}


