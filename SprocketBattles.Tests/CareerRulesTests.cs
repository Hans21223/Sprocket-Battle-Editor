using SprocketBattles;

internal static class CareerRulesTests
{
    static DateTime D(int year, int month = 1, int day = 1) => new(year, month, day);

    // Shaped like the game's StreamingAssets\Technology: radial engines and synchromesh as their own dated steps.
    static CareerTech Tech() => new(new (string, DateTime, int)[]
    {
        ("cannon", D(1916), 20), ("cannon", D(1920), 50), ("cannon", D(1940), 75),
        ("combustionEngine", D(1916), 0), ("radialEngineLayout", D(1918, 11, 12), 0), ("combustionEngine", D(1920), 0),
        ("transmission", D(1916), 0), ("synchromesh", D(1939, 9, 2), 0),
        ("trackAssembly", D(1916), 0), ("trackAssembly", D(1940), 0),
        ("traverseMotor", D(1916), 0), ("traverseMotor", D(1940), 0),
        ("sheetMetal", D(1916), 0),
    });

    static readonly Eras.Era[] EraList = { new("WWI", D(1914)), new("Interwar", D(1919), MediumMass: 12000, HeavyMass: 25000) };

    static readonly CareerBanner Us = new() { Name = "Velmark", Flag = 2, Colours = new[] { 9, 5, 0 }, MapColour = 9 };
    static readonly CareerBanner Them = new() { Name = "Korgrad", Flag = 5, Colours = new[] { 2, 0, 1 }, MapColour = 2 };
    static readonly CareerBanner Firm = new() { Name = "Velmark Motor Works", Flag = 0, Colours = new[] { 5, 1, 0 }, MapColour = 5 };

    static CareerSave Career(int seed = 7, int difficulty = 1, bool ironman = false) =>
        CareerRules.New("test", seed, D(1916), difficulty, ironman, Firm, Us, Them, "Ours", "", new[] { "Fields", "Taiga" }, Tech(), EraList);

    static void WorldTests()
    {
        for (int seed = 1; seed <= 12; seed++)
        {
            var w = CareerMap.Make(seed * 977, CareerRules.SectorCount);
            int n = w.Sites.Length;
            Check(n == CareerRules.SectorCount && w.Sites.All(p => p.X is > 0 and < 1 && p.Y is > 0 and < 1), "a world map has its regions' places on it");
            Check(Enumerable.Range(0, n).All(i => w.Borders[i].All(b => b != i && w.Borders[b].Contains(i))), "borders go both ways");
            Check(CareerMap.Hops(w.Borders, w.Home, _ => true).All(h => h >= 0), "every region can be reached");
            Check(w.Ours[w.Home] && !w.Ours[w.Capital] && w.Sites.All(p => p.X >= w.Sites[w.Home].X && p.X <= w.Sites[w.Capital].X),
                "our home is furthest west and the enemy capital furthest east");
            Check(CareerMap.Hops(w.Borders, w.Home, i => w.Ours[i]).Count(h => h >= 0) == w.Ours.Count(o => o)
                && CareerMap.Hops(w.Borders, w.Capital, i => !w.Ours[i]).Count(h => h >= 0) == w.Ours.Count(o => !o), "each side's land is one piece");
            var regions = CareerMap.Regions(w.Seed, w.Sites);
            Check(Enumerable.Range(0, n).All(i => regions.Contains((byte)i)) && regions.All(r => r < n || r >= CareerMap.Island),
                "the picture has every region and nothing else but sea and islands");
            if (seed == 1)
            {
                var again = CareerMap.Make(977, CareerRules.SectorCount);
                Check(again.Seed == w.Seed && again.Ours.SequenceEqual(w.Ours) && again.Borders.Zip(w.Borders).All(z => z.First.SequenceEqual(z.Second)),
                    "the same seed makes the same map");
                Check(CareerMap.Picture(w.Seed, regions, w.Ours, Us.Colour(), Them.Colour(), 0, 1).Length == CareerMap.Width * CareerMap.Height * 4,
                    "the picture has a colour for every pixel");
            }
        }
        for (int pattern = 0; pattern < CareerBanner.FlagPatterns.Length; pattern++)
        {
            var c = new CareerBanner { Name = "F", Flag = pattern, Colours = new[] { 3, 7, 11 } };
            var seen = Enumerable.Range(0, 30).SelectMany(x => Enumerable.Range(0, 20).Select(y => c.ColourAt(x / 30f, y / 20f))).Distinct().OrderBy(i => i);
            Check(seen.SequenceEqual(new[] { 3, 7, 11 }), $"the {CareerBanner.FlagPatterns[pattern]} flag shows all three of its colours");
        }
        var made = CareerBanner.Random(new Random(3), 4);
        Check(made.Valid && made.MapColour == 4 && made.Colours.Distinct().Count() == 3, "a random country is a valid one");
        Check(!new CareerBanner { Name = " ", Colours = new[] { 0, 1, 2 } }.Valid && !new CareerBanner { Name = "A", Colours = new[] { 0, 1, 99 } }.Valid,
            "a country needs a name and palette colours");
    }

