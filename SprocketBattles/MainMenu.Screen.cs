using UnityEngine;

namespace SprocketBattles;

/// The Battle Editor's menu, over the game's main menu, drawn with the Ui kit: tabs for your battles, Quick battle,
/// Gauntlet and Career. Battles: the list on the left (search, New battle), the picked one on the right with its map,
/// what it is, its settings and what you can do with it. Quick battle and Gauntlet: their settings and Start.
internal static partial class MainMenu
{
    enum MenuTab { Battles, Quick, Gauntlet, Career }
    static MenuTab menuTab;
    static bool menuOpen;
    static string battleSearch = "", newName = "";

    static bool ScreenOpen => menuOpen;

    /// Kept for the callers that waited for the game's scenario screen to unload: the kit menu has no scene.
    internal static bool Unloading => false;

    /// Every frame (from the editor's screen pass): the menu, when it's open and Career isn't over it.
    internal static void Draw()
    {
        DesignerDraw();
        if (careerOpen) { CareerDraw(); return; }
        if (!menuOpen) return;
        var all = new Rect(0, 0, Ui.W, Ui.H);
        Ui.Fill(all, new Color(0.03f, 0.032f, 0.03f, 1), square: true, blocks: true); // the game's own menu stays hidden under it
        Ui.Block(all);
        // The map in question behind everything, as the game's Scenarios screen shows its picture.
        if (BackdropMap() is { } backdrop) Ui.Picture(all, MapPicture(backdrop), new Color(0.8f, 0.8f, 0.8f, 1), crop: true);
        Ui.BackButton(new Rect(40, 24, 62, 30), () => { if (importOpen) importOpen = false; else if (choosingMap) choosingMap = false; else Close(); },
            "Back (Esc)");
        Ui.Title(new Rect(40, 64, 440, 56), menuTab switch { MenuTab.Quick => "Quick battle", MenuTab.Gauntlet => "Gauntlet", MenuTab.Career => "Career", _ => choosingMap ? "New battle" : "Battle Editor" });
        // shortcut: Career is held back from 0.19.0 (unfinished); put "Career" back in the tabs (width 620) when it ships.
        Ui.Tabs(new Rect(520, 70, 465, 44), new[] { "Battles", "Quick battle", "Gauntlet" }, (int)menuTab, i =>
        {
            menuTab = (MenuTab)i; choosingMap = false; importOpen = false; deleteArmed = false; Ui.CancelTyping();
        });
        Ui.Button(new Rect(Ui.W - 40 - 210, 24, 210, 30), "Import a shared battle", () =>
        {
            importOpen = true; sharedZips = Sharing.Find(new[] { Files.Shared, Files.Downloads });
        }, Ui.Look.Quiet, tip: "A battle someone sent you as a .zip");
        Ui.Button(new Rect(Ui.W - 40 - 210 - 8 - 150, 24, 150, 30), "Import a map", () =>
        {
            // The game's own copy of the Map Framework's folder (the Mod Manager's copy only reaches it on a reinstall).
            string mapFramework = Path.Combine(BepInEx.Paths.PluginPath, "SprocketMaps");
            if (!Directory.Exists(mapFramework)) { Tell("Maps are imported by the Map Framework: install it first."); return; }
            OpenFolder(Path.Combine(mapFramework, "CustomMaps"));
            Tell("Put the map's files in this folder (OBJ, FBX, Unity package, ZIP, 7z or GMod .gma): it's imported within about 15 seconds.");
        }, Ui.Look.Quiet, tip: "Opens the folder the Map Framework imports maps from");
        if (Time.unscaledTime < noteUntil && note.Length > 0)
        {
            float width = Math.Min(Ui.W - 80, Ui.Width(note) + 48);
            Ui.Box(new Rect((Ui.W - width) / 2f, 24, width, 34), note);
        }
        var left = new Rect(40, 138, 440, Ui.H - 138 - 40);
        var right = new Rect(Ui.W - 40 - 400, 138, 400, Ui.H - 138 - 40);
        var bottom = new Rect(left.xMax + 40, Ui.H - 40 - 200, right.x - left.xMax - 80, 200);
        switch (menuTab)
        {
            case MenuTab.Quick: QuickPage(left, bottom, right); break;
            case MenuTab.Gauntlet: GauntletPage(left, bottom, right); break;
            case MenuTab.Career: CareerPage(left, bottom, right); break;
            default:
                if (choosingMap) MapPage(new Rect(40, 138, Ui.W - 80, Ui.H - 178));
                else BattlesPage(left, bottom, right);
                break;
        }
        if (importOpen) ImportDialog();
    }

    /// The map whose picture is behind the page.
    static string? BackdropMap()
    {
        var maps = MapList();
        return menuTab switch
        {
            MenuTab.Quick => quickMap >= 0 && quickMap < maps.Count ? maps[quickMap].Map : null,
            MenuTab.Gauntlet => gauntletMap >= 0 && gauntletMap < maps.Count ? maps[gauntletMap].Map : null,
            MenuTab.Battles when !choosingMap && picked >= 0 && picked < battles.Count => battles[picked].Battle.Map,
            _ => null,
        };
    }

