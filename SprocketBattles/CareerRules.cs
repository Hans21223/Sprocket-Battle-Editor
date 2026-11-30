using System.Text.Json;

namespace SprocketBattles;

/// Research: each line advances through the dates of the game's own technology for it (StreamingAssets\Technology).
/// The game builds a design with every line's technology at the design's one date, so a design is allowed when each
/// line it uses is researched up to its step at that date. Radial and V engines, constant-mesh and synchromesh
/// gearboxes and long torsion bars come with their line's step, as the game dates them.
public sealed class CareerTech
{
    public const string Cannon = "Cannon", Engine = "Engine", Drivetrain = "Drivetrain", RunningGear = "Running gear", TurretDrive = "Turret drive";
    public static readonly string[] Lines = { Cannon, Engine, Drivetrain, RunningGear, TurretDrive };

    public IReadOnlyDictionary<string, DateTime[]> Steps { get; }
    /// What each step brings that's worth naming ("Radial engines", "Guns to 75 mm"; "" for just better parts).
    public IReadOnlyDictionary<string, string[]> Labels { get; }
    /// The calibre each cannon step is made for (its technology's "calibre"), for contract guns.
    public IReadOnlyList<int> CannonCalibres { get; }
    /// Every line's step dates together, for the enemy's pace.
    public DateTime[] AllDates { get; }

    public CareerTech(IEnumerable<(string Type, DateTime Date, int Calibre)> technology)
    {
        var known = technology.Where(t => LineOf(t.Type) != null).ToList();
        Steps = Lines.ToDictionary(line => line, line => known.Where(t => LineOf(t.Type) == line).Select(t => t.Date).Distinct().OrderBy(d => d).ToArray());
        Labels = Lines.ToDictionary(line => line, line => Steps[line].Select(d => string.Join(", ", known
            .Where(t => LineOf(t.Type) == line && t.Date == d).Select(t => t.Type switch
            {
                "cannon" when t.Calibre > 0 => $"Guns to {t.Calibre} mm",
                "inlineEngineLayout" => "Inline engines",
                "radialEngineLayout" => "Radial engines",
                "vEngineLayout" => "V engines",
                "slidingMesh" => "Sliding mesh",
                "constantMesh" => "Constant mesh",
                "synchromesh" => "Synchromesh",
                "torsionBar" => "Torsion bars",
                _ => "",
            }).Where(l => l.Length > 0).Distinct())).ToArray());
        CannonCalibres = Steps[Cannon].Select(d => known.Where(t => t.Type == "cannon" && t.Date == d).Select(t => t.Calibre).DefaultIfEmpty(0).Max()).ToArray();
        AllDates = Steps.Values.SelectMany(d => d).Distinct().OrderBy(d => d).ToArray();
    }

