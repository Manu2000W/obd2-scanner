using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OBD2Scanner
{
    public sealed class GarageModule
    {
        public int Address { get; set; }
        public bool Extended { get; set; }
        public int RequestId { get; set; }
        public int ResponseId { get; set; }
        public string Name { get; set; }
        public string Method { get; set; }
        /// <summary>VW TP 2.0-module (logisch adres in Address).</summary>
        public bool Tp20 { get; set; }
        /// <summary>"MS" = Ford MS-CAN (pinnen 3/11); leeg = gewone diagnose-CAN.</summary>
        public string Bus { get; set; }
        public string SystemName { get; set; }
        public bool Can29 { get; set; }
        public bool Kwp1281 { get; set; }
        public int Baud { get; set; }

        public static GarageModule From(EcuModule m) => new GarageModule
        {
            Address = m.Address, Extended = m.Extended, RequestId = m.RequestId, ResponseId = m.ResponseId, Name = m.Name, Method = m.Method,
            Tp20 = m.Tp20, Bus = m.Bus, SystemName = m.SystemName, Can29 = m.Can29, Kwp1281 = m.Kwp1281, Baud = m.Baud
        };

        public EcuModule ToModule() => new EcuModule
        {
            Address = Address, Extended = Extended, RequestId = RequestId, ResponseId = ResponseId, Name = Name, Method = Method,
            Tp20 = Tp20 || Method == "TP2.0", Bus = Bus, SystemName = SystemName, Can29 = Can29, Kwp1281 = Kwp1281, Baud = Baud
        };
    }

    public sealed class GarageRecord
    {
        public DateTime Date { get; set; }
        /// <summary>Bv. "Motor", "Alle modules", "Motor – gewist".</summary>
        public string Source { get; set; }
        public double? Odometer { get; set; }
        public List<string> Codes { get; set; } = new List<string>();
    }

    /// <summary>Eén foutcode zoals hij het laatst gelezen is, met omschrijving (voor 'Laatste foutcodes').</summary>
    public sealed class SavedFault
    {
        public DateTime Date { get; set; }
        /// <summary>Bron: "Motor", "Alle modules" of "BMW DS2".</summary>
        public string Source { get; set; } = "";
        /// <summary>Module, bv. "7E0  Motor (ECM)"; leeg bij de motor via OBD-2.</summary>
        public string Module { get; set; } = "";
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public sealed class GarageVehicle
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Plate { get; set; } = "";
        public string Vin { get; set; } = "";
        public string Make { get; set; } = "";
        public string Model { get; set; } = "";
        public string Year { get; set; } = "";
        public string Engine { get; set; } = "";
        public string Notes { get; set; } = "";
        public string ProfileName { get; set; } = "";
        /// <summary>Laatst werkende ELM-protocolnummer (1–9), om sneller te verbinden.</summary>
        public string Protocol { get; set; } = "";
        public string ProtocolName { get; set; } = "";
        /// <summary>Herkenning zonder VIN: protocol | kalibratie-ID | ondersteunde PID's.</summary>
        public string Fingerprint { get; set; } = "";
        public DateTime FirstSeen { get; set; } = DateTime.Now;
        public DateTime? LastSeen { get; set; }
        public List<GarageModule> Modules { get; set; } = new List<GarageModule>();
        public List<GarageRecord> History { get; set; } = new List<GarageRecord>();
        /// <summary>De laatst gelezen foutcodes, per bron/module (een nieuwe lezing vervangt die van dezelfde bron en module).</summary>
        public List<SavedFault> LastFaults { get; set; } = new List<SavedFault>();

        /// <summary>
        /// Vervangt de laatst bekende foutcodes van deze bron (en, als opgegeven, alleen van deze modules) door een nieuwe lezing.
        /// </summary>
        public void SetLastFaults(string source, IEnumerable<string> modules, IEnumerable<SavedFault> faults)
        {
            var mods = modules?.ToList();
            LastFaults.RemoveAll(f => f.Source == source && (mods == null || mods.Contains(f.Module)));
            LastFaults.AddRange(faults);
        }

        public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name
            : !string.IsNullOrWhiteSpace(Make + Model) ? $"{Make} {Model}".Trim()
            : !string.IsNullOrWhiteSpace(Vin) ? Vin : "Naamloze auto";
    }

    /// <summary>
    /// Lokale database van gescande auto's: %APPDATA%\OBD2Scanner\garage.json.
    /// </summary>
    public sealed class Garage
    {
        public const int MaxHistory = 100;
        public List<GarageVehicle> Vehicles { get; private set; } = new List<GarageVehicle>();
        public string FilePath { get; }

        public Garage(string filePath = null)
        {
            FilePath = filePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner", "garage.json");
        }

        private static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public void Load()
        {
            Vehicles = File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath, Encoding.UTF8)) : new List<GarageVehicle>();
        }

        private static List<GarageVehicle> Parse(string json)
        {
            var list = Json().Deserialize<List<GarageVehicle>>(json) ?? new List<GarageVehicle>();
            foreach (var v in list)
            {
                v.Modules = v.Modules ?? new List<GarageModule>();
                v.History = v.History ?? new List<GarageRecord>();
                foreach (var h in v.History) { h.Codes = h.Codes ?? new List<string>(); h.Date = h.Date.ToLocalTime(); }
                v.LastFaults = v.LastFaults ?? new List<SavedFault>();
                foreach (var f in v.LastFaults) f.Date = f.Date.ToLocalTime();
                v.FirstSeen = v.FirstSeen.ToLocalTime();
                if (v.LastSeen.HasValue) v.LastSeen = v.LastSeen.Value.ToLocalTime();
            }
            return list;
        }

        /// <summary>Veilig opslaan: eerst naar een tijdelijk bestand, dan vervangen.</summary>
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Json().Serialize(Vehicles), new UTF8Encoding(false));
            if (File.Exists(FilePath))
            {
                File.Copy(FilePath, FilePath + ".bak", true);
                File.Delete(FilePath);
            }
            File.Move(tmp, FilePath);
        }

        public void Export(string file) => File.WriteAllText(file, Json().Serialize(Vehicles), new UTF8Encoding(false));

        /// <summary>Voegt auto's uit een exportbestand toe; bestaande (zelfde Id of VIN) worden bijgewerkt als de import nieuwer is.</summary>
        public (int Added, int Updated) Import(string file)
        {
            int added = 0, updated = 0;
            foreach (var v in Parse(File.ReadAllText(file, Encoding.UTF8)))
            {
                var existing = Vehicles.FirstOrDefault(x => x.Id == v.Id) ?? (v.Vin.Length > 0 ? FindByVin(v.Vin) : null);
                if (existing == null) { Vehicles.Add(v); added++; }
                else if ((v.LastSeen ?? v.FirstSeen) > (existing.LastSeen ?? existing.FirstSeen))
                {
                    v.Id = existing.Id;
                    Vehicles[Vehicles.IndexOf(existing)] = v;
                    updated++;
                }
            }
            return (added, updated);
        }

        public GarageVehicle FindByVin(string vin)
            => string.IsNullOrWhiteSpace(vin) ? null
             : Vehicles.FirstOrDefault(v => v.Vin.Equals(vin.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Alleen een unieke treffer telt, anders is de herkenning te onzeker.</summary>
        public GarageVehicle FindByFingerprint(string fp)
        {
            if (string.IsNullOrEmpty(fp)) return null;
            var hits = Vehicles.Where(v => v.Fingerprint == fp).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }

        public GarageVehicle MostRecent => Vehicles.Where(v => v.LastSeen.HasValue).OrderByDescending(v => v.LastSeen).FirstOrDefault();

        public static string MakeFingerprint(string protocol, string calId, IEnumerable<int> pids)
        {
            var p = pids?.Where(x => x % 0x20 != 0).ToList() ?? new List<int>();
            if (p.Count == 0 && string.IsNullOrEmpty(calId)) return "";
            return $"{protocol}|{calId}|{string.Join(",", p.Select(x => x.ToString("X2")))}";
        }

        /// <summary>Map voor opgeslagen foutcodes (tekstbestanden). Te overschrijven voor tests.</summary>
        public static string FaultArchiveFolder { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OBD Scanner", "Foutcodes");

        /// <summary>
        /// Schrijft foutcodes als leesbaar tekstbestand naar <see cref="FaultArchiveFolder"/> en geeft het pad terug.
        /// </summary>
        public static string ArchiveFaults(GarageVehicle v, string what, IEnumerable<SavedFault> faults, double? odometer, string adapter)
        {
            Directory.CreateDirectory(FaultArchiveFolder);
            string car = v?.DisplayName ?? "Onbekende auto";
            string safe = new string(car.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            string file = Path.Combine(FaultArchiveFolder, $"{DateTime.Now:yyyy-MM-dd HHmmss} {safe}.txt");
            var list = faults.ToList();
            var sb = new StringBuilder();
            sb.AppendLine(Lang.T("OBD Scanner – foutcodes opgeslagen vóór wissen"));
            sb.AppendLine(new string('=', 60));
            sb.AppendLine(Lang.T("Datum:") + "      " + DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"));
            sb.AppendLine(Lang.T("Auto:") + "       " + car);
            if (!string.IsNullOrEmpty(v?.Vin)) sb.AppendLine($"VIN:        {v.Vin}");
            if (!string.IsNullOrEmpty(v?.Plate)) sb.AppendLine(Lang.T("Kenteken:") + "   " + v.Plate);
            if (odometer.HasValue) sb.AppendLine(Lang.T("Km-stand:") + "   " + odometer.Value.ToString("0"));
            if (!string.IsNullOrEmpty(adapter)) sb.AppendLine($"Adapter:    {adapter}");
            sb.AppendLine(Lang.T("Wat:") + "        " + Lang.T(what));
            sb.AppendLine();
            if (list.Count == 0) sb.AppendLine(Lang.T("Geen foutcodes gevonden."));
            foreach (var g in list.GroupBy(f => f.Module))
            {
                if (!string.IsNullOrEmpty(g.Key)) sb.AppendLine(Lang.T(g.Key));
                foreach (var f in g)
                    sb.AppendLine($"   {f.Code,-12} {Lang.T(f.Status),-22} {Lang.T(f.Description)}");
                sb.AppendLine();
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            return file;
        }

        public static void AddRecord(GarageVehicle v, GarageRecord r)
        {
            v.History.Add(r);
            if (v.History.Count > MaxHistory) v.History.RemoveRange(0, v.History.Count - MaxHistory);
        }
    }
}