    /// A black see-through column over the picture, as the game's own panels are.
    static Rect Column(Rect a) { Ui.Panel(a); return a.Inset(Ui.Pad + 2); }

    // ---------- your battles ----------

    static void BattlesPage(Rect left, Rect bottom, Rect right)
    {
        var list = Column(left);
        var top = list.TakeTop(Ui.Row + 4);
        Ui.Button(top.TakeLeft(140), "New battle", () => { choosingMap = true; maps = null; newName = ""; }, Ui.Look.Primary,
            tip: "Pick a map, then place tanks, a mission and a cinematic");
        Ui.TextBox(top, "battle search", battleSearch, v => battleSearch = v, "Search battles");
        list.TakeTop(4);
        var shown = battles.Select((b, i) => (b.Path, b.Battle, Index: i))
            .Where(b => battleSearch.Length == 0 || b.Battle.Name.Contains(battleSearch, StringComparison.OrdinalIgnoreCase)
                || b.Battle.Map.Contains(battleSearch, StringComparison.OrdinalIgnoreCase)).ToList();
        if (battles.Count == 0) Ui.Label(list.TakeTop(60), "No battles yet. New battle picks a map; then you place the tanks.", Ui.Body, Ui.Dim, wrap: true);
        else if (shown.Count == 0) Ui.Label(list.TakeTop(40), "None match the search.", Ui.Body, Ui.Dim);
        Ui.Fill(new Rect(list.x - 6, list.y, 1, list.height), new Color(1, 1, 1, 0.25f), square: true); // the game's list rule
        Ui.List(list, "menu battles", shown.Count, 36, (i, row) =>
        {
            var (_, b, index) = shown[i];
            string lineup = b.FreeForAll ? $"FFA {b.Units.Count}" : $"{b.Units.Count(u => u.Team == 0)} vs {b.Units.Count(u => u.Team == 1)}";
            Ui.Item(row, b.Name, lineup + (b.Locked ? " · locked" : ""), index == picked, () => { picked = index; deleteArmed = false; });
        });
        if (picked < 0 || picked >= battles.Count) return;
        var (path, battle) = battles[picked];
        BattleInfo(bottom, path, battle);
        BattleSettings(right, path, battle);
    }

    /// Along the bottom, over the picture: what the battle is, its objectives and fail conditions.
    static void BattleInfo(Rect area, string path, BattleFile b)
    {
        var r = Column(area);
        var head = r.TakeTop(34);
        Ui.Label(head, b.Name, Ui.Big, Ui.Ink, bold: true);
        Ui.Label(r.TakeTop(20), $"{b.Map} · saved {File.GetLastWriteTime(path):d MMM yyyy}" + (b.Locked ? " · shared locked: play only" : ""), Ui.Small, Ui.Dim);
        var columns = r.Columns(2, 24);
        var text = columns[0];
        Ui.Label(text, Summary(b), Ui.Body, Ui.Ink, wrap: true);
        var goals = columns[1];
        var rules = b.Mission?.Rules ?? new();
        var wins = b.Objective.Length > 0 ? BattleFile.Lines(b.Objective) : rules.Where(x => x.Then.Do == "victory").Select(x => Condition(x, b.Mission!)).ToArray();
        var losses = b.Failure.Length > 0 ? BattleFile.Lines(b.Failure) : rules.Where(x => x.Then.Do == "defeat").Select(x => Condition(x, b.Mission!)).ToArray();
        foreach (var win in (wins.Length > 0 ? wins : new[] { "Destroy every enemy tank" }).Take(3))
        {
            var line = goals.TakeTop(24, 2);
            Ui.Mark(line.TakeLeft(18), good: true);
            Ui.Label(line, win, Ui.Body, Ui.Ink);
        }
        foreach (var loss in (losses.Length > 0 ? losses : new[] { "Lose all vehicles" }).Take(2))
        {
            var line = goals.TakeTop(24, 2);
            Ui.Mark(line.TakeLeft(18), good: false);
            Ui.Label(line, loss, Ui.Body, Ui.Ink);
        }
    }