    static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// The game's technology files (some have trailing commas); one that can't be read is left out.
    public static CareerTech Read(string folder)
    {
        var technology = new List<(string, DateTime, int)>();
        if (Directory.Exists(folder))
            foreach (var file in Directory.GetFiles(folder, "*.json"))
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file), Lenient);
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("type", out var type) || !r.TryGetProperty("date", out var date) || Eras.Date(date.GetString()) is not { } when) continue;
                    int calibre = r.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object
                        && p.TryGetProperty("calibre", out var c) && c.TryGetInt32(out int mm) ? mm : 0;
                    technology.Add((type.GetString() ?? "", when, calibre));
                }
                catch (Exception) { }
        return new CareerTech(technology);
    }

    static string? LineOf(string type) => type switch
    {
        "cannon" => Cannon,
        "combustionEngine" or "inlineEngineLayout" or "radialEngineLayout" or "vEngineLayout" => Engine,
        "transmission" or "driveshaft" or "slidingMesh" or "constantMesh" or "synchromesh" => Drivetrain,
        "traverseMotor" or "layingDrive" => TurretDrive,
        "trackAssembly" or "trackSuspension" or "trackBelt" or "torsionBar" or "roadwheel" or "roadwheelArray" or "roadwheelMount"
            or "idlerWheel" or "idlerWheelMount" or "returnRoller" or "returnRollerArray" or "returnRollerMount"
            or "sprocketWheel" or "sprocketWheelMount" => RunningGear,
        _ => null, // armour materials: not researched yet
    };

    /// A line's step at a date: the last one on or before it (-1: before the line's first technology).
    public int StepAt(string line, DateTime date) => Array.FindLastIndex(Steps[line], d => d <= date);

    /// What a design needs that isn't researched yet, a line each (empty: allowed). Engine, drivetrain and running gear
    /// always count; the cannon line only with a gun, turret drive only with a turret ring.
    public List<string> Missing(DesignFacts design, IReadOnlyDictionary<string, int> researched)
    {
        var missing = new List<string>();
        foreach (var line in Lines)
        {
            if (line == Cannon && design.Calibres.Length == 0 || line == TurretDrive && !design.Turret) continue;
            int need = StepAt(line, design.Date), have = researched.TryGetValue(line, out int r) ? r : -1;
            if (need > have)
                missing.Add($"{line}: needs the {Steps[line][need]:yyyy} step (researched: {(have < 0 ? "none" : Steps[line][have].ToString("yyyy"))})");
        }
        return missing;
    }

    /// The latest date an armed, turreted design can carry with this research: the day before the first step any line
    /// hasn't researched (DateTime.MaxValue when all are done).
    public DateTime Buildable(IReadOnlyDictionary<string, int> researched)
    {
        var limit = DateTime.MaxValue;
        foreach (var line in Lines)
        {
            int next = (researched.TryGetValue(line, out int r) ? r : -1) + 1;
            if (next < Steps[line].Length && Steps[line][next].AddDays(-1) < limit) limit = Steps[line][next].AddDays(-1);
        }
        return limit;
    }

    /// A research step's price: dearer and slower the further along its line.
    public static (long Cost, int Weeks) Price(int step) => (3000 + 2500L * step, 1 + step / 2);
}

public sealed class CareerSector
{
    public string Name { get; set; } = "";
    public string Map { get; set; } = "";
    public bool Ours { get; set; }
    public float X { get; set; }  // its place on the world map, 0 to 1 across
    public float Y { get; set; }  // ...and down
    public List<int> Borders { get; set; } = new(); // the sectors it borders
}

/// A design job from HQ: limits a submitted design must meet, its pay and how many weeks it stays on offer.
public sealed class CareerContract
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public int MaxMass { get; set; }   // kg
    public int MinSpeed { get; set; }  // km/h
    public int MaxCost { get; set; }
    public int MinGun { get; set; }    // mm; 0: no gun needed
    public int MaxCrew { get; set; }
    public int Pay { get; set; }
    public int Reputation { get; set; }
    public int WeeksLeft { get; set; }

    /// The limits a design misses (empty: it passes). NaN speed: it couldn't be measured, which never passes.
    public List<string> Misses(DesignFacts d, float topSpeed)
    {
        var misses = new List<string>();
        if (d.Mass > MaxMass) misses.Add($"Weight {d.Mass / 1000:0.0} t: at most {MaxMass / 1000f:0.0} t");
        if (!(topSpeed >= MinSpeed)) misses.Add(float.IsNaN(topSpeed) ? "Top speed couldn't be measured" : $"Top speed {topSpeed:0} km/h: at least {MinSpeed} km/h");
        if (d.Cost > MaxCost) misses.Add($"Cost {d.Cost:N0}: at most {MaxCost:N0}");
        if (d.MainGun < MinGun) misses.Add($"Main gun {d.MainGun} mm: at least {MinGun} mm");
        if (d.Crew < 1) misses.Add("No crew");
        else if (d.Crew > MaxCrew) misses.Add($"Crew {d.Crew}: at most {MaxCrew}");
        return misses;
    }
}

public sealed class ResearchProject
{
    public string Line { get; set; } = "";
    public int Step { get; set; }
    public int WeeksLeft { get; set; }
}

