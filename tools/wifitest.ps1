# Test wifi-adapter: een nagebootste ELM327-wifi-adapter (TCP op 127.0.0.1) met de simulator erachter,
# daarna verbindt de echte app er via de poortlijst mee. Eigen instellingen worden na afloop teruggezet.
param([int]$TcpPort = 35123)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$settingsFile = "$env:APPDATA\OBD2Scanner\instellingen.txt"
$settingsBackup = if (Test-Path $settingsFile) { [IO.File]::ReadAllBytes($settingsFile) } else { $null }
$exe = (Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe").Path
$asm = [Reflection.Assembly]::LoadFrom($exe)
Add-Type -ReferencedAssemblies System, System.Net -TypeDefinition @'
using System; using System.Net; using System.Net.Sockets; using System.Text; using System.Threading;
public class FakeWifiElm {
    // Antwoorden komen van de simulator van de app (via reflectie, dus zonder PowerShell op deze thread).
    TcpListener l; Thread t; public volatile bool Stop; public int Requests;
    object sim; System.Reflection.MethodInfo ex;
    string Answer(string cmd) { return (string)ex.Invoke(sim, new object[] { cmd, 2000 }); }
    public FakeWifiElm(int port, object simulator) {
        sim = simulator; ex = simulator.GetType().GetMethod("Exchange");
        l = new TcpListener(IPAddress.Loopback, port); l.Start(); t = new Thread(Run) { IsBackground = true }; t.Start();
    }
    void Run() {
        while (!Stop) {
            TcpClient c; try { c = l.AcceptTcpClient(); } catch { return; }
            var s = c.GetStream(); var sb = new StringBuilder(); var buf = new byte[256];
            try {
                while (!Stop) {
                    int n = s.Read(buf, 0, buf.Length); if (n <= 0) break;
                    for (int i = 0; i < n; i++) {
                        char ch = (char)buf[i];
                        if (ch == '\r') {
                            string cmd = sb.ToString().Trim(); sb.Clear();
                            string r = cmd.Length == 0 ? "" : Answer(cmd);
                            Requests++;
                            var o = Encoding.ASCII.GetBytes(r + ">"); s.Write(o, 0, o.Length);
                        } else sb.Append(ch);
                    }
                }
            } catch { }
            c.Close();
        }
    }
    public void Close() { Stop = true; try { l.Stop(); } catch { } }
}
'@
$sim = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.SimulatorLink'))
$srv = New-Object FakeWifiElm $TcpPort, $sim
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
[OBD2Scanner.Msg]::Suppress = $true   # nooit een melding op het scherm van de gebruiker
[OBD2Scanner.Lang]::Load('nl')
try {
    $form = New-Object OBD2Scanner.MainForm
    function F($n) { $form.GetType().GetField($n, $BF).GetValue($form) }
    function M($n, $a = @()) { $form.GetType().GetMethod($n, $BF).Invoke($form, $a) }
    function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
    function Wait($task, $max = 60000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
    $testGarage = Join-Path $env:TEMP "obd2-wifi-garage.json"; Remove-Item $testGarage -ErrorAction SilentlyContinue
    $form.GetType().GetField("garage", $BF).SetValue($form, (New-Object OBD2Scanner.Garage $testGarage))
    (F 'chkUpdateAuto').Checked = $false; (F 'chkDemo').Checked = $false; (F 'cbKind').SelectedIndex = 1
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point -4000, 0
    $form.Show(); Pump 300
    $form.GetType().GetField("wifiAddress", $BF).SetValue($form, "127.0.0.1:$TcpPort"); M 'RefreshPorts'
    $cb = F 'cbPort'; "Poortlijst: " + (($cb.Items | ForEach-Object { "$_" }) -join ' | ')
    for ($i = 0; $i -lt $cb.Items.Count; $i++) { if ($cb.Items[$i].IsWifi) { $cb.SelectedIndex = $i } }
    $sw = [Diagnostics.Stopwatch]::StartNew(); Wait (M 'ConnectAsync') 60000; Pump 500
    "Verbinden via wifi: $([int]$sw.Elapsed.TotalMilliseconds) ms | " + (F 'stState').Text
    "Statusbalk: " + (F 'stAdapter').Text + " | " + (F 'stProtocol').Text + " | verbinding: " + (F 'info')['Verbinding'].Text
    "VIN: " + (F 'info')['VIN (chassisnummer)'].Text + " | MIL: " + (F 'lblMil').Text
    (F 'tabs').SelectedTab = (F 'pageLive'); Pump 200
    $live = M 'ToggleLiveAsync'; Pump 4000
    Wait (M 'StopLiveAsync'); Wait $live
    "Live via wifi: " + (F 'lblRate').Text + " | verzoeken bij nep-adapter: " + $srv.Requests
    # Verbinding wegvallen: server stoppen tijdens live data
    $live = M 'ToggleLiveAsync'; Pump 1500
    $srv.Close(); Pump 4000
    "Na wegvallen wifi: verbonden=" + ((F 'obd') -ne $null) + " | " + (F 'stState').Text
    Wait $live
    # Niet-bereikbaar adres
    $form.GetType().GetField("wifiAddress", $BF).SetValue($form, "127.0.0.1:1"); M 'RefreshPorts'
    for ($i = 0; $i -lt $cb.Items.Count; $i++) { if ($cb.Items[$i].IsWifi) { $cb.SelectedIndex = $i } }
    $sw = [Diagnostics.Stopwatch]::StartNew(); Wait (M 'ConnectAsync') 30000; Pump 300
    "Onbereikbaar adres: $([int]$sw.Elapsed.TotalMilliseconds) ms, verbonden=" + ((F 'obd') -ne $null)
    "Onderschepte meldingen:"; [OBD2Scanner.Msg]::Suppressed | ForEach-Object { "   " + ($_ -replace "`r?`n", ' / ') }
    $form.Close(); $form.Dispose()
} finally {
    $srv.Close()
    if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) }
}
