using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBD2Scanner
{
    /// <summary>
    /// Oudere VW/Audi/Seat/Skoda (±1995–2004) via een KKL-kabel (KWP1281), als gewone verbinding: Aansluiting 'VW/Audi KKL-kabel'
    /// of 'Automatisch'. De modules staan in de gewone lijst van 'Alle modules' (lezen, wissen, info, geschiedenis).
    /// </summary>
    public sealed partial class MainForm
    {
        private const int KindKkl = 3;
        private IKLine kkl;
        private bool kklDemo;
        private Kwp1281Simulator kklSim;

        private bool Connected => obd != null || ds2 != null || kkl != null;

        /// <summary>Zoekt op de poorten een KKL-kabel met een antwoordende VW/Audi. True = verbonden.</summary>
        private async Task<bool> TryConnectKklAsync(List<PortItem> ports, bool demo)
        {
            IKLine line = null;
            if (demo) line = kklSim ?? (kklSim = new Kwp1281Simulator());
            else
            {
                foreach (var p in ports.Where(x => x.IsSerial && !x.IsBluetooth))
                {
                    SetStatus(string.Format(Lang.T("VW/Audi KKL-kabel zoeken op {0} (motor en instrumentenpaneel)..."), p.Port));
                    var found = await Task.Run(() =>
                    {
                        SerialKLine l;
                        try { l = new SerialKLine(p.Port); } catch { return null; }
                        try
                        {
                            foreach (byte a in new byte[] { 0x01, 0x17 })
                                if (Kwp1281.ReadModule(l, a) is Kwp1281Module m && m.Error == null) return (IKLine)l;
                        }
                        catch { }
                        l.Dispose();
                        return null;
                    });
                    if (found != null) { line = found; break; }
                }
            }
            if (line == null) return false;

            kkl = line;
            kklDemo = demo;
            modules = new List<EcuModule>();
            UpdateConnectionUi();
            SaveSettings();
            Log("Verbonden via KKL-kabel (KWP1281): " + kkl.Description);
            ShowKklOverview();
            ShowModules();
            tabs.SelectedTab = pageModules;
            await RunAsync("Modules zoeken", ScanModulesAsync);
            return true;
        }

        private const string KklNotFoundTips =
            "Tips voor oudere VW/Audi/Seat/Skoda (±1995–2004):\n• Gebruik een KKL-kabel (USB, FTDI) of een K+DCAN-kabel met de schakelaar op K-line.\n" +
            "• Contact aan. Een ELM327 of OBDLink werkt hiervoor niet.";

        private EcuModule ToEcu(Kwp1281Module k)
        {
            var m = new EcuModule
            {
                Address = k.Address, Kwp1281 = true, Baud = k.Baud, Method = "KWP1281",
                Name = Kwp1281.ModuleName(k.Address), SystemName = (k.PartNumber + "  " + k.Component).Trim(),
                Read = k.Error == null, Error = k.Error,
            };
            foreach (var f in k.Faults) m.Dtcs.Add(new ModuleDtc { Code = f.Code, Status = f.Status, Description = f.Description });
            return m;
        }

        private async Task RunKklJobAsync(Func<CancellationToken, Task> job)
        {
            if (kkl == null) return;
            modCts = new CancellationTokenSource();
            btnModStop.Enabled = true;
            try { await job(modCts.Token); }
            catch (OperationCanceledException) { lblModProgress.Text = Lang.T("Gestopt."); }
            finally
            {
                modCts = null;
                btnModStop.Enabled = false;
                ShowModules();
                ShowKklOverview();
            }
        }

        /// <summary>Modules zoeken (en meteen lezen: bij KWP1281 kost dat nauwelijks extra tijd).</summary>
        private Task ScanKklAsync() => RunKklJobAsync(async ct =>
        {
            var addrs = chkQuickScan.Checked ? Kwp1281.Modules.Keys.OrderBy(a => a).ToList() : Enumerable.Range(1, 0x7F).Select(i => (byte)i).ToList();
            IProgress<(int Done, int Total, string Text)> prog = ModProgress();
            var line = kkl;
            var found = await Task.Run(() =>
            {
                var list = new List<Kwp1281Module>();
                for (int i = 0; i < addrs.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    prog.Report((i, addrs.Count, string.Format(Lang.T("KWP1281 – adres {0} ({1}) – {2} gevonden"), addrs[i].ToString("X2"), Lang.T(Kwp1281.ModuleName(addrs[i])), list.Count)));
                    var m = Kwp1281.ReadModule(line, addrs[i]);
                    if (m != null) list.Add(m);
                    Thread.Sleep(400);   // lijn laten rusten vóór de volgende 5-baud-init
                }
                prog.Report((addrs.Count, addrs.Count, ""));
                return list;
            }, ct);
            modules = found.Select(ToEcu).ToList();
            ShowModules();
            LogModuleSummary();
            if (modules.Count == 0) lblModProgress.Text = Lang.T("Geen modules gevonden. Contact aan? Staat het schuifje van de kabel op K-line?");
            IdentifyKklVehicle();
            await RememberModulesAsync();
        });

        private Task ReadKklAsync()
        {
            if (modules.Count == 0 || !modules.All(m => m.Kwp1281)) return ScanKklAsync();
            return RunKklJobAsync(async ct =>
            {
                IProgress<(int Done, int Total, string Text)> prog = ModProgress();
                var line = kkl;
                var list = modules.ToList();
                var fresh = await Task.Run(() =>
                {
                    var r = new List<EcuModule>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        prog.Report((i, list.Count, Lang.T("Foutcodes lezen: ") + Lang.T(list[i].Label)));
                        var k = Kwp1281.ReadModule(line, (byte)list[i].Address);
                        r.Add(k != null ? ToEcu(k) : new EcuModule { Address = list[i].Address, Kwp1281 = true, Name = list[i].Name, SystemName = list[i].SystemName, Read = true, Error = "geen antwoord", Method = "KWP1281" });
                        Thread.Sleep(400);
                    }
                    prog.Report((list.Count, list.Count, ""));
                    return r;
                }, ct);
                modules = fresh;
                ShowModules();
                LogModuleSummary();
                await RememberModulesAsync();
            });
        }

        private Task ClearKklAsync(EcuModule m, WipeChoice choice) => RunKklJobAsync(async ct =>
        {
            var line = kkl;
            if (choice == WipeChoice.SaveAndWipe)
            {
                var cur = await Task.Run(() => Kwp1281.ReadModule(line, (byte)m.Address), ct);
                if (cur != null) Replace(m, ToEcu(cur));
                m = modules.First(x => x.Address == m.Address);
                if (!await SaveFaultsBeforeWipeAsync($"Module {m.Label} – opgeslagen vóór wissen", ModuleFaults(new[] { m }))) return;
            }
            lblModProgress.Text = Lang.T("Wissen: ") + Lang.T(m.Label);
            int baud = m.Baud;
            string err = await Task.Run(() => Kwp1281.ClearModule(line, (byte)m.Address, baud), ct);
            Log($"Wissen {m.Label}: " + (err ?? "gewist"));
            var again = await Task.Run(() => { Thread.Sleep(400); return Kwp1281.ReadModule(line, (byte)m.Address); }, ct);
            if (again != null) { Replace(m, ToEcu(again)); m = modules.First(x => x.Address == m.Address); }
            StoreLastFaults("Alle modules", new[] { m.Label }, ModuleFaults(new[] { m }));
            ShowModules();
            bool ok = err == null;
            Msg.Show(this, ok ? $"Module {m.Label}: foutcodes gewist." + (m.Dtcs.Count > 0 ? $"\n\nEr staan nog/weer {m.Dtcs.Count} code(s): de storing is waarschijnlijk nog aanwezig." : "")
                              : $"Module {m.Label}: {err}",
                "Module wissen", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        });

        /// <summary>Kolomkop veilig wijzigen (een lijst die net voor het eerst getekend wordt, weigert dat soms).</summary>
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

        private void Replace(EcuModule old, EcuModule fresh)
        {
            int i = modules.FindIndex(x => x.Address == old.Address);
            if (i >= 0) modules[i] = fresh;
        }

        private void ShowKklModuleInfo(EcuModule m)
        {
            Msg.Show(this, $"{m.Label}  [KWP1281, {m.Baud} baud]\n\n" + Lang.T("Identificatie") + ": " + (string.IsNullOrEmpty(m.SystemName) ? "–" : m.SystemName),
                "Module-info", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>Herkent de auto in 'Mijn auto's' aan het onderdeelnummer van de motor, of slaat hem nieuw op.</summary>
        private void IdentifyKklVehicle()
        {
            var eng = modules.FirstOrDefault(x => x.Address == 0x01) ?? modules.FirstOrDefault(x => x.Address == 0x17) ?? modules.FirstOrDefault();
            string part = eng?.SystemName?.Split(' ').FirstOrDefault(s => s.Length > 0);
            if (string.IsNullOrEmpty(part)) return;
            lastFingerprint = "KWP1281|" + part;
            var v = garage.FindByFingerprint(lastFingerprint);
            bool isNew = v == null;
            if (isNew)
            {
                v = new GarageVehicle
                {
                    Name = kklDemo ? "Demo VW Golf 4 (KWP1281-simulator)" : $"VW/Audi (KKL, {Lang.T(eng.Name).ToLowerInvariant()} {part})",
                    Make = "Volkswagen-groep", Fingerprint = lastFingerprint
                };
                garage.Vehicles.Add(v);
            }
            v.Protocol = "KWP1281";
            v.ProtocolName = "VW KWP1281 (K-line)";
            v.LastSeen = DateTime.Now;
            currentVehicle = v;
            SaveGarage();
            Log(isNew ? $"Nieuwe auto opgeslagen in 'Mijn auto's': {v.DisplayName}" : $"Bekende auto herkend: {v.DisplayName}");
            FillGarageList(v);
        }

        /// <summary>Overzicht bij een KKL-verbinding: auto, motor, en rechts de modules met hun status.</summary>
        private void ShowKklOverview()
        {
            if (kkl == null) return;
            foreach (var l in info.Values) l.Text = "–";
            var v = currentVehicle;
            info["VIN (chassisnummer)"].Text = !string.IsNullOrEmpty(v?.Vin) ? v.Vin + "  (uit 'Mijn auto's')" : "(niet via KWP1281 – vul het in met 'VIN decoderen…')";
            info["Voertuig"].Text = v?.DisplayName ?? "VW / Audi / Seat / Skoda";
            var eng = modules.FirstOrDefault(m => m.Address == 0x01);
            info["Regelmodule"].Text = eng == null ? "–" : Lang.T(eng.Name) + (string.IsNullOrEmpty(eng.SystemName) ? "" : " – " + eng.SystemName);
            info["OBD-norm"].Text = "VAG KWP1281 (geen OBD-2-diagnose via deze kabel)";
            info["Protocol"].Text = "KWP1281 (K-line, 10400/9600 baud)";
            info["Adapter"].Text = kklDemo ? "Demo-modus" : "KKL-kabel";
            info["Verbinding"].Text = kkl.Description;
            info["Ondersteunde PID's"].Text = modules.Count > 0 ? $"– (KWP1281: {modules.Count} modules, zie 'Alle modules')" : "–";

            var read = modules.Where(m => m.Read && m.Error == null).ToList();
            int bad = read.Count(m => m.Dtcs.Count > 0);
            lblMil.Text = read.Count == 0 ? "VW/Audi (KWP1281): de foutcodes staan per module in 'Alle modules'"
                : bad > 0 ? $"⚠  VW/Audi (KWP1281): {bad} van {modules.Count} modules met foutcodes – details in 'Alle modules'"
                : $"✓  VW/Audi (KWP1281): geen foutcodes in {modules.Count} modules";
            lblMil.BackColor = read.Count == 0 ? Color.FromArgb(225, 235, 248) : bad > 0 ? Color.FromArgb(255, 228, 225) : Color.FromArgb(225, 245, 225);
            lblMil.ForeColor = read.Count == 0 ? Color.FromArgb(0, 70, 140) : bad > 0 ? Color.Firebrick : Color.DarkGreen;

            grpReady.Text = $"Regelmodules (KWP1281) – {modules.Count}";
            lblReadyNote.Text = "Readiness bestaat niet via KWP1281. Hier staan de modules met hun status; details en wissen in 'Alle modules'.";
            SetColumnText(lvReady, 0, Lang.T("Module"));
            SetColumnText(lvReady, 1, Lang.T("Status"));
            lvReady.BeginUpdate();
            lvReady.Items.Clear();
            foreach (var m in modules)
            {
                var it = new ListViewItem(Lang.T(m.Label));
                it.SubItems.Add(m.Error != null ? Lang.T("niet gelezen") : m.Dtcs.Count > 0 ? m.Dtcs.Count + Lang.T(" foutcode(s)") : Lang.T("geen fouten"));
                it.ForeColor = m.Error != null ? Color.DarkOrange : m.Dtcs.Count > 0 ? Color.Firebrick : Color.DarkGreen;
                lvReady.Items.Add(it);
            }
            lvReady.EndUpdate();
        }
    }
}