/// A design in service: what the faction fields in its battles. The fingerprint pins the version that passed.
public sealed class ServiceDesign
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public int Cost { get; set; }
}

/// A career: a tank design company in its country's war, one week a turn. The war is on a world map of sectors that
/// border each other, with our capital and the enemy's at its far ends; the front is wherever our sectors border
/// theirs. The armies choose their own battles; the company's designs in service fight them.
public sealed class CareerSave
{
    public int FormatVersion { get; set; } = 3;
    public string Id { get; set; } = "";
    public CareerBanner Company { get; set; } = new();
    public CareerBanner Country { get; set; } = new(); // the company's home country, which buys its designs
    public CareerBanner Enemy { get; set; } = new();
    public string Faction { get; set; } = "";       // our designs' faction
    public string EnemyFaction { get; set; } = "";  // empty: the game's own designs
    public bool Ironman { get; set; }
    public int Difficulty { get; set; } = 1;        // 0 easy, 1 normal, 2 hard
    public DateTime Start { get; set; }
    public int Week { get; set; } = 1;
    public long Credits { get; set; }
    public int Reputation { get; set; }
    public int Seed { get; set; }
    public int MapSeed { get; set; }                // the world map's picture is drawn again from this
    public Dictionary<string, int> Research { get; set; } = new();
    public List<ResearchProject> Projects { get; set; } = new();
    public List<CareerSector> Sectors { get; set; } = new();
    public int Home { get; set; }                   // our capital
    public int EnemyCapital { get; set; }
    public List<CareerContract> Contracts { get; set; } = new();
    public List<ServiceDesign> Service { get; set; } = new();
    public int EnemyTarget { get; set; } = -1;      // the sector of ours the enemy attacks this week (-1: none)
    public bool Defended { get; set; }              // ...and that battle is over
    public int OurTarget { get; set; } = -1;        // the enemy sector our army attacks this week (-1: none)
    public bool Attacked { get; set; }              // ...and that battle is over
    public string Outcome { get; set; } = "";       // "", "won" or "lost"

    public DateTime Today => Start.AddDays(7 * (Week - 1));

    public string? Check()
    {
        int n = Sectors?.Count ?? 0;
        bool Fine(CareerSector? x, int i) => x != null && !string.IsNullOrWhiteSpace(x.Map) && x.Borders != null
            && x.Borders.All(b => b >= 0 && b < n && b != i && Sectors![b]?.Borders?.Contains(i) == true);
        bool map = n is >= 3 and < CareerMap.Island && Sectors!.Select(Fine).All(ok => ok)
            && Home >= 0 && Home < n && EnemyCapital >= 0 && EnemyCapital < n && Home != EnemyCapital
            && (Outcome is "won" or "lost" || Sectors[Home].Ours && !Sectors[EnemyCapital].Ours)
            && (EnemyTarget == -1 || EnemyTarget >= 0 && EnemyTarget < n && (Defended || Sectors[EnemyTarget].Ours))
            && (OurTarget == -1 || OurTarget >= 0 && OurTarget < n && (Attacked || !Sectors[OurTarget].Ours));
        return FormatVersion != 3 || string.IsNullOrWhiteSpace(Id) || Difficulty is < 0 or > 2 || Week < 1
            || Credits is > long.MaxValue / 4 or < -(long.MaxValue / 4) || Outcome is not ("" or "won" or "lost") || !map
            || Company?.Valid != true || Country?.Valid != true || Enemy?.Valid != true || Research == null || Projects == null
            || Contracts == null || Service == null || Faction == null || EnemyFaction == null
            || Projects.Any(p => p == null || p.WeeksLeft < 0 || p.Step < 0) || Contracts.Any(c => c == null) || Service.Any(d => d == null)
            ? "The saved career is damaged." : null;
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public static CareerSave? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<CareerSave>(json) is { } save && save.Check() == null ? save : null; }
        catch (Exception) { return null; }
    }
}