    /// The right column, as the game's Custom Battle screen keeps its settings: the battle's settings, its texts,
    /// what you can do with it, and Play at the bottom.
    static void BattleSettings(Rect area, string path, BattleFile b)
    {
        var r = Column(area);
        void Setting(string label, string id, string now, IReadOnlyList<string> all, Action<string> set)
        {
            var row = r.TakeTop(Ui.Row);
            Ui.Label(row.TakeLeft(110), label, Ui.Body, Ui.Ink);
            int at = Math.Max(0, all.ToList().IndexOf(now));
            Ui.Dropdown(row, id, all[at], all, at, i => { set(all[i]); Save(path, b); }, enabled: !b.Locked,
                tip: b.Locked ? "Set by this battle's maker" : null);
        }
        Ui.Caption(r.TakeTop(20), "Battle");
        if (!b.Locked)
        {
            var mode = r.TakeTop(Ui.Row);
            Ui.Label(mode.TakeLeft(110), "Mode", Ui.Body, Ui.Ink);
            Ui.Segments(mode, new[] { "Team battle", "Free for all" }, b.FreeForAll ? 1 : 0, i => { b.FreeForAll = i == 1; Save(path, b); });
        }
        Setting("Time of day", "time " + path, b.TimeOfDay, BattleTimeOfDay.Names, v => b.TimeOfDay = v);
        Setting("Clouds", "clouds " + path, b.Clouds, CloudNames, v => b.Clouds = v);
        Setting("Fog", "fog " + path, b.Fog, FogNames, v => b.Fog = v);
        if (b.FreeForAll && !b.Locked) SpawnSettings(ref r, "spawn " + path, b.FreeForAllSpawns ??= new FreeForAllSpawnSettings(), () => Save(path, b));
        if (!b.Locked)
        {
            r.TakeTop(4);
            Ui.Caption(r.TakeTop(20), "What it says");
            Ui.TextBox(r.TakeTop(Ui.Row), "rename " + path, b.Name, v => Rename(path, b, v), "Name", live: false,
                check: v => v.Trim().Length == 0 ? "A battle needs a name" : null, tip: "Rename it (Enter keeps it)");
            Ui.TextBox(r.TakeTop(Ui.Row), "describe " + path, b.Description, v => { b.Description = v.Trim(); Save(path, b); }, "Add a description",
                live: false, max: 400);
            Ui.TextBox(r.TakeTop(Ui.Row), "objective " + path, b.Objective, v => { b.Objective = v.Trim(); Save(path, b); },
                "Objectives (from its rules)", live: false, tip: "Several: separate them with ;", max: 400);
            Ui.TextBox(r.TakeTop(Ui.Row), "failure " + path, b.Failure, v => { b.Failure = v.Trim(); Save(path, b); },
                "Fails if (from its rules)", live: false, tip: "Several: separate them with ;", max: 400);
        }
        // Play at the bottom right, as the game's start; the rest above it.
        var play = r.TakeBottom(Ui.Row + 10);
        if (b.PickCapacity > 0)
        {
            var two = play.Columns(2, 8);
            Ui.Button(two[0], "Play its tanks", () => PlayAuthoredTanks(b), tip: "Play with the tanks it was made with");
            Ui.Button(two[1], "Choose & play", () => ChooseTanksAndPlay(b), Ui.Look.Primary, tip: "Pick your own tanks in the designer, within its limits");
        }
        else Ui.Button(play, "Play", () => Start(b, play: true), Ui.Look.Primary, tip: "Start the battle");
        var more = r.TakeBottom(Ui.Row, 8).Columns(3, 6);
        Ui.Button(more[0], "Edit", () => Start(b, play: false), enabled: !b.Locked, tip: b.Locked ? "Shared locked: it can be played, not edited" : "Open it in the editor");
        Ui.Button(more[1], "Duplicate", () => Duplicate(b), tip: "A copy to change");
        Ui.Button(more[2], deleteArmed ? "Sure?" : "Delete", () =>
        {
            if (!deleteArmed) { deleteArmed = true; return; }
            try { File.Delete(path); } catch (Exception ex) { Tell($"Couldn't delete it: {ex.Message}"); return; }
            deleteArmed = false;
            Open();
        }, Ui.Look.Danger, tip: deleteArmed ? "Click again to delete it for good" : "Delete this battle (asks once more)");
        var share = r.TakeBottom(Ui.Row, 6).Columns(2, 6);
        Ui.Button(share[0], "Share", () => Share(b, locked: false), tip: "One .zip with its designs and pictures, to send");
        Ui.Button(share[1], "Share locked", () => Share(b, locked: true), tip: "Others can play it but not edit it");
    }

