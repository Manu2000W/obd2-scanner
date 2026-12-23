using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OBD2Scanner
{
    /// <summary>
    /// VW Transport Protocol 2.0 (TP 2.0) over CAN, zoals VW, Audi, Seat en Skoda van ±2004–2012 dat gebruiken
    /// (o.a. Golf 5/6, Audi A3 8P, Passat B6, Octavia 2). Bovenop TP 2.0 spreken de modules KWP2000.
    ///
    /// Verloop per module:
    ///   1. kanaal openen: op CAN-ID 200 "dd C0 00 10 00 03 01" (dd = logisch adres van de module);
    ///      de module antwoordt op 200+dd met "00 D0 rr r' tt t' 01": op welk ID wij luisteren (rr) en zenden (tt);
    ///   2. timingparameters afspreken: "A0 0F 8A FF 32 FF" → "A1 ...";
    ///   3. KWP2000-berichten in dataframes: eerste byte = opcode (hoge 4 bits) + volgnummer (lage 4 bits),
    ///      daarna 2 bytes lengte en de KWP-bytes. Opcode 0/1 = ontvanger moet bevestigen (ACK "B" + volgend nummer);
    ///      1/3 = laatste frame van het bericht;
    ///   4. kanaal sluiten: "A8".
    /// De adapter staat hierbij in de ruwe CAN-modus (ATCAF0, ATH1); RestoreSessionAsync (ATD) zet alles terug.
    /// Alleen lezen en (na bevestiging door de gebruiker) foutcodes wissen; er wordt niets geprogrammeerd.
    /// </summary>
    public sealed class VwTp20
    {
        private readonly Elm327 elm;
        private int txId, rxId;
        private int txSeq, rxSeq;
        public bool Open { get; private set; }
        public int Destination { get; private set; }
        public int TxId => txId;
        public int RxId => rxId;

        public VwTp20(Elm327 elm) { this.elm = elm; }

        /// <summary>Adapter klaarzetten voor ruwe CAN-frames. Eén keer per zoek- of leesronde.</summary>
        public async Task PrepareAsync()
        {
            // ATAT2: adaptieve wachttijd, zodat de adapter snel na het laatste frame terugkomt en wij op tijd bevestigen.
            foreach (var cmd in new[] { "ATH1", "ATCAF0", "ATAT2", "ATST32", "ATR1" })
                await elm.SendAsync(cmd, 1500);
        }

        /// <summary>Kanaal naar module <paramref name="dest"/> openen. False = geen module op dit adres.</summary>
        public async Task<bool> OpenAsync(int dest)
        {
            Open = false;
            Destination = dest;
            int setupReply = 0x200 + dest;
            await elm.SendAsync("ATSH200", 1500);
            await elm.SendAsync($"ATCRA{setupReply:X3}", 1500);
            string raw = await elm.SendAsync($"{dest:X2}C00010000301", 1500);
            var frame = Frames(raw, setupReply).FirstOrDefault(f => f.Length >= 7 && f[1] == 0xD0);
            if (frame == null) return false;

            // Antwoord: [00, D0, rx-laag, rx-hoog, tx-laag, tx-hoog, 01] – rx = waar de module op zendt (wij luisteren), tx = waar wij zenden.
            int a = frame[2] | ((frame[3] & 0x07) << 8), b = frame[4] | ((frame[5] & 0x07) << 8);
            foreach (var (rx, tx) in new[] { (a, b), (b, a) })
            {
                txId = tx; rxId = rx;
                await elm.SendAsync($"ATSH{txId:X3}", 1500);
                await elm.SendAsync($"ATCRA{rxId:X3}", 1500);
                string p = await elm.SendAsync("A00F8AFF32FF", 1500);
                if (Frames(p, rxId).Any(f => f.Length >= 1 && f[0] == 0xA1))
                {
                    txSeq = 0; rxSeq = 0;
                    Open = true;
                    return true;
                }
            }
            return false;
        }

        public async Task CloseAsync()
        {
            if (!Open) return;
            Open = false;
            try { await elm.SendAsync("A8", 1000); } catch { }
        }

        /// <summary>
        /// Eén KWP2000-verzoek (max. 5 bytes) en het antwoord. Wacht door bij 'even geduld' (7F xx 78).
        /// Geeft null als er geen (volledig) antwoord kwam.
        /// </summary>
        public async Task<byte[]> RequestAsync(params byte[] kwp)
        {
            if (!Open) return null;
            if (kwp.Length > 5) throw new ArgumentException("TP 2.0: verzoek langer dan één frame wordt niet ondersteund.");
            var frame = new List<byte> { (byte)(0x10 | txSeq), 0x00, (byte)kwp.Length };
            frame.AddRange(kwp);
            txSeq = (txSeq + 1) & 0x0F;
            string raw = await elm.SendAsync(Hex(frame), 3000);

            var msg = new List<byte>();
            int expected = -1;
            for (int round = 0; round < 40; round++)
            {
                bool needAck = false, complete = false;
                foreach (var f in Frames(raw, rxId))
                {
                    if (f.Length == 0) continue;
                    int op = f[0] >> 4;
                    if (op == 0xB || op == 0x9) continue;                       // bevestiging van ons verzoek
                    if (op == 0xA) { if (f[0] == 0xA8) { Open = false; return null; } continue; }   // A8 = module sluit het kanaal
                    if (op > 3) continue;
                    rxSeq = f[0] & 0x0F;
                    int start = 1;
                    if (expected < 0)
                    {
                        if (f.Length < 3) continue;
                        expected = (f[1] << 8) | f[2];
                        start = 3;
                    }
                    for (int i = start; i < f.Length && msg.Count < expected; i++) msg.Add(f[i]);
                    if (op == 0 || op == 1) needAck = true;
                    if (op == 1 || op == 3) complete = true;
                }

                if (complete && expected >= 0 && msg.Count >= expected)
                {
                    var m = msg.Take(expected).ToArray();
                    if (m.Length >= 3 && m[0] == 0x7F && m[2] == 0x78)
                    {
                        // Even geduld: bevestigen en het echte antwoord afwachten.
                        msg.Clear(); expected = -1;
                        raw = await Ack(true);
                        continue;
                    }
                    if (needAck) await Ack(false);
                    return m;
                }
                if (!needAck) return null;          // geen frames meer en niets te bevestigen: antwoord onvolledig
                raw = await Ack(true);             // bevestigen; de volgende reeks frames komt als antwoord daarop
            }
            return null;
        }

        private async Task<string> Ack(bool expectMore)
        {
            string ack = $"B{(rxSeq + 1) & 0x0F:X1}";
            return await elm.SendAsync(ack, expectMore ? 3000 : 800);
        }

        /// <summary>CAN-frames van één ID uit het adapterantwoord (ATH1: "300 A1 0F 8A FF 4A FF").</summary>
        public static IEnumerable<byte[]> Frames(string raw, int id)
        {
            foreach (var line in (raw ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 2 || t[0].Length != 3) continue;
                if (!int.TryParse(t[0], NumberStyles.HexNumber, null, out int fid) || fid != id) continue;
                var bytes = new List<byte>();
                foreach (var s in t.Skip(1))
                {
                    if (s.Length != 2 || !byte.TryParse(s, NumberStyles.HexNumber, null, out byte v)) { bytes = null; break; }
                    bytes.Add(v);
                }
                if (bytes != null) yield return bytes.ToArray();
            }
        }

        private static string Hex(IEnumerable<byte> b) => string.Concat(b.Select(x => x.ToString("X2")));

        // ------------------------------------------------------------------
        //  VAG-foutcodes
        // ------------------------------------------------------------------

        /// <summary>VAG toont foutcodes als 5-cijferig decimaal getal (bv. 0x0513 → 01299).</summary>
        public static string Code(byte hi, byte lo) => ((hi << 8) | lo).ToString("D5");

        /// <summary>Een paar veelvoorkomende VAG-codes, in eigen woorden. Onbekende codes: zoek op het nummer.</summary>
        public static string Describe(string code)
        {
            switch (code)
            {
                case "01299": return "Diagnose-interface van de databus (gateway): geen signaal/communicatie";
                case "01301": return "Spraakbediening: geen signaal/communicatie";
                case "01303": return "Telefoonmodule: geen signaal/communicatie";
                case "01304": return "Radio: geen signaal/communicatie";
                case "01317": return "Instrumentenpaneel: geen signaal/communicatie";
                case "01504": return "Kentekenplaatverlichting: storing";
                case "01518": return "Achteruitrijlamp links: onderbreking of sluiting naar plus";
                case "01853": return "Stoelverwarming linksvoor: elektrische storing in het circuit";
                case "03157": return "Functie beperkt door communicatiestoring";
                case "16955": return "Remlichtschakelaar: onplausibel signaal";
                case "17978": return "Motorregeling geblokkeerd door startonderbreking (immobilizer)";
                case "00532": return "Voedingsspanning: signaal te laag";
                case "00668": return "Voedingsspanning klem 30: signaal te laag";
                default: return $"VAG-foutcode {code} – zoek op dit nummer voor de omschrijving";
            }
        }

        /// <summary>Leesbare tekst uit een identificatie-antwoord (1A 9B): onderdeelnummer en modulenaam.</summary>
        public static string IdentText(byte[] p)
        {
            if (p == null || p.Length <= 2) return "";
            var sb = new StringBuilder();
            foreach (byte b in p.Skip(2)) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : ' ');
            return string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