/// The war's rules: a new career, the week's money and research, contracts, battles and the end of a week.
public static class CareerRules
{
    public static readonly long[] StartingFunds = { 80000, 60000, 40000 };
    public const int SectorCount = 16, Offers = 3;

    /// A new career: a world map for its seed with the sectors on the given maps in turn (repeating when there are fewer),
    /// the research its start date already has, its first contracts and the first week's battles.
    public static CareerSave New(string id, int seed, DateTime start, int difficulty, bool ironman, CareerBanner company, CareerBanner country,
        CareerBanner enemy, string faction, string enemyFaction, IReadOnlyList<string> maps, CareerTech tech, IReadOnlyList<Eras.Era> eras)
    {
        if (maps.Count == 0) throw new ArgumentException("A career needs at least one map.", nameof(maps));
        // A war starts once every line has its first technology (the game's tanks begin in 1916), so there's something to field.
        var firsts = CareerTech.Lines.Where(l => tech.Steps[l].Length > 0).Select(l => tech.Steps[l][0]).ToList();
        if (firsts.Count > 0 && firsts.Max() > start) start = firsts.Max();
        var s = new CareerSave
        {
            Id = id, Seed = seed, Start = start, Difficulty = Math.Clamp(difficulty, 0, 2), Ironman = ironman, Company = company, Country = country, Enemy = enemy,
            Faction = faction, EnemyFaction = enemyFaction, Credits = StartingFunds[Math.Clamp(difficulty, 0, 2)],
        };
        var world = CareerMap.Make(seed, SectorCount);
        var names = new Random(unchecked(seed ^ 0x2545f491));
        var used = new HashSet<string>();
        for (int i = 0; i < SectorCount; i++)
        {
            string name;
            do name = CareerMap.PlaceName(names); while (!used.Add(name));
            s.Sectors.Add(new CareerSector
            {
                Name = name, Map = maps[i % maps.Count], Ours = world.Ours[i], X = world.Sites[i].X, Y = world.Sites[i].Y, Borders = world.Borders[i],
            });
        }
        (s.MapSeed, s.Home, s.EnemyCapital) = (world.Seed, world.Home, world.Capital);
        foreach (var line in CareerTech.Lines) s.Research[line] = tech.StepAt(line, start);
        var rng = Rng(s);
        Refill(s, tech, eras, rng);
        Battles(s, rng);
        return s;
    }

    /// The week's random numbers, the same however often the week is loaded again (a reload can't reroll it).
    static Random Rng(CareerSave s, int salt = 0) => new(unchecked(s.Seed * 31 + s.Week * 7919 + salt * 104729));

    /// One side's sectors that border the other's: the front, ours (ours: true) or the enemy's.
    public static IEnumerable<int> FrontLine(CareerSave s, bool ours = true) =>
        Enumerable.Range(0, s.Sectors.Count).Where(i => s.Sectors[i].Ours == ours && s.Sectors[i].Borders.Any(b => s.Sectors[b].Ours != ours));

    /// The week's battles, on sectors of the front: the enemy attacks some weeks (easy: half of them, hard: every one),
    /// our army three weeks in four.
    static void Battles(CareerSave s, Random rng)
    {
        int Pick(bool ours, bool attacks) { var front = FrontLine(s, ours).ToList(); return attacks && front.Count > 0 ? front[rng.Next(front.Count)] : -1; }
        s.EnemyTarget = Pick(ours: true, attacks: rng.Next(4) < s.Difficulty + 2);
        s.OurTarget = Pick(ours: false, attacks: rng.Next(4) < 3);
    }

    /// The week's income: a retainer, and the army's orders for our designs while one's in service (more the more
    /// ground our country holds, the same at the start whatever the map's size).
    public static long Income(CareerSave s) => 2000 + (s.Service.Count > 0 ? 14000L * s.Sectors.Count(x => x.Ours) / s.Sectors.Count : 0);

