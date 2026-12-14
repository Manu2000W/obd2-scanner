param([string]$Exe = "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
# Test VIN uit de motorcomputer bij KWP2000 over de K-line (ISO 14230), met een nagebootste auto.
# Scenario A: motor antwoordt alleen fysiek (ATSH8110F1). B: functioneel. C: kent 1A90 niet. D: ISO 9141 (mag niet vragen).
$tmpDir = Join-Path $PSScriptRoot "..\_testshots"; New-Item -ItemType Directory -Force $tmpDir | Out-Null
$exePath = Join-Path (Resolve-Path $tmpDir).Path "OBD2Scanner-test.dll"; Copy-Item (Resolve-Path $Exe).Path $exePath -Force
Add-Type -ReferencedAssemblies $exePath -TypeDefinition @'
using System; using System.Collections.Generic; using System.Linq;
public class FakeKwpCar : OBD2Scanner.IObdLink {
    public string Mode; public string Proto = "A5"; public string Header = "default";
    public List<string> Sent = new List<string>();
    const string Vin = "WF0XXXGCDX1234567";
    public FakeKwpCar(string mode) { Mode = mode; if (mode == "D") Proto = "A3"; }
    public string Description { get { return "nep-KWP"; } }
    public bool IsOpen { get { return true; } }
    public void Dispose() { }
    public string Monitor(string command, int ms) { return "STOPPED"; }
    static string Hex(IEnumerable<byte> b) { return string.Join(" ", b.Select(x => x.ToString("X2"))); }
    public string Exchange(string c, int t) {
        c = c.Replace(" ", "").ToUpperInvariant(); Sent.Add(c);
        if (c == "ATZ") { Header = "default"; return "ELM327 v1.5\r\r"; }
        if (c == "ATD") { Header = "default"; return "OK\r\r"; }
        if (c.StartsWith("ATSH")) { Header = c.Substring(4); return "OK\r\r"; }
        if (c == "ATDPN") return Proto + "\r\r";
        if (c == "ATDP") return (Proto == "A3" ? "AUTO, ISO 9141-2" : "AUTO, ISO 14230-4 (KWP FAST)") + "\r\r";
        if (c == "ATI") return "ELM327 v1.5\r\r";
        if (c.StartsWith("AT")) return "OK\r\r";
        if (c == "0100") return "41 00 BE 1F A8 13\r\r";
        if (c == "1A90") {
            bool physical = Header == "8110F1";
            bool answer = Mode == "A" ? physical : Mode == "B";
            if (!answer) return "NO DATA\r\r";
            var b = new List<byte> { 0x5A, 0x90 }; b.AddRange(System.Text.Encoding.ASCII.GetBytes(Vin));
            return Hex(b) + "\r\r";
        }
        return "NO DATA\r\r";
    }
}
'@
$asm = [Reflection.Assembly]::LoadFrom($exePath)
foreach ($mode in 'A', 'B', 'C', 'D') {
    $car = New-Object FakeKwpCar $mode
    $elm = New-Object OBD2Scanner.Elm327 $car
    $elm.InitializeAsync('0', $null, $null).GetAwaiter().GetResult() | Out-Null
    $obd = New-Object OBD2Scanner.ObdService $elm
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $vin = $obd.ReadVinFromEcuAsync().GetAwaiter().GetResult()
    $after = $car.Sent.IndexOf('1A90')
    $seq = ($car.Sent | Select-Object -Skip ([Math]::Max(0, $after - 1))) -join ' '
    "Scenario {0} (protocol {1}): VIN = '{2}'  | eindheader: {3} | verzonden vanaf 1A90: {4}" -f $mode, $elm.ProtocolNumber, $vin, $car.Header, $seq
}