    internal static void Run()
    {
        var tech = Tech();
        Check(tech.Steps[CareerTech.Engine].Length == 3 && tech.Steps[CareerTech.Drivetrain][1] == D(1939, 9, 2) && tech.CannonCalibres[2] == 75,
            "each line steps through its technology's dates; armour materials aren't researched");
        Check(tech.StepAt(CareerTech.Engine, D(1919)) == 1 && tech.StepAt(CareerTech.Cannon, D(1915)) == -1,
            "a date gets a line's last step on or before it");

        var design = DesignFacts.Read("""
            {"header":{"name":"T","mass":15000.5,"cost":12000,"creationDate":"1940.05.01",},
             "blueprints":[{"type":"crewSeat","blueprint":{"occupied":true}},{"type":"crewSeat","blueprint":{"occupied":false}},
               {"type":"crewSeat","blueprint":{}},{"type":"cannon","blueprint":{"caliber":37}},{"type":"cannon","blueprint":{"caliber":7.92}}],
             "objects":[{"guid":"a"},{"guid":"b","turretRing":1}]}
            """);
        Check(design != null && design.Date == D(1940, 5, 1) && design.Crew == 2 && design.MainGun == 37 && design.Turret
            && design.Cost == 12000 && Math.Abs(design.Mass - 15000.5f) < 0.01f,
            "a blueprint gives its date, mass, cost, occupied seats, guns and turret ring");
        Check(DesignFacts.Read("{\"header\":{\"name\":\"Old\"}}") == null && DesignFacts.Read("not json") == null,
            "an undated or unreadable design can't be checked");

        var start = Career();
        Check(tech.Missing(design!, start.Research).Count == 5, "a 1940 armed, turreted design needs every line's later step");
        var walker = design! with { Calibres = Array.Empty<int>(), Turret = false };
        Check(tech.Missing(walker, start.Research).Count == 3, "without a gun or turret ring, the cannon and turret drive lines don't count");
        Check(tech.Missing(walker with { Date = D(1916, 6, 1) }, start.Research).Count == 0, "a design dated within the research passes");
        Check(tech.Buildable(start.Research) == D(1918, 11, 11), "the buildable date is the day before the first unresearched step");
        Check(tech.Buildable(CareerTech.Lines.ToDictionary(l => l, l => tech.Steps[l].Length - 1)) == DateTime.MaxValue,
            "with everything researched, any date can be built");

        string folder = Path.Combine(Path.GetTempPath(), "career-tech-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "A.json"), "{ \"type\": \"cannon\", \"date\": \"1943.01.01\", \"properties\": { \"calibre\": 100, }, }");
            File.WriteAllText(Path.Combine(folder, "B.json"), "{ \"type\": \"combustionEngine\", \"date\": \"1943.01.01\", \"properties\": { \"torqueCoefficient\": 0.85, } }");
            File.WriteAllText(Path.Combine(folder, "C.json"), "broken");
            var read = CareerTech.Read(folder);
            Check(read.Steps[CareerTech.Cannon].Length == 1 && read.CannonCalibres[0] == 100 && read.Steps[CareerTech.Engine].Length == 1,
                "the game's technology files are read with their trailing commas; a broken one is left out");
        }
        finally { Directory.Delete(folder, true); }

        WorldTests();
        Check(start.Sectors.Count == CareerRules.SectorCount && start.Sectors[1].Map == "Taiga" && start.Sectors[2].Map == "Fields"
            && start.Sectors.Select(x => x.Name).Distinct().Count() == start.Sectors.Count && start.Sectors[start.Home].Ours
            && start.Contracts.Count == CareerRules.Offers && start.Credits == CareerRules.StartingFunds[1] && start.Check() == null,
            "a new career has its world map's sectors, named and on the maps in turn, three offers and the difficulty's funds");
        var paid = Career();
        Check(CareerRules.Income(paid) == 2000, "with nothing in service, the company has only its retainer");
        paid.Service.Add(new ServiceDesign { Name = "A", Path = "a", Cost = 9000 });
        Check(CareerRules.Income(paid) == 2000 + 14000L * paid.Sectors.Count(x => x.Ours) / paid.Sectors.Count, "the army's orders follow the ground it holds");
        Check(CareerTech.Lines.All(l => start.Research[l] == 0), "research starts at the steps the start date has");
        Check(tech.Labels[CareerTech.Engine][1] == "Radial engines" && tech.Labels[CareerTech.Cannon][2] == "Guns to 75 mm" && tech.Labels[CareerTech.Engine][0] == "",
            "steps are named by what they bring");
        var early = CareerRules.New("early", 7, D(1914, 7, 28), 1, false, Firm, Us, Them, "Ours", "", new[] { "Fields" }, Tech(), EraList);
        Check(early.Start == D(1916) && CareerTech.Lines.All(l => early.Research[l] == 0),
            "a war dated before some line's first technology starts when every line has one");
        var again = CareerSave.FromJson(start.ToJson());
        Check(again != null && again.ToJson() == start.ToJson(), "a career saves and loads unchanged");
        var twin = Career();
        Check(twin.ToJson() == start.ToJson(), "the same seed gives the same week, so a reload can't reroll it");
        Check(start.Contracts.All(c => c.MinGun <= 20 && c.MaxMass is 15000 or 30000 or 45000 && c.Pay > 0 && c.WeeksLeft >= 4),
            "contracts ask for guns within our cannon research and the era's weight classes");

        var job = new CareerContract { MaxMass = 15000, MinSpeed = 40, MaxCost = 19500, MinGun = 20, MaxCrew = 3 };
        var light = new DesignFacts(D(1916), 14000, 15000, 3, new[] { 20 }, true);
        Check(job.Misses(light, 42).Count == 0, "a design within every limit passes");
        Check(job.Misses(light with { Mass = 16000 }, 42).Count == 1 && job.Misses(light, float.NaN).Count == 1
            && job.Misses(light with { Crew = 0 }, 42).Single() == "No crew", "each missed limit is listed; an unmeasured speed never passes");

        long funds = start.Credits;
        Check(CareerRules.StartResearch(start, tech, CareerTech.Engine) == null && start.Credits == funds - 5500 && start.Projects.Single().WeeksLeft == 1,
            "research is paid when it starts");
        Check(CareerRules.StartResearch(start, tech, CareerTech.Engine) != null, "one project a line at a time");
        start.Research[CareerTech.Drivetrain] = 1;
        Check(CareerRules.StartResearch(start, tech, CareerTech.Drivetrain) != null, "a finished line can't be researched further");
        start.Credits = 0;
        Check(CareerRules.StartResearch(start, tech, CareerTech.Cannon) != null && start.Credits == 0, "unaffordable research spends nothing");
        start.Credits = funds;

        int front = CareerRules.FrontLine(start).First();
        start.EnemyTarget = front;
        start.OurTarget = -1;
        Check(CareerRules.EndWeek(start, tech, EraList) != null, "the week can't end before its battles are fought");
        Check(Throws(() => CareerRules.Fought(start, weAttacked: true, weWon: true)), "a battle that isn't on can't be fought");
        long beforeBattle = start.Credits;
        CareerRules.Fought(start, weAttacked: false, weWon: true);
        Check(start.Defended && start.Sectors[front].Ours && start.Reputation == 3 && start.Credits == beforeBattle + 1500,
            "a held attack keeps the sector and pays the company a bonus");
        Check(Throws(() => CareerRules.Fought(start, weAttacked: false, weWon: false)), "a battle is fought once");
        long beforeIncome = start.Credits;
        var offered = start.Contracts.Select(c => c.WeeksLeft).ToList();
        Check(CareerRules.EndWeek(start, tech, EraList) == null && start.Week == 2 && start.Credits == beforeIncome + CareerRules.Income(start),
            "the week pays its income");
        Check(start.Research[CareerTech.Engine] == 1 && start.Projects.Count == 0, "research finishes after its weeks");
        Check(start.Contracts.Count == CareerRules.Offers && !start.Defended && !start.Attacked, "offers are refilled and the week's battles reset");

        var weeks = Career(difficulty: 2);
        for (int week = 0; week < 8; week++)
        {
            Check(weeks.EnemyTarget >= 0 && CareerRules.FrontLine(weeks).Contains(weeks.EnemyTarget)
                && (weeks.OurTarget == -1 || CareerRules.FrontLine(weeks, ours: false).Contains(weeks.OurTarget)),
                "each week's battles are on the front, and on hard the enemy attacks every week");
            foreach (bool weAttack in new[] { false, true })
                if (CareerRules.Due(weeks, weAttack)) CareerRules.Fought(weeks, weAttack, weWon: true);
            if (weeks.Outcome.Length > 0 || CareerRules.EndWeek(weeks, tech, EraList) != null) break;
        }
        Check(weeks.Week > 2, "weeks go on once their battles are fought");

        var war = Career();
        for (int turns = 0; war.Outcome.Length == 0 && turns < war.Sectors.Count; turns++)
        {
            war.OurTarget = CareerRules.FrontLine(war, ours: false).First();
            war.Attacked = false;
            CareerRules.Fought(war, weAttacked: true, weWon: true);
            Check(!CareerRules.Due(war, weAttack: true), "one attack a week");
        }
        Check(war.Outcome == "won" && war.Sectors[war.EnemyCapital].Ours, "taking the enemy capital wins the war");
        var defeat = Career();
        for (int turns = 0; defeat.Outcome.Length == 0 && turns < defeat.Sectors.Count; turns++)
        {
            defeat.EnemyTarget = CareerRules.FrontLine(defeat).OrderBy(i => i == defeat.Home).First();
            defeat.Defended = false;
            CareerRules.Fought(defeat, weAttacked: false, weWon: false);
            Check(defeat.Check() == null, "a lost sector leaves a sound save");
        }
        Check(defeat.Outcome == "lost" && !defeat.Sectors[defeat.Home].Ours, "losing the capital loses the war");

        var rng = new Random(5);
        int wins = 0;
        for (int i = 0; i < 100; i++)
        {
            var r = CareerRules.AutoResolve(new[] { 30000, 30000, 30000 }, new[] { 3000, 3000, 3000 }, rng);
            if (r.AttackerWon) wins++;
            var loserLosses = r.AttackerWon ? r.DefenderLosses : r.AttackerLosses;
            var winnerLosses = r.AttackerWon ? r.AttackerLosses : r.DefenderLosses;
            Check(loserLosses is >= 1 and <= 3 && winnerLosses is >= 0 and <= 1, "the loser loses at least one tank, the winner at most two fifths");
        }
        Check(wins >= 95, "a much stronger attacker nearly always wins");

        var pace = Career();
        var first = CareerRules.EnemyDate(pace, tech);
        pace.Week = 9;
        Check(first == D(1916) && CareerRules.EnemyDate(pace, tech) == tech.AllDates[Array.IndexOf(tech.AllDates, D(1916)) + 2],
            "the enemy's technology moves a step every four weeks on normal");

        var damaged = Career();
        damaged.Sectors[damaged.Home].Ours = false;
        Check(CareerSave.FromJson(damaged.ToJson()) == null, "a save that has lost its home but not the war is refused");
        var oneWay = Career();
        oneWay.Sectors[0].Borders.Add(Enumerable.Range(1, oneWay.Sectors.Count - 1).First(i => !oneWay.Sectors[0].Borders.Contains(i)));
        Check(CareerSave.FromJson(oneWay.ToJson()) == null, "a save with a border going one way only is refused");
        var noName = Career();
        noName.Country = new CareerBanner();
        Check(CareerSave.FromJson(noName.ToJson()) == null, "a save without its country is refused");
        noName = Career();
        noName.Company = new CareerBanner();
        Check(CareerSave.FromJson(noName.ToJson()) == null, "a save without its company is refused");
        Check(CareerSave.FromJson(start.ToJson().Replace("\"Outcome\": \"\"", "\"Outcome\": \"maybe\"")) == null, "an unknown outcome is refused");

        var broke = Career(ironman: true);
        broke.EnemyTarget = broke.OurTarget = -1;
        broke.Credits = -1_000_000;
        Check(CareerRules.EndWeek(broke, tech, EraList) == null && broke.Outcome == "lost", "an ironman career in debt with nothing in service is lost");
        var casual = Career();
        casual.EnemyTarget = casual.OurTarget = -1;
        casual.Credits = -1_000_000;
        Check(CareerRules.EndWeek(casual, tech, EraList) == null && casual.Outcome == "", "a casual career keeps going in debt");

        Console.WriteLine("CAREER_RULES_TESTS_OK");
    }

    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    static bool Throws(Action act)
    {
        try { act(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