    /// One paragraph on what a battle is: its sides, time, spawns, reserves, the player's choices, mission and film.
    static string Summary(BattleFile b)
    {
        var m = b.Mission;
        int blue = b.Units.Count(u => u.Team == 0), red = b.Units.Count(u => u.Team == 1), reserves = b.Units.Count(u => u.Reserve);
        var parts = new List<string>();
        if (b.Description.Length > 0) parts.Add(b.Description);
        parts.Add(b.FreeForAll ? $"Free for all: {b.Units.Count} tanks." : $"{blue} vs {red} tanks.");
        if (b.FreeForAll) parts.Add(SpawnDescription(b.FreeForAllSpawns ?? new FreeForAllSpawnSettings()));
        if (reserves > 0) parts.Add($"{reserves} in reserve.");
        if (b.Slots.Count > 0)
        {
            var l = b.Limits ?? new PickLimits();
            var limits = new List<string>();
            if (l.Budget > 0) limits.Add($"{l.Budget:N0} in all");
            if (l.MaxCost > 0) limits.Add($"{l.MaxCost:N0} a tank at most");
            if (l.Eras.Count > 0) limits.Add(PickLimits.Describe(l.Eras));
            parts.Add($"You bring up to {b.PickCapacity} of your own tanks{(limits.Count > 0 ? ": " + string.Join(", ", limits) : "")}.");
        }
        if (m != null && m.Rules.Count > 0) parts.Add($"{m.Rules.Count} mission rules.");
        if (m != null && m.Mines.Count > 0) parts.Add($"{m.Mines.Count} mines.");
        if (b.Cinema?.Cameras.Count > 0) parts.Add($"A {b.Cinema.Length:0} s cinematic.");
        return string.Join(" ", parts);
    }

    static Texture? MapPicture(string map)
    {
        var m = MapList().FirstOrDefault(x => x.Map == map);
        return Splash(map, string.IsNullOrEmpty(m.Splash) ? m.ScenarioSplash : m.Splash)?.texture;
    }

    /// New battle: its name, and the maps as cards.
    static void MapPage(Rect body)
    {
        var top = body.TakeTop(Ui.Row, 16);
        Ui.Caption(top.TakeLeft(160), "Its name");
        Ui.TextBox(top.TakeLeft(420), "new battle name", newName, v => newName = v, "Its name (or the map's)");
        Ui.Label(top, "Then pick its map", Ui.Body, Ui.Dim);
        var all = MapList();
        if (all.Count == 0) { Ui.Label(body.TakeTop(40), "Couldn't find the game's maps.", Ui.Body, Ui.Dim); return; }
        const float cardWidth = 340, cardHeight = 230;
        int columns = Math.Max(1, (int)((body.width + 16) / (cardWidth + 16)));
        Ui.List(body, "maps", (all.Count + columns - 1) / columns, cardHeight + 16, (row, line) =>
        {
            for (int c = 0; c < columns; c++)
            {
                int i = row * columns + c;
                if (i >= all.Count) break;
                var (map, _, _, spawns) = all[i];
                var card = new Rect(line.x + c * (cardWidth + 16), line.y, cardWidth, cardHeight);
                bool hot = card.Contains(Ui.Mouse);
                Ui.Fill(card, hot ? Ui.Hover : Ui.Raised, blocks: true);
                var shot = new Rect(card.x + 6, card.y + 6, card.width - 12, card.height - 52);
                Ui.Fill(shot, Ui.Field);
                Ui.Picture(shot, MapPicture(map), crop: true);
                Ui.Label(new Rect(card.x + 12, shot.yMax + 6, card.width - 24, 24), map, Ui.Body, Ui.Ink, bold: true);
                Ui.Label(new Rect(card.x + 12, shot.yMax + 6, card.width - 24, 24), spawns > 0 ? $"up to {spawns} a side" : "", Ui.Small, Ui.Dim, Ui.Right);
                Ui.Click(card, () => NewBattle(map));
            }
        });
    }

    static void NewBattle(string map) =>
        Start(new BattleFile { Name = string.IsNullOrWhiteSpace(newName) ? UniqueName($"{map} battle") : UniqueName(newName.Trim()), Map = map }, play: false);

    // ---------- import ----------

    static void ImportDialog()
    {
        Ui.Shade();
        var box = Ui.Panel(new Rect((Ui.W - 640) / 2f, (Ui.H - 440) / 2f, 640, 440));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(28);
        Ui.Close(head.TakeRight(28, 0), () => importOpen = false, "Close (Esc)");
        Ui.Label(head, "Import a shared battle", Ui.Heading, bold: true);
        Ui.Label(r.TakeTop(40), $"Battles from My Games\\Sprocket\\Battles\\Shared and Downloads. Their designs go into a faction of their own, {Sharing.Faction}.",
            Ui.Small, Ui.Dim, wrap: true);
        var folder = r.TakeBottom(Ui.Row);
        Ui.Button(folder.TakeLeft(220), "Open the Shared folder", () => OpenFolder(Files.Shared), Ui.Look.Quiet);
        if (sharedZips is not { Count: > 0 }) { Ui.Label(r.TakeTop(30), "None found yet: put the .zip in the Shared folder.", Ui.Body, Ui.Dim); return; }
        var zips = sharedZips;
        Ui.List(r, "shared zips", zips.Count, 34, (i, row) =>
            Ui.Item(row, Path.GetFileNameWithoutExtension(zips[i]).Replace(" (Sprocket battle)", ""), Path.GetDirectoryName(zips[i]) == Files.Shared ? "Shared" : "Downloads",
                false, () => Import(zips[i]), "Put it in your battles"));
    }

    // ---------- quick battle ----------