    /// The enemy's technology date: the next step of the game's technology every few weeks, sooner on harder careers.
    public static DateTime EnemyDate(CareerSave s, CareerTech tech)
    {
        if (tech.AllDates.Length == 0) return s.Start;
        int first = Math.Max(0, Array.FindLastIndex(tech.AllDates, d => d <= s.Start));
        int every = s.Difficulty switch { 0 => 6, 1 => 4, _ => 3 };
        return tech.AllDates[Math.Min(first + (s.Week - 1) / every, tech.AllDates.Length - 1)];
    }

    static readonly (string Title, int Speed, float Gun, int Crew, int Reputation)[] Classes =
        { ("Light tank", 45, 0.4f, 3, 4), ("Medium tank", 35, 0.6f, 5, 6), ("Heavy tank", 25, 0.85f, 6, 9) };

    /// A contract within reach of our research: its class's weight from the era's own light/medium/heavy limits, a gun
    /// sized from the cannon technology we have, a cost cap from its weight.
    public static CareerContract Offer(CareerSave s, CareerTech tech, IReadOnlyList<Eras.Era> eras, Random rng)
    {
        var date = tech.Buildable(s.Research);
        var era = eras.LastOrDefault(e => e.Start <= date);
        int kind = rng.Next(Classes.Length);
        var c = Classes[kind];
        int medium = era?.MediumMass ?? 15000, heavy = era?.HeavyMass ?? 30000;
        int maxMass = kind switch { 0 => medium, 1 => heavy, _ => heavy * 3 / 2 };
        int cannon = tech.StepAt(CareerTech.Cannon, date);
        int calibre = cannon >= 0 && tech.CannonCalibres[cannon] > 0 ? tech.CannonCalibres[cannon] : 20;
        int maxCost = maxMass * 13 / 10 / 500 * 500;
        return new CareerContract
        {
            Id = $"w{s.Week}-{rng.Next():x8}", Title = c.Title, MaxMass = maxMass, MinSpeed = c.Speed + rng.Next(-5, 6),
            MaxCost = maxCost, MinGun = Math.Max(5, (int)(c.Gun * calibre) / 5 * 5), MaxCrew = c.Crew,
            Pay = Math.Max(500, maxCost / 2 / 500 * 500), Reputation = c.Reputation, WeeksLeft = 4 + rng.Next(3),
        };
    }

    static void Refill(CareerSave s, CareerTech tech, IReadOnlyList<Eras.Era> eras, Random rng)
    {
        while (s.Contracts.Count < Offers) s.Contracts.Add(Offer(s, tech, eras, rng));
    }

    /// A design delivered for a contract: its pay and reputation, and it goes into service (replacing an older version).
    public static void Deliver(CareerSave s, CareerContract contract, ServiceDesign design)
    {
        if (!s.Contracts.Remove(contract)) throw new InvalidOperationException("That contract is no longer on offer.");
        s.Credits += contract.Pay;
        s.Reputation += contract.Reputation;
        s.Service.RemoveAll(d => string.Equals(d.Path, design.Path, StringComparison.OrdinalIgnoreCase));
        s.Service.Add(design);
    }

    /// Research the next step of a line (one project a line at a time), paid at the start. Null when started.
    public static string? StartResearch(CareerSave s, CareerTech tech, string line)
    {
        if (!tech.Steps.TryGetValue(line, out var steps)) return "There's no such research line.";
        if (s.Projects.Any(p => p.Line == line)) return $"{line} research is already under way.";
        int step = (s.Research.TryGetValue(line, out int r) ? r : -1) + 1;
        if (step >= steps.Length) return $"{line} is fully researched.";
        var (cost, weeks) = CareerTech.Price(step);
        if (s.Credits < cost) return $"The {steps[step]:yyyy} {line} step costs {cost:N0}; you have {s.Credits:N0}.";
        s.Credits -= cost;
        s.Projects.Add(new ResearchProject { Line = line, Step = step, WeeksLeft = weeks });
        return null;
    }

    /// Tanks a side in this week's battles: more as the war goes on; the enemy brings more on harder careers.
    public static (int Ours, int Theirs) Forces(CareerSave s)
    {
        int ours = Math.Min(6, 2 + (s.Week - 1) / 8);
        return (ours, Math.Clamp(ours + s.Difficulty - 1, 1, 8));
    }

