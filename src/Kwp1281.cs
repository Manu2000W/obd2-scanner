using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;

namespace OBD2Scanner
{
    /// <summary>K-line op byteniveau (KKL-kabel of simulator).</summary>
    public interface IKLine : IDisposable
    {
        string Description { get; }
        int Baud { get; set; }
        /// <summary>Moduleadres met 5 baud versturen (7 databits, oneven pariteit), daarna wachten op het antwoord.</summary>
        void FiveBaudInit(byte address);
        /// <summary>Eén byte versturen (een eventuele echo van de kabel wordt weggelezen).</summary>
        void WriteByte(byte b);
        /// <summary>Eén byte lezen; -1 bij time-out.</summary>
        int ReadByte(int timeoutMs);
    }

    /// <summary>KKL-kabel (FTDI) of K+DCAN-kabel in K-line-stand. Alleen lezen en (na bevestiging) foutcodes wissen.</summary>
    public sealed class SerialKLine : IKLine
    {
        private readonly SerialPort port;
        private readonly Queue<byte> pushback = new Queue<byte>();
        public string Description => $"{port.PortName} @ {port.BaudRate} 8N1 (KKL, KWP1281)";
        public int Baud { get => port.BaudRate; set => port.BaudRate = value; }

        public SerialKLine(string portName)
        {
            port = new SerialPort(portName, 10400, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None, ReadTimeout = 50, WriteTimeout = 2000, DtrEnable = false, RtsEnable = false
            };
            try { port.Open(); }
            catch (Exception ex)
            {
                port.Dispose();
                throw new IOException($"Kan {portName} niet openen: {ex.Message}", ex);
            }
        }

        private static void Wait(Stopwatch sw, double untilMs)
        {
            while (sw.Elapsed.TotalMilliseconds < untilMs)
            {
                double left = untilMs - sw.Elapsed.TotalMilliseconds;
                if (left > 20) Thread.Sleep(10); else Thread.SpinWait(200);
            }
        }

        public void FiveBaudInit(byte address)
        {
            pushback.Clear();
            port.BreakState = false;
            Thread.Sleep(350);                                     // lijn rust (hoog)
            int ones = 0;
            for (int i = 0; i < 7; i++) if (((address >> i) & 1) == 1) ones++;
            var bits = new List<int> { 0 };                         // startbit
            for (int i = 0; i < 7; i++) bits.Add((address >> i) & 1);
            bits.Add(ones % 2 == 0 ? 1 : 0);                        // oneven pariteit
            bits.Add(1);                                            // stopbit
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < bits.Count; i++)
            {
                port.BreakState = bits[i] == 0;                     // break = lijn laag = 0
                Wait(sw, (i + 1) * 200.0);
            }
            port.BreakState = false;
            port.DiscardInBuffer();
        }

        public void WriteByte(byte b)
        {
            port.Write(new[] { b }, 0, 1);
            // KKL-kabels geven alles wat we sturen terug (echo). Lees die weg; is het geen echo, dan is het al antwoord.
            int e = RawRead(60);
            if (e >= 0 && e != b) pushback.Enqueue((byte)e);
        }

        public int ReadByte(int timeoutMs)
        {
            if (pushback.Count > 0) return pushback.Dequeue();
            return RawRead(timeoutMs);
        }