    // A battle with nothing to set up: so many random designs a side on a map (or any), started where the game spawns
    // them, and not saved.
    static bool quickFreeForAll;
    static readonly FreeForAllSpawnSettings quickSpawns = new();
    static int quickMap = -1, quickSize = 2, quickPlayerPool, quickEnemyPool;
    static string? quickPlayerFaction, quickEnemyFaction;
    static string quickTimeOfDay = BattleTimeOfDay.MapDefault;
    static readonly int[] QuickSizes = { 1, 2, 3, 4, 6, 8 };
    static readonly string[] QuickPools = { "yours", "the game's", "yours and the game's" };
    static readonly System.Random dice = new();

    /// The designs a quick battle picks from: yours (not autosaves), the game's tanks (not its AT guns or targets), or both.
    /// Never a broken one (Blueprints: tracks the game can't build, which crashed or stalled battles).
    static List<(string Path, string Name)> QuickDesigns(int team) => team == 0
        ? RandomDesigns(quickPlayerPool, QuickEra(), quickPlayerFaction)
        : RandomDesigns(quickEnemyPool, QuickEra(), quickEnemyFaction);

    static List<(string Path, string Name)> RandomDesigns(int pool, string? era, string? faction = null) => Files.Designs().Where(d =>
    {
        bool game = d.Path.StartsWith("game:", StringComparison.OrdinalIgnoreCase);
        if (game ? Files.IsATGun(d.Path) || d.Name.Contains("Target") : d.Name.StartsWith("Autosave")) return false;
        if (era != null && Files.EraOf(d.Path) != era) return false;
        return DesignPoolRules.Matches(pool, game, Files.FactionOf(d.Path), faction) && Files.BrokenOf(d.Path) == null;
    }).ToList();

    static int quickEra = -1; // the era quick battle tanks are picked from (-1: any)
    static string? QuickEra() => Files.EraList().ElementAtOrDefault(quickEra)?.Name;

    static void QuickPage(Rect left, Rect bottom, Rect right)
    {
        var maps = MapList();
        var form = Column(left);
        Ui.Caption(form.TakeTop(20), "Battle");
        var mode = form.TakeTop(Ui.Row);
        Ui.Label(mode.TakeLeft(130), "Mode", Ui.Body, Ui.Ink);
        Ui.Segments(mode, new[] { "Team battle", "Free for all" }, quickFreeForAll ? 1 : 0, i => { quickFreeForAll = i == 1; if (quickFreeForAll) quickSize = Math.Min(quickSize, 3); });
        Field(ref form, "Map", "quick map", quickMap < 0 || quickMap >= maps.Count ? "Any map" : maps[quickMap].Map,
            new[] { "Any map" }.Concat(maps.Select(m => m.Map)).ToList(), quickMap + 1, i => quickMap = i - 1);
        var sizes = (quickFreeForAll ? QuickSizes.Take(4) : QuickSizes).Select(n => quickFreeForAll ? $"{2 * n} tanks in all" : $"{n} a side").ToList();
        Field(ref form, quickFreeForAll ? "Tanks" : "Tanks a side", "quick size", sizes[Math.Min(quickSize, sizes.Count - 1)], sizes, quickSize, i => quickSize = i);
        Field(ref form, "Time of day", "quick time", quickTimeOfDay, BattleTimeOfDay.Names, BattleTimeOfDay.Names.ToList().IndexOf(quickTimeOfDay),
            i => quickTimeOfDay = BattleTimeOfDay.Names[i]);
        form.TakeTop(4);
        Ui.Caption(form.TakeTop(20), "Designs");
        PoolField(ref form, "Yours", "quick player pool", quickPlayerPool, quickPlayerFaction, (p, f) => { quickPlayerPool = p; quickPlayerFaction = f; });
        PoolField(ref form, "Enemy's", "quick enemy pool", quickEnemyPool, quickEnemyFaction, (p, f) => { quickEnemyPool = p; quickEnemyFaction = f; });
        var eras = Files.EraList().Select(e => e.Name).ToList();
        Field(ref form, "Era", "quick era", quickEra < 0 || quickEra >= eras.Count ? "Any era" : eras[quickEra], new[] { "Any era" }.Concat(eras).ToList(),
            quickEra + 1, i => quickEra = i - 1);
        SpawnSettings(ref form, "quick spawn", quickSpawns, () => { });
        Ui.Button(form.TakeBottom(Ui.Row + 10), "Start", QuickBattle, Ui.Look.Primary, tip: "Random designs, started where the game spawns them");
        bool chosen = quickMap >= 0 && quickMap < maps.Count;
        var info = Column(bottom);
        Ui.Label(info.TakeTop(34), "Quick battle", Ui.Big, Ui.Ink, bold: true);
        Ui.Label(info, (quickFreeForAll ? $"Free for all: {2 * QuickSizes[quickSize]} tanks, every one fights every other. " : $"Team battle: {QuickSizes[quickSize]} against {QuickSizes[quickSize]}. ") +
            $"Your designs: {QuickDesigns(0).Count} from {FactionSelectionLabel(quickPlayerPool, quickPlayerFaction)}. " +
            $"Enemy designs: {QuickDesigns(1).Count} from {FactionSelectionLabel(quickEnemyPool, quickEnemyFaction)}. " +
            $"On {(chosen ? maps[quickMap].Map : "a map picked at random")}; the map may take fewer tanks. " + SpawnDescription(quickSpawns) + " Nothing is saved.",
            Ui.Body, Ui.Ink, wrap: true);
    }

