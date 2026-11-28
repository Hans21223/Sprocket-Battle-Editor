using UnityEngine;

namespace SprocketBattles;

/// Career mode in the game: the career save (My Games\Sprocket\CareerSave.json, and casual save slots beside it), its
/// research from the game's own technology files, our designs in service and the enemy's, and the week's battles,
/// auto-resolved for now. The rules themselves are in CareerRules.cs.
internal static class Career
{
    internal static CareerSave? Current { get; private set; }
    internal static string Report { get; private set; } = "";
    static bool loaded;
    static CareerTech? tech;
    internal static CareerTech Tech => tech ??= CareerTech.Read(Path.Combine(Application.streamingAssetsPath, "Technology"));

    static string SavePath => Path.Combine(Files.Root, "CareerSave.json");
    internal static string SlotPath(int slot) => Path.Combine(Files.Root, $"CareerSave-{slot}.json");

    /// The career in progress, read once from its save.
    internal static CareerSave? Load()
    {
        if (loaded) return Current;
        loaded = true;
        Current = Read(SavePath);
        return Current;
    }

    static CareerSave? Read(string path)
    {
        try { return File.Exists(path) ? CareerSave.FromJson(File.ReadAllText(path)) : null; }
        catch (Exception ex) { Trace.Write($"career: couldn't read {path}: {ex.Message}"); return null; }
    }

    static bool Save(CareerSave s, string? path = null)
    {
        try { SavedFiles.Write(path ?? SavePath, s.ToJson()); return true; }
        catch (Exception ex) { Trace.Write($"career: couldn't save: {ex.Message}"); Report = "Couldn't save the career: " + ex.Message; return false; }
    }

    /// A new career on the installed maps (in an order of its own), with our cheapest researched designs in service.
    /// A save there already that couldn't be read (an older format) is set aside first, not overwritten.
    internal static bool Start(string faction, string enemyFaction, int difficulty, bool ironman, Eras.Era era, IReadOnlyList<string> maps,
        CareerBanner company, CareerBanner country)
    {
        if (Load() == null && File.Exists(SavePath) && !SetAside("unreadable")) return false;
        int seed = Environment.TickCount & int.MaxValue;
        var shuffle = new System.Random(seed);
        var order = maps.OrderBy(_ => shuffle.Next()).ToList();
        // The enemy country is made up, in the first of a few strong colours that isn't ours.
        var enemy = CareerBanner.Random(shuffle, new[] { 2, 9, 4, 6 }.First(c => c != country.MapColour));
        var s = CareerRules.New(Guid.NewGuid().ToString("N"), seed, era.Start, difficulty, ironman, company, country, enemy, faction, enemyFaction, order, Tech, Files.EraList());
        s.Service.AddRange(StartingService(s));
        if (!Save(s)) return false;
        Current = s; loaded = true;
        Report = s.Service.Count > 0 ? $"{country.Name}'s army already fields {string.Join(", ", s.Service.Select(d => d.Name))}."
            : "None of your designs is researched far enough for service yet: deliver a contract first.";
        Trace.Write($"career: new {(ironman ? "ironman" : "casual")} career {s.Id}, {company.Name} in {country.Name} against {enemy.Name}, faction '{faction}', enemy '{(enemyFaction.Length > 0 ? enemyFaction : "base game")}', {era.Name}, difficulty {difficulty}, maps {string.Join(", ", s.Sectors.Select(x => x.Map))}");
        return true;
    }

    /// Saves the career after a change made outside the rules (the company renamed or a new badge).
    internal static void Changed() { if (Current is { } s) Save(s); }

    static readonly Dictionary<string, (long Stamp, DesignFacts? Facts)> facts = new(StringComparer.OrdinalIgnoreCase);