    /// Whether a battle is still to be fought this week: our army's attack (weAttack) or the enemy's.
    public static bool Due(CareerSave s, bool weAttack) => s.Outcome.Length == 0 && (weAttack ? s.OurTarget >= 0 && !s.Attacked : s.EnemyTarget >= 0 && !s.Defended);

    /// An auto-resolved battle: the attacker wins with its strength (its tanks' costs added up) to the power 1.5, against
    /// both sides' together. The loser loses half to nine tenths of its tanks (at least one), the winner up to two fifths.
    public static (bool AttackerWon, int AttackerLosses, int DefenderLosses) AutoResolve(IReadOnlyList<int> attacker, IReadOnlyList<int> defender, Random rng)
    {
        double a = Math.Pow(Math.Max(1, attacker.Sum(x => (double)x)), 1.5), d = Math.Pow(Math.Max(1, defender.Sum(x => (double)x)), 1.5);
        bool won = rng.NextDouble() < a / (a + d);
        int Lost(int count, bool loser) => count == 0 ? 0 : loser
            ? Math.Clamp((int)Math.Ceiling(count * (0.5 + 0.4 * rng.NextDouble())), 1, count)
            : Math.Min(count, (int)(count * 0.4 * rng.NextDouble()));
        return (won, Lost(attacker.Count, !won), Lost(defender.Count, won));
    }

    /// A battle's result, played or auto-resolved: the sector changes hands if the attacker won, and the company's
    /// reputation follows its tanks (the army replaces its own losses). A win pays a bonus; the war ends when a capital falls.
    public static void Fought(CareerSave s, bool weAttacked, bool weWon)
    {
        if (!Due(s, weAttacked)) throw new InvalidOperationException("That battle isn't due.");
        int sector = weAttacked ? s.OurTarget : s.EnemyTarget;
        if (weAttacked && weWon) s.Sectors[sector].Ours = true;
        if (!weAttacked && !weWon) s.Sectors[sector].Ours = false;
        if (weAttacked) s.Attacked = true; else s.Defended = true;
        s.Credits += weWon ? weAttacked ? 3000 : 1500 : 0;
        s.Reputation += weWon ? weAttacked ? 6 : 3 : weAttacked ? -2 : -4;
        if (s.Sectors[s.EnemyCapital].Ours) s.Outcome = "won";
        else if (!s.Sectors[s.Home].Ours) s.Outcome = "lost";
    }

    /// The end of a week, once its battles are over: income, research and contract time, the next week's offers and
    /// battles. An ironman career that's in debt with nothing in service is lost. Null when the week ended.
    public static string? EndWeek(CareerSave s, CareerTech tech, IReadOnlyList<Eras.Era> eras)
    {
        if (s.Outcome.Length > 0) return "This career is over.";
        if (Due(s, weAttack: false) || Due(s, weAttack: true)) return "This week's battles are still to be fought.";
        s.Credits += Income(s);
        foreach (var p in s.Projects)
            if (--p.WeeksLeft <= 0) s.Research[p.Line] = Math.Max(s.Research.TryGetValue(p.Line, out int r) ? r : -1, p.Step);
        s.Projects.RemoveAll(p => p.WeeksLeft <= 0);
        foreach (var c in s.Contracts) c.WeeksLeft--;
        s.Contracts.RemoveAll(c => c.WeeksLeft <= 0);
        s.Week++;
        s.Attacked = s.Defended = false;
        var rng = Rng(s);
        Refill(s, tech, eras, rng);
        Battles(s, rng);
        if (s.Ironman && s.Credits < 0 && s.Service.Count == 0) s.Outcome = "lost";
        return null;
    }

    /// The week's battle random numbers (separate from the week's offers), for auto-resolving.
    public static Random BattleRng(CareerSave s, bool weAttacked) => Rng(s, weAttacked ? 1 : 2);
}
