using UnityEngine;
using UnityEngine.InputSystem;

namespace SprocketBattles;

/// Career mode's own screen over the menu, drawn with the Ui kit: a bar with the company, the tabs (company, war map,
/// research, designs, contracts), the funds and the week, and one page under it. Before a war it's the new career's
/// setup: the company and its home country made (name, badge or flag, colours) and the war's settings.
internal static partial class MainMenu
{
    static bool careerOpen;
    static bool careerIronman = true;
    static int careerFaction, careerEnemy, careerDifficulty = 1, careerEra, careerTab = 1, careerPicked = -1;
    static float careerAbandonArmed = -10;
    static string careerNote = "";
    static CareerBanner? careerCompany, careerHome;  // the new career's company and country while they're made
    static readonly int[] careerSlot = new int[2];   // the badge or flag colour being picked: the company's, the country's
    static readonly string[] CareerDifficulties = { "Easy", "Normal", "Hard" };
    static readonly string[] CareerTabNames = { "Company", "Map", "Research", "Designs", "Contracts" };

    static List<string> CareerFactions() => UserFactions().ToList();
    static List<string> CareerEnemies(string ours) => new[] { "" }.Concat(UserFactions().Where(f => !f.Equals(ours, StringComparison.OrdinalIgnoreCase))).ToList();
    static List<Eras.Era> CareerEras() => Files.EraList().Where(e => e.Start.Year < 9000).ToList();
    static T Pick<T>(IReadOnlyList<T> list, int index) => list[(index % list.Count + list.Count) % list.Count];
    static Color Swatch(int i) { var c = CareerBanner.Palette[i]; return new Color(c.R / 255f, c.G / 255f, c.B / 255f, 1); }

    internal static void OpenCareer() { Ui.CancelTyping(); careerPicked = -1; careerOpen = true; careerCache.Clear(); }
    static void CloseCareer() { careerOpen = false; careerCache.Clear(); }