    /// A design's facts from its blueprint, read again when the file changes.
    internal static DesignFacts? Facts(string path)
    {
        string file = Files.Absolute(path);
        try
        {
            long stamp = File.GetLastWriteTimeUtc(file).Ticks;
            if (facts.TryGetValue(file, out var known) && known.Stamp == stamp) return known.Facts;
            var read = DesignFacts.Read(File.ReadAllText(file));
            facts[file] = (stamp, read);
            return read;
        }
        catch (Exception) { return null; }
    }

    /// Designs of a faction ("" for the game's own tanks, never its AT guns or targets), not autosaves or broken ones.
    static IEnumerable<(string Path, string Name, DesignFacts Facts)> Designs(string faction) => Files.Designs()
        .Where(d => faction.Length == 0
            ? d.Path.StartsWith("game:", StringComparison.OrdinalIgnoreCase) && !Files.IsATGun(d.Path) && !d.Name.Contains("Target")
            : !d.Path.StartsWith("game:", StringComparison.OrdinalIgnoreCase) && Files.FactionOf(d.Path).Equals(faction, StringComparison.OrdinalIgnoreCase)
                && !d.Name.StartsWith("Autosave"))
        .Where(d => Files.BrokenOf(d.Path) == null)
        .Select(d => (d.Path, d.Name, Facts: Facts(d.Path)!)).Where(d => d.Facts != null && d.Facts.Cost > 0);

    /// Up to three of our cheapest designs the start's research allows, or the game's if we have none.
    static IEnumerable<ServiceDesign> StartingService(CareerSave s)
    {
        var allowed = Designs(s.Faction).Where(d => Tech.Missing(d.Facts, s.Research).Count == 0).ToList();
        if (allowed.Count == 0) allowed = Designs("").Where(d => Tech.Missing(d.Facts, s.Research).Count == 0).ToList();
        foreach (var d in allowed.OrderBy(d => d.Facts.Cost).Take(3))
        {
            string fingerprint;
            try { fingerprint = GauntletLedger.DesignFingerprint(File.ReadAllText(Files.Absolute(d.Path))); } catch (Exception) { continue; }
            yield return new ServiceDesign { Name = d.Name, Path = d.Path, Fingerprint = fingerprint, Cost = d.Facts.Cost };
        }
    }

    /// The enemy's designs its technology date allows.
    internal static List<(string Path, string Name, DesignFacts Facts)> EnemyDesigns(CareerSave s)
    {
        var date = CareerRules.EnemyDate(s, Tech);
        return Designs(s.EnemyFaction).Where(d => d.Facts.Date <= date).ToList();
    }