    static void QuickBattle()
    {
        var maps = MapList();
        if (maps.Count == 0) { Tell("No maps to fight on."); return; }
        var designs = new[] { QuickDesigns(0), QuickDesigns(1) };
        for (int team = 0; team < designs.Length; team++)
            if (designs[team].Count == 0)
            {
                Tell($"No usable {(team == 0 ? "player" : "enemy")} tanks match {(team == 0 ? FactionSelectionLabel(quickPlayerPool, quickPlayerFaction) : FactionSelectionLabel(quickEnemyPool, quickEnemyFaction))} and the era. Choose another faction or era.");
                return;
            }
        var map = quickMap >= 0 && quickMap < maps.Count ? maps[quickMap] : maps[dice.Next(maps.Count)];
        int enemyCapacity = EnemySpawnCapacity(map.Map);
        if (map.Spawns < 1 || enemyCapacity < 1) { Tell("This map has no known spawn positions for both teams. Choose another map."); return; }
        int size = Math.Min(QuickSizes[quickSize], Math.Min(map.Spawns, enemyCapacity));
        if (quickFreeForAll) size = Math.Min(size, 4);
        var b = new BattleFile
        {
            Name = quickFreeForAll ? "Quick free for all" : "Quick battle", Map = map.Map, FreeForAll = quickFreeForAll, TimeOfDay = quickTimeOfDay,
            FreeForAllSpawns = quickSpawns.Randomize ? new FreeForAllSpawnSettings
            { Randomize = quickSpawns.Randomize, MinSpacing = quickSpawns.MinSpacing, MaxSpacing = quickSpawns.MaxSpacing } : null,
        };
        for (int team = 0; team < 2; team++)
            for (int i = 0; i < size; i++)
                b.Units.Add(new BattleUnit { Id = b.NewId(), Team = team, Blueprint = designs[team][dice.Next(designs[team].Count)].Path, AtSpawn = true });
        Trace.Write($"menu: quick battle on {map.Map}, time of day={quickTimeOfDay}, player faction={FactionSelectionLabel(quickPlayerPool, quickPlayerFaction)}, enemy faction={FactionSelectionLabel(quickEnemyPool, quickEnemyFaction)}, era={QuickEra() ?? "any"}: {string.Join(", ", b.Units.Select(u => $"{u.Id} {System.IO.Path.GetFileNameWithoutExtension(u.Blueprint)}"))}");
        Start(b, play: true);
    }

    // ---------- gauntlet ----------

    static int gauntletMap = -1, gauntletBudget = 100000, gauntletRounds = 10, gauntletPool = 1;
    static string? gauntletEnemyFaction;
    static string gauntletTimeOfDay = BattleTimeOfDay.MapDefault;
    static readonly FreeForAllSpawnSettings gauntletSpawns = new() { Randomize = false, MinSpacing = 80, MaxSpacing = 200 };