    /// Every frame while it's open: Esc closes it (typing and lists take their own Esc); the menu underneath waits.
    static bool CareerScreenUpdate()
    {
        if (!careerOpen) return false;
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true && !Ui.Busy) CloseCareer();
        return true;
    }

    // What reads files (design facts, the enemy's designs, the save slots), read once per week shown, not every frame.
    static readonly Dictionary<string, object?> careerCache = new();
    static T CareerCached<T>(string key, Func<T> read) where T : class?
    {
        if (!careerCache.TryGetValue(key, out var known)) careerCache[key] = known = read();
        return (T)known!;
    }

    static void CareerDraw()
    {
        var all = new Rect(0, 0, Ui.W, Ui.H);
        Ui.Fill(all, new Color(0.055f, 0.06f, 0.055f, 0.985f), square: true, blocks: true);
        Ui.Block(all);
        var s = Career.Load();
        var bar = new Rect(0, 0, Ui.W, 56).Inset(16, 8);
        Ui.Fill(new Rect(0, 55, Ui.W, 1), Ui.Edge, square: true);
        Ui.Button(bar.TakeRight(90), "Back", CloseCareer, Ui.Look.Quiet, tip: "Back to the menu (Esc)");
        if (s == null)
        {
            Ui.Label(bar, "Career: a new company", Ui.Big, Ui.Ink, bold: true);
            CareerSetup(new Rect(24, 76, Ui.W - 48, Ui.H - 100));
            return;
        }
        Ui.Picture(bar.TakeLeft(54).Inset(0, 2), FlagTexture(s.Company), crop: true);
        Ui.Label(bar.TakeLeft(230), s.Company.Name, Ui.Heading + 2, Ui.Ink, bold: true);
        bool attack = CareerRules.Due(s, weAttack: false);
        Ui.Tabs(bar.TakeLeft(620).Inset(0, -8), CareerTabNames.Select((t, i) => i == 1 && attack ? "Map · attack!" : t).ToList(), careerTab,
            i => { careerTab = i; careerNote = ""; });
        if (s.Outcome.Length == 0)
            Ui.Button(bar.TakeRight(150), "End week", () => { Career.EndWeek(); careerCache.Clear(); }, Ui.Look.Primary,
                tip: "Battles left this week are auto-resolved; research and contracts move on");
        else Ui.Label(bar.TakeRight(150), s.Outcome == "won" ? "War won" : "War lost", Ui.Heading, s.Outcome == "won" ? Ui.Amber : Ui.Danger, Ui.Center, bold: true);
        Ui.Label(bar.TakeRight(220), $"Week {s.Week} · {s.Today:d MMM yyyy}", Ui.Body, Ui.Dim, Ui.Right);
        Ui.Label(bar.TakeRight(160), $"Reputation {s.Reputation}", Ui.Body, Ui.Dim, Ui.Right);
        Ui.Label(bar.TakeRight(260), $"{s.Credits:N0} · +{CareerRules.Income(s):N0} a week", Ui.Body, Ui.Ink, Ui.Right, bold: true);
        var page = new Rect(24, 72, Ui.W - 48, Ui.H - 96);
        switch (careerTab)
        {
            case 0: CareerCompanyTab(page, s); break;
            case 2: CareerResearchTab(page, s); break;
            case 3: CareerDesignsTab(page, s); break;
            case 4: CareerContractsTab(page, s); break;
            default: CareerMapTab(page, s); break;
        }
    }

    // ---------- the new war ----------

    static void CareerSetup(Rect page)
    {
        var factions = CareerFactions();
        if (factions.Count == 0)
        {
            Ui.Label(page.TakeTop(60), "Save a design in a faction of your own first: a career's designs come from your faction.", Ui.Heading, Ui.Ink, Ui.Center);
            return;
        }
        var company = careerCompany ??= CareerBanner.Random(new System.Random(), 5, company: true);
        var home = careerHome ??= CareerBanner.Random(new System.Random(), 9);
        var columns = page.Columns(3, 32);
        BannerMaker(columns[0], "Your company", company, 0, null);
        BannerMaker(columns[1], "Its country", home, 1, null);
        var r = columns[2];
        Ui.Label(r.TakeTop(32), "The war", Ui.Heading + 2, Ui.Ink, bold: true);
        string ours = Pick(factions, careerFaction);
        var enemies = CareerEnemies(ours);
        var eras = CareerEras();
        Field(ref r, "Your designs", "career faction", ours, factions, ((careerFaction % factions.Count) + factions.Count) % factions.Count,
            i => { careerFaction = i; careerEnemy = 0; });
        var enemyNames = enemies.Select(e => e.Length > 0 ? e : "The base game").ToList();
        Field(ref r, "Enemy designs", "career enemy", Pick(enemyNames, careerEnemy), enemyNames, ((careerEnemy % enemies.Count) + enemies.Count) % enemies.Count, i => careerEnemy = i);
        if (eras.Count > 0)
            Field(ref r, "Start", "career era", $"{Pick(eras, careerEra).Name} ({Pick(eras, careerEra).Start:yyyy})", eras.Select(e => $"{e.Name} ({e.Start:yyyy})").ToList(),
                ((careerEra % eras.Count) + eras.Count) % eras.Count, i => careerEra = i);
        Field(ref r, "Difficulty", "career difficulty", Pick(CareerDifficulties, careerDifficulty), CareerDifficulties, ((careerDifficulty % 3) + 3) % 3, i => careerDifficulty = i);
        var saves = r.TakeTop(Ui.Row);
        Ui.Label(saves.TakeLeft(130), "Saves", Ui.Body, Ui.Dim);
        Ui.Segments(saves, new[] { "Ironman", "Casual" }, careerIronman ? 0 : 1, i => careerIronman = i == 0,
            tip: "Ironman: one save, losses are final. Casual: three save slots.");
        Ui.Label(r.TakeTop(110), "Your company designs tanks for its country's army, at war with a neighbour on a world map. The army offers "
            + "contracts and fields your designs; it chooses its own battles. Research moves your designs' technology forward.", Ui.Body, Ui.Dim, wrap: true);
        Ui.Button(r.TakeTop(Ui.Row + 14), "Start the career", () =>
        {
            var maps = MapList().Select(m => m.Map).ToList();
            careerNote = !company.Valid || !home.Valid ? "Give the company and its country a name."
                : maps.Count == 0 || eras.Count == 0 ? "No maps or eras are available for a career." : "";
            if (careerNote.Length == 0 && Career.Start(ours, Pick(enemies, careerEnemy), (careerDifficulty % 3 + 3) % 3, careerIronman, Pick(eras, careerEra), maps, company, home))
            {
                careerCompany = careerHome = null;
                careerTab = 1; careerPicked = -1; careerCache.Clear();
                OpenCareer(); // career mode opens once its setup is done
            }
        }, Ui.Look.Primary);
        if (careerNote.Length > 0 || Career.Report.Length > 0)
            Ui.Label(r.TakeTop(60), careerNote.Length > 0 ? careerNote : Career.Report, Ui.Body, Ui.Danger, wrap: true);
    }

    /// The company (side 0) or its country (side 1) being made: a name, the pattern and three colours of its badge or
    /// flag, and its colour. `changed` runs after a change.
    static void BannerMaker(Rect r, string title, CareerBanner c, int side, Action? changed)
    {
        void Change(Action act) { act(); changed?.Invoke(); }
        string flag = side == 0 ? "Badge" : "Flag";
        Ui.Label(r.TakeTop(32), title, Ui.Heading + 2, Ui.Ink, bold: true);
        Ui.TextBox(r.TakeTop(Ui.Row + 6), "banner name " + side, c.Name, v => { v = v.Trim(); if (v.Length is > 0 and <= 40) { c.Name = v; changed?.Invoke(); } },
            "Name", live: false, check: v => v.Trim().Length is 0 or > 40 ? "1 to 40 letters" : null, size: Ui.Heading);
        var art = r.TakeTop(150);
        var flagArt = art.TakeLeft(225);
        Ui.Fill(flagArt, Ui.Field);
        Ui.Picture(flagArt, FlagTexture(c), crop: true);
        // The patterns: a small flag of each, the one in use marked.
        var patterns = art;
        for (int k = 0; k < CareerBanner.FlagPatterns.Length; k++)
        {
            int pattern = k;
            float w = Math.Min(80, (patterns.width - 12) / 3);
            var cell = new Rect(patterns.x + k % 3 * (w + 6), patterns.y + k / 3 * 78, w, 72);
            Ui.Fill(cell, k == c.Flag ? Color.Lerp(Ui.Raised, Ui.Amber, 0.35f) : Ui.Raised, blocks: true);
            Ui.Picture(new Rect(cell.x + 6, cell.y + 6, cell.width - 12, 40), FlagTexture(new CareerBanner { Name = c.Name, Flag = k, Colours = c.Colours }), crop: true);
            Ui.Label(new Rect(cell.x, cell.yMax - 22, cell.width, 20), CareerBanner.FlagPatterns[k], Ui.Small, k == c.Flag ? Ui.Ink : Ui.Dim, Ui.Center);
            Ui.Click(cell, () => Change(() => c.Flag = pattern));
        }
        Ui.Label(r.TakeTop(24), flag + " colours: pick one, then its new colour", Ui.Small, Ui.Dim);
        int slot = Math.Clamp(careerSlot[side], 0, 2);
        var chosen = r.TakeTop(40).Columns(3, 8);
        for (int k = 0; k < 3; k++)
        {
            int pick = k;
            Ui.Fill(chosen[k], Swatch(c.Colours[k]), blocks: true);
            if (k == slot) Ui.Fill(new Rect(chosen[k].x, chosen[k].yMax + 2, chosen[k].width, 3), Ui.Amber, square: true);
            Ui.Click(chosen[k], () => careerSlot[side] = pick);
        }
        r.TakeTop(4);
        Palette(ref r, c.Colours[slot], i => Change(() => c.Colours[slot] = i));
        Ui.Label(r.TakeTop(24), side == 0 ? "Company colour" : "Map colour", Ui.Small, Ui.Dim);
        Palette(ref r, c.MapColour, i => Change(() => c.MapColour = i));
    }

    static void Palette(ref Rect r, int chosen, Action<int> pick)
    {
        var rows = r.TakeTop(2 * 32 + 6);
        float w = (rows.width - 7 * 6) / 8;
        for (int i = 0; i < CareerBanner.Palette.Length; i++)
        {
            int colour = i;
            var swatch = new Rect(rows.x + i % 8 * (w + 6), rows.y + i / 8 * 38, w, 32);
            Ui.Fill(swatch, Swatch(i), blocks: true);
            if (i == chosen) Ui.Fill(new Rect(swatch.x, swatch.yMax + 1, swatch.width, 3), Ui.Amber, square: true);
            Ui.Click(swatch, () => pick(colour));
        }
    }

    // ---------- the tabs ----------

    static void CareerCompanyTab(Rect page, CareerSave s)
    {
        var columns = page.Columns(3, 32);
        BannerMaker(columns[0], "Your company", s.Company, 0, Career.Changed);
        var r = columns[1];
        Ui.Label(r.TakeTop(32), "The company", Ui.Heading + 2, Ui.Ink, bold: true);
        string[] rows =
        {
            "Funds", s.Credits.ToString("N0"), "Income", $"{CareerRules.Income(s):N0} a week", "Reputation", s.Reputation.ToString(),
            "Designs in service", s.Service.Count.ToString(), "Designs from", s.Faction, "Founded", s.Start.ToString("d MMMM yyyy"),
            "Difficulty", Pick(CareerDifficulties, s.Difficulty), "Saves", s.Ironman ? "Ironman" : "Casual",
        };
        for (int k = 0; k < rows.Length; k += 2)
        {
            var row = r.TakeTop(34, 2);
            Ui.Fill(new Rect(row.x, row.yMax - 1, row.width, 1), Ui.Edge, square: true);
            Ui.Label(row, rows[k], Ui.Body, Ui.Dim);
            Ui.Label(row, rows[k + 1], Ui.Body, Ui.Ink, Ui.Right, bold: true);
        }
        r.TakeTop(12);
        if (!s.Ironman)
        {
            Ui.Label(r.TakeTop(24), "Save slots", Ui.Body, Ui.Dim, bold: true);
            var slots = r.TakeTop(Ui.Row).Columns(3, 8);
            for (int n = 1; n <= 3; n++)
            {
                int slot = n;
                var two = slots[n - 1].Columns(2, 4);
                Ui.Button(two[0], $"Save {n}", () => { Career.SaveSlot(slot); careerCache.Clear(); });
                bool saved = CareerCached($"slot {n}", () => (object?)Career.Slot(slot)) != null;
                Ui.Button(two[1], $"Load {n}", () => { Career.LoadSlot(slot); careerPicked = -1; careerCache.Clear(); }, enabled: saved);
            }
        }
        if (Career.Report.Length > 0) Ui.Label(r.TakeTop(100), Career.Report, Ui.Body, Ui.Ink, wrap: true);
        bool armed = Time.unscaledTime - careerAbandonArmed < 5;
        Ui.Button(r.TakeBottom(Ui.Row), s.Outcome.Length > 0 ? "New career" : armed ? "Click again to abandon" : "Abandon career", () =>
        {
            if (s.Outcome.Length > 0 || Time.unscaledTime - careerAbandonArmed < 5) { Career.Abandon(); careerAbandonArmed = -10; careerTab = 1; careerCache.Clear(); }
            else careerAbandonArmed = Time.unscaledTime;
        }, s.Outcome.Length > 0 ? Ui.Look.Normal : Ui.Look.Danger, tip: "The save is renamed, never deleted");
        var w = columns[2];
        Ui.Label(w.TakeTop(32), "The war", Ui.Heading + 2, Ui.Ink, bold: true);
        int held = s.Sectors.Count(z => z.Ours);
        foreach (var (country, ours) in new[] { (s.Country, true), (s.Enemy, false) })
        {
            var card = w.TakeTop(130, 16);
            var flag = card.TakeLeft(150, 16);
            Ui.Picture(flag.TakeTop(100), FlagTexture(country), crop: true);
            Ui.Fill(flag.TakeTop(5, 0), Swatch(country.MapColour), square: true);
            Ui.Label(card.TakeTop(36), country.Name, Ui.Heading + 4, Ui.Ink, bold: true);
            int count = ours ? held : s.Sectors.Count - held;
            Ui.Label(card, (ours ? "Your company's country. " : $"The enemy, designs from {(s.EnemyFaction.Length > 0 ? s.EnemyFaction : "the base game")}. ")
                + $"{count} sector{(count == 1 ? "" : "s")}, capital {s.Sectors[ours ? s.Home : s.EnemyCapital].Name}."
                + (ours ? "" : $" Technology of {CareerRules.EnemyDate(s, Career.Tech):MMMM yyyy}."), Ui.Small, Ui.Dim, wrap: true);
        }
    }

    static (string Key, Texture2D Texture, byte[] Regions)? careerMap;

    static void CareerMapTab(Rect page, CareerSave s)
    {
        int n = s.Sectors.Count;
        bool enemyDue = CareerRules.Due(s, weAttack: false), ourDue = CareerRules.Due(s, weAttack: true);
        if (careerPicked < 0 || careerPicked >= n) careerPicked = enemyDue ? s.EnemyTarget : ourDue ? s.OurTarget : s.Home;
        // The map's picture is made again only when what it shows changes.
        string key = $"{s.Id} {s.MapSeed} {careerPicked} {(enemyDue ? s.EnemyTarget : -1)} {string.Concat(s.Sectors.Select(x => x.Ours ? '1' : '0'))}";
        if (careerMap is not { } known || known.Key != key)
        {
            var regions = careerMap is { } old && old.Key.StartsWith($"{s.Id} {s.MapSeed} ") ? old.Regions
                : CareerMap.Regions(s.MapSeed, s.Sectors.Select(x => (x.X, x.Y)).ToList());
            var texture = careerMap?.Texture ?? new Texture2D(CareerMap.Width, CareerMap.Height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            texture.LoadRawTextureData(CareerMap.Picture(s.MapSeed, regions, s.Sectors.Select(x => x.Ours).ToList(), s.Country.Colour(), s.Enemy.Colour(), careerPicked, enemyDue ? s.EnemyTarget : -1));
            texture.Apply(false);
            careerMap = known = (key, texture, regions);
        }
        var side = page.TakeRight(420, 24);
        float mapWidth = Math.Min(page.width, page.height * CareerMap.Width / CareerMap.Height);
        var map = new Rect(page.x, page.y, mapWidth, mapWidth * CareerMap.Height / CareerMap.Width);
        Ui.Picture(map, known.Texture);
        var regionsOf = known.Regions;
        Ui.Click(map, () =>
        {
            int px = (int)((Ui.Mouse.x - map.x) / map.width * CareerMap.Width), py = (int)((Ui.Mouse.y - map.y) / map.height * CareerMap.Height);
            if (px < 0 || py < 0 || px >= CareerMap.Width || py >= CareerMap.Height || regionsOf[py * CareerMap.Width + px] >= n) return;
            careerPicked = regionsOf[py * CareerMap.Width + px];
        });
        Ui.Block(map);
        for (int i = 0; i < n; i++)
        {
            var sector = s.Sectors[i];
            int index = i;
            bool capital = i == s.Home || i == s.EnemyCapital, picked = i == careerPicked;
            string name = capital ? sector.Name + " (capital)" : sector.Name;
            float w = Ui.Width(name, Ui.Small) + 18;
            var tag = new Rect(map.x + sector.X * map.width - w / 2, map.y + sector.Y * map.height - 12, w, 24);
            Ui.Fill(tag, picked ? Ui.Amber : i == s.EnemyTarget && enemyDue ? Ui.Danger : new Color(0.04f, 0.05f, 0.06f, 0.82f), blocks: true);
            Ui.Label(tag, name, Ui.Small, picked ? Ui.OnAmber : Ui.Ink, Ui.Center, bold: capital || picked);
            if (!picked && i == s.OurTarget && ourDue) Ui.Fill(new Rect(tag.x, tag.yMax - 3, tag.width, 3), Ui.Amber, square: true); // our attack this week
            Ui.Click(tag, () => careerPicked = index);
        }
        // The key, over the map's corner.
        var keyArea = new Rect(map.x + 12, map.y + 12, 300, 40);
        foreach (var (country, count) in new[] { (s.Country, s.Sectors.Count(x => x.Ours)), (s.Enemy, s.Sectors.Count(x => !x.Ours)) })
        {
            Ui.Fill(keyArea, new Color(0.04f, 0.05f, 0.06f, 0.82f));
            Ui.Fill(new Rect(keyArea.x, keyArea.y, 6, keyArea.height), Swatch(country.MapColour), square: true);
            Ui.Picture(new Rect(keyArea.x + 14, keyArea.y + 8, 36, 24), FlagTexture(country), crop: true);
            Ui.Label(new Rect(keyArea.x + 60, keyArea.y, 230, 40), $"{country.Name} · {count}", Ui.Body, Ui.Ink, bold: true);
            keyArea.y += 46;
        }
        // The picked sector.
        var at = s.Sectors[careerPicked];
        var owner = at.Ours ? s.Country : s.Enemy;
        var r = side;
        var shot = r.TakeTop(220, 0);
        Ui.Fill(shot, Ui.Raised);
        Ui.Picture(shot, MapPicture(at.Map), crop: true);
        Ui.Fill(r.TakeTop(5), Swatch(owner.MapColour), square: true);
        Ui.Label(r.TakeTop(36), at.Name, Ui.Big, Ui.Ink, bold: true);
        var ownerRow = r.TakeTop(30);
        Ui.Picture(ownerRow.TakeLeft(42).Inset(0, 2), FlagTexture(owner), crop: true);
        Ui.Label(ownerRow, owner.Name + (careerPicked == s.Home || careerPicked == s.EnemyCapital ? " · capital" : ""), Ui.Body, Ui.Ink, bold: true);
        Ui.Label(r.TakeTop(56), $"Battle map: {at.Map}. Borders {string.Join(", ", at.Borders.Select(b => s.Sectors[b].Name))}.", Ui.Small, Ui.Dim, wrap: true);
        bool? battle = enemyDue && careerPicked == s.EnemyTarget ? false : ourDue && careerPicked == s.OurTarget ? true : null; // this week's: our attack?
        if (s.Outcome.Length > 0)
            Ui.Label(r.TakeTop(40), s.Outcome == "won" ? "The war is won." : "The war is lost.", Ui.Heading, s.Outcome == "won" ? Ui.Amber : Ui.Danger, bold: true);
        else if (battle is { } weAttack)
        {
            Ui.Label(r.TakeTop(30), weAttack ? "Our army attacks here this week" : "The enemy attacks here this week", Ui.Heading, weAttack ? Ui.Amber : Ui.Danger, bold: true);
            Ui.Button(r.TakeTop(Ui.Row + 8), "Fight it now (auto-resolve)", () => { Career.Resolve(weAttack); careerCache.Clear(); }, Ui.Look.Primary);
        }
        else Ui.Label(r.TakeTop(30), at.Borders.Any(b => s.Sectors[b].Ours != at.Ours) ? "On the front line." : at.Ours ? "Behind our lines." : "Behind enemy lines.", Ui.Body, Ui.Ink);
        Ui.Label(r.TakeTop(44), "The armies choose their battles. Battles left at the week's end are auto-resolved.", Ui.Small, Ui.Dim, wrap: true);
        r.TakeTop(8);
        Ui.Label(r.TakeTop(24), "This week", Ui.Body, Ui.Dim, bold: true);
        string week = s.Outcome == "won" ? $"{s.Country.Name} has taken the enemy capital." : s.Outcome == "lost" ? $"{s.Country.Name}'s capital has fallen."
            : (enemyDue ? $"The enemy attacks {s.Sectors[s.EnemyTarget].Name}. " : "")
              + (ourDue ? $"Our army attacks {s.Sectors[s.OurTarget].Name}." : "")
              + (!enemyDue && !ourDue ? "No battles left this week." : "");
        Ui.Label(r, week + (Career.Report.Length > 0 ? "\n\n" + Career.Report : ""), Ui.Body, Ui.Ink, wrap: true);
    }

    static string DateLabel(DateTime d) => d.Month == 1 && d.Day == 1 ? d.Year.ToString() : d.ToString("MMM yyyy");

    static void CareerResearchTab(Rect page, CareerSave s)
    {
        var tech = Career.Tech;
        var buildable = tech.Buildable(s.Research);
        var enemyDate = CareerRules.EnemyDate(s, tech);
        Ui.Label(page.TakeTop(32), "Research", Ui.Heading + 2, Ui.Ink, bold: true);
        Ui.Label(page.TakeTop(26), $"Your designs can be dated up to {(buildable == DateTime.MaxValue ? "any date" : buildable.ToString("d MMM yyyy"))}. "
            + "Click a line's next step to research it: one project a line, paid when it starts.", Ui.Body, Ui.Dim);
        // A column for the start and each later step's date.
        var dates = CareerTech.Lines.SelectMany(l => tech.Steps[l]).Where(d => d > s.Start).Distinct().OrderBy(d => d).ToList();
        int columns = dates.Count + 1, enemyColumn = dates.FindLastIndex(d => d <= enemyDate) + 1;
        float x0 = page.x + 180, column = (page.xMax - x0) / columns, boxW = Math.Min(180, column - 12);
        float rowHeight = Math.Min(140, (page.height - 60) / Math.Max(1, CareerTech.Lines.Count()));
        float boxH = rowHeight - 24;
        var head = page.TakeTop(50);
        for (int c = 0; c < columns; c++)
        {
            var cell = new Rect(x0 + c * column, head.y, column, 26);
            Ui.Label(cell, c == 0 ? $"Start {s.Start:yyyy}" : DateLabel(dates[c - 1]), Ui.Body, Ui.Ink, Ui.Center, bold: true);
            if (c == enemyColumn) Ui.Label(new Rect(cell.x, cell.yMax, cell.width, 20), "enemy tech", Ui.Small, Ui.Danger, Ui.Center, bold: true);
        }
        float y = page.y;
        foreach (var line in CareerTech.Lines)
        {
            var steps = tech.Steps[line];
            int have = s.Research.TryGetValue(line, out int r) ? r : -1;
            var project = s.Projects.FirstOrDefault(p => p.Line == line);
            Ui.Label(new Rect(page.x, y, 170, boxH), line, Ui.Body, Ui.Ink, bold: true);
            float? lastRight = null;
            for (int k = Math.Max(0, tech.StepAt(line, s.Start)); k < steps.Length; k++)
            {
                int c = steps[k] <= s.Start ? 0 : dates.IndexOf(steps[k]) + 1;
                float bx = x0 + c * column + (column - boxW) / 2;
                if (lastRight is { } from) Ui.Fill(new Rect(from, y + boxH / 2 - 2, bx - from, 4), k <= have ? Ui.Amber : Ui.Raised, square: true);
                lastRight = bx + boxW;
                bool done = k <= have, going = project?.Step == k, next = project == null && k == have + 1 && s.Outcome.Length == 0;
                var box = new Rect(bx, y, boxW, boxH);
                Ui.Fill(box, done ? Ui.Amber : going ? Color.Lerp(Ui.Raised, Ui.Amber, 0.3f) : next ? Ui.Raised : new Color(1, 1, 1, 0.04f), blocks: true);
                var ink = done ? Ui.OnAmber : next || going ? Ui.Ink : Ui.Dim;
                Ui.Label(new Rect(box.x + 10, box.y + 6, box.width - 20, 22), DateLabel(steps[k]), Ui.Body, ink, bold: true);
                Ui.Label(new Rect(box.x + 10, box.y + 30, box.width - 20, boxH - 58), tech.Labels[line][k], Ui.Small, ink, wrap: true);
                var (cost, weeks) = CareerTech.Price(k);
                string status = done ? "Researched" : going ? $"{project!.WeeksLeft} week{(project.WeeksLeft == 1 ? "" : "s")} left" : next ? $"{cost:N0} · {weeks} weeks" : "";
                Ui.Label(new Rect(box.x + 10, box.yMax - 24, box.width - 20, 20), status, Ui.Small, ink, bold: true);
                if (!next) continue;
                string l = line;
                Ui.Fill(new Rect(box.x, box.yMax - 3, box.width, 3), Ui.Amber, square: true);
                Ui.Click(box, () => { Career.Research(l); careerCache.Clear(); });
                Ui.Tip(box, $"Research it: {cost:N0}, {weeks} weeks");
            }
            y += rowHeight;
        }
        if (Career.Report.Length > 0) Ui.Label(new Rect(page.x, page.yMax - 24, page.width, 24), Career.Report, Ui.Body, Ui.Ink);
    }

    static void CareerDesignsTab(Rect page, CareerSave s)
    {
        Ui.Label(page.TakeTop(32), "Your designs in service", Ui.Heading + 2, Ui.Ink, bold: true);
        Ui.Label(page.TakeTop(26), s.Service.Count == 0 ? $"{s.Country.Name}'s army fields none of your designs yet. Deliver a contract to put one into service."
            : $"{s.Country.Name}'s army fields these: its battles draw their tanks from them, and it orders more each week.", Ui.Body, Ui.Dim);
        var enemyArea = page.TakeBottom(150, 16);
        const float cardHeight = 150;
        int perRow = Math.Max(1, (int)((page.width + 16) / (440 + 16)));
        float cardWidth = (page.width - (perRow - 1) * 16) / perRow;
        Ui.List(page, "career service", (s.Service.Count + perRow - 1) / perRow, cardHeight + 16, (row, line) =>
        {
            for (int c = 0; c < perRow; c++)
            {
                int i = row * perRow + c;
                if (i >= s.Service.Count) break;
                var d = s.Service[i];
                var card = new Rect(line.x + c * (cardWidth + 16), line.y, cardWidth, cardHeight);
                Ui.Fill(card, Ui.Raised);
                var inner = card.Inset(16, 12);
                Ui.Label(inner.TakeTop(30), d.Name, Ui.Heading, Ui.Ink, bold: true);
                var f = CareerCached("facts " + d.Path, () => (object?)Career.Facts(d.Path)) as DesignFacts;
                Ui.Label(inner.TakeTop(50), f == null ? "Its blueprint can't be read."
                    : $"{f.Mass / 1000:0.#} t · {(f.MainGun > 0 ? f.MainGun + " mm gun" : "no gun")} · crew {f.Crew}\nDated {f.Date:d MMM yyyy}", Ui.Body, Ui.Ink, wrap: true);
                Ui.Label(inner.TakeTop(24), $"Cost {d.Cost:N0}", Ui.Body, Ui.Amber, bold: true);
            }
        });
        var enemy = CareerCached($"enemy {s.Id} {s.Week}", () => Career.EnemyDesigns(s));
        Ui.Label(enemyArea.TakeTop(30), $"{s.Enemy.Name} fields", Ui.Heading, Ui.Danger, bold: true);
        Ui.Label(enemyArea, enemy.Count == 0 ? "Nothing yet: none of its designs is as old as its technology."
            : string.Join(" · ", enemy.Select(e => e.Name).Take(30)), Ui.Body, Ui.Ink, wrap: true);
    }

    static void CareerContractsTab(Rect page, CareerSave s)
    {
        Ui.Label(page.TakeTop(32), "Contracts", Ui.Heading + 2, Ui.Ink, bold: true);
        Ui.Label(page.TakeTop(26), $"{s.Country.Name}'s army wants these, new ones each week. A delivered design is paid for and goes into service.", Ui.Body, Ui.Dim);
        if (s.Contracts.Count == 0) { Ui.Label(page.TakeTop(30), "No contracts on offer this week.", Ui.Body, Ui.Ink); return; }
        var cards = page.TakeTop(400).Columns(3, 24);
        for (int i = 0; i < Math.Min(3, s.Contracts.Count); i++)
        {
            var c = s.Contracts[i];
            var card = cards[i];
            Ui.Fill(card, Ui.Raised);
            var r = card.Inset(24, 18);
            Ui.Label(r.TakeTop(36), c.Title, Ui.Big, Ui.Ink, bold: true);
            Ui.Label(r.TakeTop(26), $"Pays {c.Pay:N0} · +{c.Reputation} reputation", Ui.Body, Ui.Amber, bold: true);
            string[] rows =
            {
                "Weight", $"up to {c.MaxMass / 1000f:0.#} t", "Top speed", $"at least {c.MinSpeed} km/h", "Main gun", c.MinGun > 0 ? $"at least {c.MinGun} mm" : "any",
                "Crew", $"up to {c.MaxCrew}", "Cost", $"up to {c.MaxCost:N0}",
            };
            for (int k = 0; k < rows.Length; k += 2)
            {
                var row = r.TakeTop(36, 2);
                Ui.Fill(new Rect(row.x, row.yMax - 1, row.width, 1), Ui.Edge, square: true);
                Ui.Label(row, rows[k], Ui.Body, Ui.Dim);
                Ui.Label(row, rows[k + 1], Ui.Body, Ui.Ink, Ui.Right, bold: true);
            }
            Ui.Label(r.TakeBottom(24), $"{c.WeeksLeft} week{(c.WeeksLeft == 1 ? "" : "s")} left on offer", Ui.Small, Ui.Dim);
        }
    }

    // ---------- flags ----------

    static readonly Dictionary<string, Texture2D> careerFlags = new();

    /// A badge or flag's picture, made once per pattern and colours (dropped when too many pile up while picking).
    static Texture2D FlagTexture(CareerBanner c)
    {
        string key = $"{c.Flag}:{string.Join(",", c.Colours)}";
        if (careerFlags.TryGetValue(key, out var texture) && texture != null) return texture;
        if (careerFlags.Count > 64)
        {
            foreach (var old in careerFlags.Values) if (old != null) UnityEngine.Object.Destroy(old);
            careerFlags.Clear();
        }
        texture = new Texture2D(150, 100, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset };
        texture.LoadRawTextureData(c.FlagPicture(150, 100));
        texture.Apply(false);
        return careerFlags[key] = texture;
    }
}