    /// One of this week's battles decided by the numbers, our army's attack or its defence: each side's tanks drawn from
    /// what it fields (ours: our company's designs in service). Returns what happened.
    static string AutoResolve(CareerSave s, bool weAttack)
    {
        var rng = CareerRules.BattleRng(s, weAttack);
        var (ours, theirs) = CareerRules.Forces(s);
        var enemy = EnemyDesigns(s);
        string where = s.Sectors[weAttack ? s.OurTarget : s.EnemyTarget].Name;
        string end() => s.Outcome == "won" ? " The enemy capital is taken: the war is won!" : s.Outcome == "lost" ? " Our capital has fallen: the war is lost." : "";
        // A side with nothing to field doesn't fight, so the week can always end.
        if (s.Service.Count == 0 || enemy.Count == 0)
        {
            CareerRules.Fought(s, weAttack, weWon: enemy.Count == 0);
            return (enemy.Count == 0 ? weAttack ? $"{where} taken unopposed: the enemy has no designs for its technology date."
                    : "The enemy had nothing to attack with." : $"{where} {(weAttack ? "wasn't taken" : "fell")}: the army has none of your designs.") + end();
        }
        var ourTanks = Enumerable.Range(0, ours).Select(_ => s.Service[rng.Next(s.Service.Count)]).ToList();
        var theirTanks = Enumerable.Range(0, theirs).Select(_ => enemy[rng.Next(enemy.Count)]).ToList();
        var (attackerWon, attackerLosses, defenderLosses) = weAttack
            ? CareerRules.AutoResolve(ourTanks.Select(t => t.Cost).ToList(), theirTanks.Select(t => t.Facts.Cost).ToList(), rng)
            : CareerRules.AutoResolve(theirTanks.Select(t => t.Facts.Cost).ToList(), ourTanks.Select(t => t.Cost).ToList(), rng);
        bool weWon = weAttack == attackerWon;
        int lost = weAttack ? attackerLosses : defenderLosses, killed = weAttack ? defenderLosses : attackerLosses;
        CareerRules.Fought(s, weAttack, weWon);
        return $"{(weAttack ? "Our attack on" : "The defence of")} {where} was {(weWon ? "won" : "lost")}: {lost} of {ourTanks.Count} of your tanks lost, "
            + $"{killed} of their {theirTanks.Count} destroyed." + end();
    }

    /// A battle fought now instead of at the end of the week (later: played).
    internal static void Resolve(bool weAttack)
    {
        if (Current is not { } s || !CareerRules.Due(s, weAttack)) return;
        Report = AutoResolve(s, weAttack);
        Trace.Write("career: " + Report);
        Save(s);
    }

    /// The week's end: its battles not yet fought are decided, then the next week begins.
    internal static void EndWeek()
    {
        if (Current is not { } s) return;
        var news = new List<string>();
        foreach (bool weAttack in new[] { false, true })
            if (CareerRules.Due(s, weAttack)) news.Add(AutoResolve(s, weAttack));
        int researching = s.Projects.Count;
        if (s.Outcome.Length == 0)
        {
            if (CareerRules.EndWeek(s, Tech, Files.EraList()) is { } issue) news.Add(issue);
            else
            {
                int done = researching - s.Projects.Count;
                news.Add($"Week {s.Week} begins: income {CareerRules.Income(s):N0}" + (done > 0 ? $", {done} research finished." : ".")
                    + (s.Outcome == "lost" ? " Bankrupt with nothing in service: the career is over." : ""));
            }
        }
        Report = string.Join("\n", news);
        Trace.Write("career: " + Report.Replace('\n', ' '));
        Save(s);
    }

    internal static void Research(string line)
    {
        if (Current is not { } s) return;
        if (CareerRules.StartResearch(s, Tech, line) is { } issue) { Report = issue; return; }
        var p = s.Projects.Last();
        Report = $"{line}: researching the {Tech.Steps[line][p.Step]:yyyy} step, {p.WeeksLeft} week{(p.WeeksLeft == 1 ? "" : "s")}.";
        Save(s);
    }

    /// Casual careers only: copy the career to a slot, or continue from one.
    internal static void SaveSlot(int slot)
    {
        if (Current is not { Ironman: false } s) return;
        if (Save(s, SlotPath(slot))) Report = $"Saved to slot {slot} (week {s.Week}).";
    }

    internal static void LoadSlot(int slot)
    {
        if (Current is not { Ironman: false }) return;
        if (Read(SlotPath(slot)) is not { Ironman: false } s) { Report = $"Slot {slot} has no casual career saved."; return; }
        if (!Save(s)) return;
        Current = s;
        Report = $"Loaded slot {slot} (week {s.Week}).";
    }

    internal static CareerSave? Slot(int slot) => Read(SlotPath(slot));

    /// The career is set aside, not deleted: its save is renamed, so it can be recovered by hand.
    internal static void Abandon()
    {
        if (!SetAside("abandoned")) return;
        Trace.Write($"career: abandoned {Current?.Id}");
        Current = null; Report = "";
    }

    static bool SetAside(string why)
    {
        try { if (File.Exists(SavePath)) File.Move(SavePath, Path.Combine(Files.Root, $"CareerSave-{why}-{DateTime.Now:yyyyMMdd-HHmmss}.json")); return true; }
        catch (Exception ex) { Report = "Couldn't set the career aside: " + ex.Message; return false; }
    }
}