        private int RawRead(int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds <= timeoutMs)
            {
                if (port.BytesToRead > 0) return port.ReadByte();
                Thread.Sleep(1);
            }
            return -1;
        }

        public void Dispose()
        {
            try { if (port.IsOpen) { port.BreakState = false; port.Close(); } } catch { }
            port.Dispose();
        }
    }

    public sealed class Kwp1281Fault
    {
        public string Code { get; set; }
        public string Status { get; set; }
        public string Description { get; set; }
    }

    public sealed class Kwp1281Module
    {
        public byte Address { get; set; }
        public string PartNumber { get; set; } = "";
        public string Component { get; set; } = "";
        public List<Kwp1281Fault> Faults { get; } = new List<Kwp1281Fault>();
        public string Error { get; set; }
        public int Baud { get; set; }
        public string Label => $"{Address:X2}  {Kwp1281.ModuleName(Address)}";
    }

    /// <summary>
    /// KWP1281 (VW, Audi, Seat, Skoda ±1995–2004) via een KKL-kabel.
    /// Verbinden: moduleadres met 5 baud, de module antwoordt met 55 en sleutelwoorden 01 8A; wij sturen het complement van 8A.
    /// Daarna blokken [lengte, teller, titel, data…, 03]; elke byte behalve de afsluitende 03 wordt door de ontvanger
    /// beantwoord met zijn complement. Titels: 09 = bevestiging, F6 = identificatie (tekst), 07 = foutcodes lezen,
    /// FC = foutcodes, 05 = foutcodes wissen, 06 = einde.
    /// </summary>
    public sealed class Kwp1281
    {
        private readonly IKLine line;
        private byte counter;
        public Kwp1281(IKLine line) { this.line = line; }

        /// <summary>Bekende adressen (zoals in VAG-diagnoseprogramma's).</summary>
        public static readonly Dictionary<byte, string> Modules = new Dictionary<byte, string>
        {
            [0x01] = "Motor", [0x02] = "Automaat", [0x03] = "Remmen / ABS", [0x08] = "Klimaatregeling", [0x15] = "Airbag",
            [0x16] = "Stuurwielelektronica", [0x17] = "Instrumentenpaneel", [0x19] = "CAN-gateway", [0x25] = "Startonderbreking (immobilizer)",
            [0x35] = "Centrale vergrendeling", [0x36] = "Stoelverstelling bestuurder", [0x37] = "Navigatie", [0x45] = "Interieurbewaking",
            [0x46] = "Centrale comfortmodule", [0x55] = "Koplampverstelling", [0x56] = "Radio", [0x57] = "TV-tuner", [0x75] = "Telematica",
            [0x76] = "Parkeerhulp", [0x77] = "Telefoon",
        };

        public static string ModuleName(byte a) => Modules.TryGetValue(a, out var n) ? n : "Module";

        /// <summary>Verbinden met een module. Geeft de identificatieteksten, of null als de module niet antwoordt.</summary>
        public List<string> Connect(byte address, out string error)
        {
            error = null;
            line.FiveBaudInit(address);
            int sync = line.ReadByte(400);
            if (sync < 0) { error = "geen antwoord"; return null; }
            if (sync != 0x55) { error = $"verkeerde synchronisatie ({sync:X2})"; return null; }
            int kw1 = line.ReadByte(100), kw2 = line.ReadByte(100);
            if (kw1 < 0 || kw2 < 0) { error = "geen sleutelwoorden"; return null; }
            Thread.Sleep(30);
            line.WriteByte((byte)~kw2);
            if (!(kw1 == 0x01 && kw2 == 0x8A))
            {
                error = $"module spreekt geen KWP1281 (sleutelwoorden {kw1:X2} {kw2:X2}, waarschijnlijk KWP2000 – nog niet ondersteund via KKL)";
                return null;
            }
            var blocks = ReadUntilAck();
            if (blocks == null) { error = "identificatie onvolledig"; return null; }
            return blocks.Where(b => b.Length >= 2 && b[1] == 0xF6)
                         .Select(b => Encoding.ASCII.GetString(b.Skip(2).Where(x => x >= 0x20 && x < 0x7F).ToArray()).Trim())
                         .Where(s => s.Length > 0).ToList();
        }

        public List<Kwp1281Fault> ReadFaults()
        {
            if (!SendBlock(0x07)) return null;
            var blocks = ReadUntilAck();
            if (blocks == null) return null;
            var list = new List<Kwp1281Fault>();
            foreach (var b in blocks.Where(x => x.Length >= 2 && x[1] == 0xFC))
                for (int i = 2; i + 2 < b.Length; i += 3)
                {
                    if (b[i] == 0xFF && b[i + 1] == 0xFF) continue;    // FF FF 88 = geen fouten
                    string code = VwTp20.Code(b[i], b[i + 1]);
                    byte st = b[i + 2];
                    list.Add(new Kwp1281Fault
                    {
                        Code = code,
                        Status = $"type {st & 0x7F:D2}" + ((st & 0x80) != 0 ? ", sporadisch" : ""),
                        Description = VwTp20.Describe(code),
                    });
                }
            return list;
        }

        public bool ClearFaults()
        {
            if (!SendBlock(0x05)) return false;
            return ReadUntilAck() != null;
        }

        public void End()
        {
            try { SendBlock(0x06); } catch { }
        }

        // ---- blokken ----
        private byte[] ReceiveBlock()
        {
            int len = line.ReadByte(1000);
            if (len < 3) return null;
            line.WriteByte((byte)~len);
            var data = new List<byte>();
            for (int k = 1; k <= len; k++)
            {
                int b = line.ReadByte(300);
                if (b < 0) return null;
                if (k == len) return b == 0x03 ? data.ToArray() : null;   // afsluitend 03, niet bevestigen
                data.Add((byte)b);
                line.WriteByte((byte)~b);
            }
            return null;
        }

        private bool SendBlock(byte title, params byte[] data)
        {
            counter++;
            var bytes = new List<byte> { (byte)(3 + data.Length), counter, title };
            bytes.AddRange(data);
            for (int i = 0; i < bytes.Count; i++)
            {
                Thread.Sleep(2);
                line.WriteByte(bytes[i]);
                int c = line.ReadByte(300);
                if (c != (byte)~bytes[i]) return false;
            }
            Thread.Sleep(2);
            line.WriteByte(0x03);
            return true;
        }

        /// <summary>Blokken van de module ontvangen en bevestigen, tot de module zelf bevestigt (dan zijn wij aan de beurt).</summary>
        private List<byte[]> ReadUntilAck()
        {
            var list = new List<byte[]>();
            for (int n = 0; n < 40; n++)
            {
                var b = ReceiveBlock();
                if (b == null || b.Length < 2) return null;
                counter = b[0];
                if (b[1] == 0x09) return list;
                list.Add(b);
                if (!SendBlock(0x09)) return null;
            }
            return null;
        }

        /// <summary>Alle (of de opgegeven) modules af: verbinden, foutcodes lezen, afsluiten.</summary>
        public static List<Kwp1281Module> Scan(Func<IKLine> open, IEnumerable<byte> addresses, Action<string> progress, CancellationToken ct)
        {
            var found = new List<Kwp1281Module>();
            using (var line = open())
            {
                foreach (byte a in addresses)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke(string.Format(Lang.T("KWP1281 – adres {0} ({1}) – {2} gevonden"), a.ToString("X2"), Lang.T(ModuleName(a)), found.Count));
                    var m = ReadModule(line, a);
                    if (m != null) found.Add(m);
                    Thread.Sleep(400);   // lijn laten rusten vóór de volgende 5-baud-init
                }
            }
            return found;
        }

        /// <summary>Eén module lezen; probeert 10400 en daarna 9600 baud. Null als de module niet antwoordt.</summary>
        public static Kwp1281Module ReadModule(IKLine line, byte a)
        {
            foreach (int baud in new[] { 10400, 9600 })
            {
                line.Baud = baud;
                var k = new Kwp1281(line);
                var ident = k.Connect(a, out string err);
                if (ident == null)
                {
                    if (err == "geen antwoord") return null;              // er zit niets op dit adres
                    if (err.StartsWith("verkeerde synchronisatie")) { Thread.Sleep(2600); continue; }   // andere baudrate?
                    return new Kwp1281Module { Address = a, Baud = baud, Error = err };
                }
                var m = new Kwp1281Module { Address = a, Baud = baud, PartNumber = ident.FirstOrDefault() ?? "", Component = ident.Skip(1).FirstOrDefault() ?? "" };
                var faults = k.ReadFaults();
                if (faults == null) m.Error = "foutcodes lezen mislukt";
                else m.Faults.AddRange(faults);
                k.End();
                return m;
            }
            return null;
        }

        public static string ClearModule(IKLine line, byte a, int baud)
        {
            line.Baud = baud > 0 ? baud : 10400;
            var k = new Kwp1281(line);
            if (k.Connect(a, out string err) == null) return err ?? "geen verbinding";
            bool ok = k.ClearFaults();
            var left = k.ReadFaults();
            k.End();
            return ok ? null : "de module bevestigde het wissen niet";
        }
    }

    /// <summary>Gesimuleerde Golf 4 op byteniveau (KWP1281), voor de demo-modus en de tests.</summary>
    public sealed class Kwp1281Simulator : IKLine
    {
        private sealed class Ecu
        {
            public string[] Ident;
            public List<(byte Hi, byte Lo, byte St)> Faults = new List<(byte, byte, byte)>();
        }

        private readonly Dictionary<byte, Ecu> ecus = new Dictionary<byte, Ecu>
        {
            [0x01] = new Ecu { Ident = new[] { "06A906018DH", "1.6l R4/2V    5V 0001" }, Faults = { (0x40, 0x71, 0x23) } },          // 16497
            [0x17] = new Ecu { Ident = new[] { "1J0920806B", "KOMBI+WEGFAHRSP VDO V57" } },
            [0x15] = new Ecu { Ident = new[] { "1C0909605F", "05 AIRBAG VW61 0202" }, Faults = { (0x05, 0x13, 0x80 | 0x1B) } },       // 01299 sporadisch
        };

        private readonly Queue<byte> outQ = new Queue<byte>();
        private Ecu ecu;
        private byte counter;
        private enum Mode { Idle, WaitKwComplement, Sending, WaitComplement, Receiving }
        private Mode mode = Mode.Idle;
        private readonly Queue<(byte Title, byte[] Data)> pendingBlocks = new Queue<(byte, byte[])>();
        private byte[] sending; private int sendIdx;
        private readonly List<byte> rx = new List<byte>();
        private int rxLen = -1;

        public string Description => "Demo-modus (gesimuleerde VW Golf 4, KWP1281)";
        public int Baud { get; set; } = 10400;
        public void Dispose() { }

        public void FiveBaudInit(byte address)
        {
            outQ.Clear(); pendingBlocks.Clear(); rx.Clear(); rxLen = -1;
            mode = Mode.Idle;
            if (!ecus.TryGetValue(address, out ecu)) { ecu = null; return; }
            if (Baud != 10400) { outQ.Enqueue(0x3F); return; }    // verkeerde baudrate: onzin
            counter = 0;
            outQ.Enqueue(0x55); outQ.Enqueue(0x01); outQ.Enqueue(0x8A);
            mode = Mode.WaitKwComplement;
        }

        public int ReadByte(int timeoutMs)
        {
            if (outQ.Count == 0) return -1;
            byte b = outQ.Dequeue();
            if (mode == Mode.Sending)
            {
                bool last = sendIdx == sending.Length - 1;
                if (last) { mode = Mode.Receiving; rx.Clear(); rxLen = -1; }
                else mode = Mode.WaitComplement;
            }
            return b;
        }

        public void WriteByte(byte b)
        {
            switch (mode)
            {
                case Mode.WaitKwComplement:
                    if (b == 0x75)
                    {
                        foreach (var s in ecu.Ident) pendingBlocks.Enqueue((0xF6, Encoding.ASCII.GetBytes(s)));
                        SendNext();
                    }
                    break;
                case Mode.WaitComplement:
                    if (b == (byte)~sending[sendIdx]) { sendIdx++; outQ.Enqueue(sending[sendIdx]); mode = Mode.Sending; }
                    break;
                case Mode.Receiving:
                    if (rxLen < 0) { rxLen = b; outQ.Enqueue((byte)~b); break; }
                    rx.Add(b);
                    if (rx.Count < rxLen) outQ.Enqueue((byte)~b);
                    else Handle(rx[1], rx.Skip(2).Take(rx.Count - 3).ToArray());
                    break;
            }
        }

        private byte[] Block(byte title, byte[] data)
        {
            counter++;
            var l = new List<byte> { (byte)(3 + data.Length), counter, title };
            l.AddRange(data);
            l.Add(0x03);
            return l.ToArray();
        }

        private void SendNext()
        {
            var next = pendingBlocks.Count > 0 ? pendingBlocks.Dequeue() : ((byte)0x09, new byte[0]);
            sending = Block(next.Item1, next.Item2);   // volgnummer pas bij versturen
            sendIdx = 0;
            outQ.Enqueue(sending[0]);
            mode = Mode.Sending;
        }

        private void Handle(byte title, byte[] data)
        {
            counter = rx[0];
            switch (title)
            {
                case 0x09: SendNext(); break;                                       // bevestiging: volgend blok of zelf bevestigen
                case 0x07:
                {
                    var d = new List<byte>();
                    if (ecu.Faults.Count == 0) d.AddRange(new byte[] { 0xFF, 0xFF, 0x88 });
                    foreach (var f in ecu.Faults) d.AddRange(new[] { f.Hi, f.Lo, f.St });
                    pendingBlocks.Enqueue((0xFC, d.ToArray()));
                    SendNext();
                    break;
                }
                case 0x05: ecu.Faults.Clear(); SendNext(); break;
                case 0x06: mode = Mode.Idle; break;
                default: pendingBlocks.Enqueue((0x0A, new byte[0])); SendNext(); break;
            }
        }
    }
}