    static void GauntletPage(Rect left, Rect bottom, Rect right)
    {
        var maps = MapList();
        bool hasSave = Gauntlet.TryGetSavedRun(out var save);
        var form = Column(left);
        if (hasSave && save != null)
        {
            Ui.Caption(form.TakeTop(20), "Your run");
            Ui.Button(form.TakeTop(Ui.Row + 8), $"Resume · round {save.Round} of {save.Settings.Rounds}", Gauntlet.Resume, Ui.Look.Primary,
                tip: $"{save.Credits:N0} funds, {save.Settings.TimeOfDay}");
            form.TakeTop(6);
        }
        Ui.Caption(form.TakeTop(20), hasSave ? "A new run" : "The run");
        Field(ref form, "Map", "gauntlet map", gauntletMap < 0 || gauntletMap >= maps.Count ? "Random map" : maps[gauntletMap].Map,
            new[] { "Random map" }.Concat(maps.Select(m => m.Map)).ToList(), gauntletMap + 1, i => gauntletMap = i - 1);
        Field(ref form, "Time of day", "gauntlet time", gauntletTimeOfDay, BattleTimeOfDay.Names, BattleTimeOfDay.Names.ToList().IndexOf(gauntletTimeOfDay),
            i => gauntletTimeOfDay = BattleTimeOfDay.Names[i]);
        var funds = form.TakeTop(Ui.Row);
        Ui.Label(funds.TakeLeft(130), "Starting funds", Ui.Body, Ui.Ink);
        Ui.NumberBox(funds, "gauntlet funds", gauntletBudget, v => gauntletBudget = (int)v, 1000, 10000000, "N0");
        var rounds = form.TakeTop(Ui.Row);
        Ui.Label(rounds.TakeLeft(130), "Rounds", Ui.Body, Ui.Ink);
        Ui.NumberBox(rounds, "gauntlet rounds", gauntletRounds, v => gauntletRounds = (int)v, 2, 30);
        PoolField(ref form, "Enemy designs", "gauntlet pool", gauntletPool, gauntletEnemyFaction, (p, f) => { gauntletPool = p; gauntletEnemyFaction = f; });
        SpawnSettings(ref form, "gauntlet spawn", gauntletSpawns, () => { });
        Ui.Button(form.TakeBottom(Ui.Row + 10), hasSave ? "Start a new run" : "Choose tank & start", StartGauntlet, hasSave ? Ui.Look.Normal : Ui.Look.Primary,
            tip: hasSave ? "Your saved run is replaced" : null);
        var info = Column(bottom);
        Ui.Label(info.TakeTop(34), "Gauntlet", Ui.Big, Ui.Ink, bold: true);
        Ui.Label(info, $"One tank through {gauntletRounds} rounds of enemies that move up the eras, starting with {gauntletBudget:N0} funds. Enemy designs: " +
            $"{RandomDesigns(gauntletPool, null, gauntletEnemyFaction).Count} from {FactionSelectionLabel(gauntletPool, gauntletEnemyFaction)}. " +
            "Repair and refit between rounds; pay era fees to move your tank up the eras." + (gauntletSpawns.Randomize ? " " + SpawnDescription(gauntletSpawns) : ""),
            Ui.Body, Ui.Ink, wrap: true);
    }

    /// The Career tab: a new career's setup (the company, its country, the war), or the career in progress to continue.
    /// Career mode itself opens only from here.
    static void CareerPage(Rect left, Rect bottom, Rect right)
    {
        var s = Career.Load();
        if (s == null) { CareerSetup(new Rect(left.x, left.y, Ui.W - 80, left.height)); return; }
        var r = Column(left);
        Ui.Label(r.TakeTop(64), s.Company.Name, Ui.Big, Ui.Ink, bold: true, wrap: true); // a long name takes two lines
        var flag = r.TakeTop(110);
        Ui.Picture(flag.TakeLeft(165), FlagTexture(s.Company), crop: true);
        Ui.Label(flag.TakeTop(44), $"Designs for {s.Country.Name}", Ui.Body, Ui.Dim, wrap: true);
        Ui.Label(flag, $"At war with {s.Enemy.Name}", Ui.Body, Ui.Dim, wrap: true);
        r.TakeTop(6);
        int held = s.Sectors.Count(x => x.Ours);
        foreach (var (label, value) in new[] { ("Week", $"{s.Week} · {s.Today:d MMM yyyy}"), ("Funds", s.Credits.ToString("N0")),
            ("Reputation", s.Reputation.ToString()), ("Sectors", $"{held} of {s.Sectors.Count}"), ("In service", $"{s.Service.Count} designs") })
        {
            var row = r.TakeTop(30, 2);
            Ui.Fill(new Rect(row.x, row.yMax - 1, row.width, 1), Ui.Edge, square: true);
            Ui.Label(row, label, Ui.Body, Ui.Dim);
            Ui.Label(row, value, Ui.Body, Ui.Ink, Ui.Right, bold: true);
        }
        Ui.Button(r.TakeBottom(Ui.Row + 10), s.Outcome.Length > 0 ? "See the end of the war" : "Continue career", OpenCareer, Ui.Look.Primary);
        bool armed = Time.unscaledTime - careerAbandonArmed < 5;
        Ui.Button(r.TakeBottom(Ui.Row, 8), armed ? "Click again to abandon" : "Abandon and start again", () =>
        {
            if (armed) { Career.Abandon(); careerAbandonArmed = -10; careerTab = 1; careerCache.Clear(); }
            else careerAbandonArmed = Time.unscaledTime;
        }, Ui.Look.Danger, tip: "The save is renamed, never deleted");
        var info = Column(bottom);
        Ui.Label(info.TakeTop(34), s.Outcome == "won" ? "The war is won" : s.Outcome == "lost" ? "The war is lost" : "The war goes on", Ui.Big, Ui.Ink, bold: true);
        Ui.Label(info, Career.Report.Length > 0 ? Career.Report : "Your company designs tanks for its country's army. Continue to see the map, research and contracts.",
            Ui.Body, Ui.Ink, wrap: true);
    }

    static void StartGauntlet()
    {
        var maps = MapList();
        if (maps.Count == 0) { Tell("No maps are available for Gauntlet."); return; }
        if (RandomDesigns(gauntletPool, null, gauntletEnemyFaction).Count == 0)
        { Tell($"No usable enemy tanks match {FactionSelectionLabel(gauntletPool, gauntletEnemyFaction)}. Choose another enemy faction."); return; }
        var map = gauntletMap >= 0 && gauntletMap < maps.Count ? maps[gauntletMap] : maps[dice.Next(maps.Count)];
        Trace.Write($"menu: Gauntlet on {map.Map}, time of day={gauntletTimeOfDay}, enemy faction={FactionSelectionLabel(gauntletPool, gauntletEnemyFaction)}");
        Gauntlet.Start(new GauntletSettings
        {
            Budget = gauntletBudget, Rounds = gauntletRounds, Map = map.Map, Pool = QuickPools[gauntletPool], EnemyFaction = gauntletEnemyFaction, TimeOfDay = gauntletTimeOfDay,
            Spawns = gauntletSpawns.Randomize ? new FreeForAllSpawnSettings { Randomize = true, MinSpacing = gauntletSpawns.MinSpacing, MaxSpacing = gauntletSpawns.MaxSpacing } : null
        });
    }

    // ---------- form fields ----------

    static void Field(ref Rect form, string label, string id, string now, IReadOnlyList<string> all, int picked, Action<int> pick)
    {
        var row = form.TakeTop(Ui.Row);
        Ui.Label(row.TakeLeft(130), label, Ui.Body, Ui.Ink);
        Ui.Dropdown(row, id, now, all, picked, pick);
    }

    /// Which designs: all yours, the game's, everything, or one of your factions.
    static void PoolField(ref Rect form, string label, string id, int pool, string? faction, Action<int, string?> set)
    {
        var choices = new List<(int Pool, string? Faction)> { (0, null), (1, null), (2, null) };
        choices.AddRange(UserFactions().Select(f => (0, (string?)f)));
        int now = choices.FindIndex(c => c.Pool == pool && string.Equals(c.Faction, faction, StringComparison.OrdinalIgnoreCase));
        Field(ref form, label, id, FactionSelectionLabel(pool, faction), choices.Select(c => FactionSelectionLabel(c.Pool, c.Faction)).ToList(), now,
            i => set(choices[i].Pool, choices[i].Faction));
    }

    static string FactionSelectionLabel(int pool, string? faction) => !string.IsNullOrEmpty(faction)
        ? (new[] { "All your factions", "Base game", "All factions" }.Contains(faction, StringComparer.OrdinalIgnoreCase)
            ? faction + " (your faction)" : faction) : pool switch
    {
        0 => "All your factions",
        1 => "Base game",
        2 => "All factions",
        _ => "Unknown faction selection",
    };

    static IEnumerable<string> UserFactions() => Files.Designs()
        .Where(d => !d.Path.StartsWith("game:", StringComparison.OrdinalIgnoreCase))
        .Select(d => Files.FactionOf(d.Path))
        .Where(f => !string.IsNullOrWhiteSpace(f))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

    static string SpawnDescription(FreeForAllSpawnSettings settings) => settings.Randomize
        ? $"Tanks start at random points, {settings.MinSpacing:0}-{settings.MaxSpacing:0} m from their nearest opponent."
        : "Tanks use the battle's placement or the map's own spawn points.";

    /// Random spawn points on or off, and how far apart.
    static void SpawnSettings(ref Rect form, string id, FreeForAllSpawnSettings settings, Action changed)
    {
        Ui.Check(form.TakeTop(28), settings.Randomize, "Random spawn points", () => { settings.Randomize = !settings.Randomize; changed(); },
            "Tanks start at random points instead of the spawn points");
        if (!settings.Randomize) return;
        var spacing = form.TakeTop(Ui.Row);
        Ui.Label(spacing.TakeLeft(130), "Spacing (m)", Ui.Body, Ui.Dim);
        var both = spacing.Columns(2, 8);
        Ui.NumberBox(both[0], id + " minimum", settings.MinSpacing, v => { settings.MinSpacing = v; if (settings.MaxSpacing < v) settings.MaxSpacing = v; changed(); },
            16, 2000, "0", "Nearest opponent at least", " m");
        Ui.NumberBox(both[1], id + " maximum", settings.MaxSpacing, v => { settings.MaxSpacing = v; if (settings.MinSpacing > v) settings.MinSpacing = v; changed(); },
            16, 2000, "0", "Nearest opponent at most", " m");
    }

    // ---------- settings ----------

    // The Custom Battle screen's weather presets (MapConfigurator's), by name.
    static readonly string[] CloudNames = { "Clear", "Cloudy", "High Clouds", "Overcast" };
    static readonly string[] FogNames = BattleFog.Names.ToArray();

    static void Save(string path, BattleFile b)
    {
        try { File.WriteAllText(path, b.ToJson()); }
        catch (Exception ex) { Tell($"Couldn't save it: {ex.Message}"); }
    }
}
