using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SprocketBattles;

/// Career mode's own screen over the menu: a bar of tabs (company, war map, research, designs, contracts) with the
/// funds and the week, and one page under it. Before a war it's the new career's setup: the company and its home
/// country made (name, badge or flag, colour) and the war's settings. Rebuilt whole after each action.
internal static partial class MainMenu
{
    static GameObject? careerScreen;
    static readonly List<UnityAction> careerKeep = new(); // its buttons' callbacks, apart from the menu's (a menu refresh clears those)
    static readonly List<UnityAction<string>> careerKeepText = new();
    static bool careerIronman = true;
    static int careerFaction, careerEnemy, careerDifficulty = 1, careerEra, careerTab = 1, careerPicked = -1;
    static float careerAbandonArmed = -10;
    static string careerNote = "";
    static CareerBanner? careerCompany, careerHome;  // the new career's company and country while they're made
    static readonly int[] careerSlot = new int[2];   // the badge or flag colour being picked: the company's, the country's
    static readonly string[] CareerDifficulties = { "Easy", "Normal", "Hard" };
    static readonly (string Name, float Width)[] CareerTabs = { ("COMPANY", 150), ("MAP", 100), ("RESEARCH", 160), ("DESIGNS", 140), ("CONTRACTS", 170) };
    const float MapTop = 66, MapWidth = 1460, MapHeight = 1014;

    static List<string> CareerFactions() => UserFactions().ToList();
    static List<string> CareerEnemies(string ours) => new[] { "" }.Concat(UserFactions().Where(f => !f.Equals(ours, StringComparison.OrdinalIgnoreCase))).ToList();
    static List<Eras.Era> CareerEras() => Files.EraList().Where(e => e.Start.Year < 9000).ToList();
    static T Pick<T>(IReadOnlyList<T> list, int index) => list[(index % list.Count + list.Count) % list.Count];
    static Color Swatch(int i) { var c = CareerBanner.Palette[i]; return new Color(c.R / 255f, c.G / 255f, c.B / 255f, 1); }

    static void AddCareerRows(List<(string Key, string Text, Action Click, Action Hover, bool Dim)> wanted) =>
        wanted.Add(("career", "Career", OpenCareer, ShowCareer, false));

    static void ShowCareer()
    {
        var s = Career.Load();
        Show($"career {s?.Id} {s?.Week} {s?.Credits}", "Career",
            s == null ? "Run a tank design company through your country's war, one week a turn: contracts, research, and your tanks on the front. Click to start one."
                : $"{s.Company.Name}, {s.Country.Name} against {s.Enemy.Name}: week {s.Week}, {s.Today:d MMMM yyyy}. Funds {s.Credits:N0}. Click to open the career.",
            new[] { "Your country takes the enemy capital" }, new[] { "Your country's capital falls" }, new[] { "CAREER" },
            s != null ? SplashPath(s.Sectors[s.EnemyTarget >= 0 ? s.EnemyTarget : s.Home].Map, scenario: true) : MapList().FirstOrDefault().ScenarioSplash ?? "");
    }

    internal static void OpenCareer() { StopTyping(); careerPicked = -1; BuildCareer(); }

    static void CloseCareer()
    {
        if (careerScreen != null) { careerScreen.SetActive(false); UnityEngine.Object.Destroy(careerScreen); }
        careerScreen = null;
        careerKeep.Clear(); careerKeepText.Clear();
    }

    /// Every frame while it's open: Esc closes it (unless it's ending some typing), and the menu underneath waits.
    static bool CareerScreenUpdate()
    {
        if (careerScreen == null) return false;
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true
            && EventSystem.current?.currentSelectedGameObject?.GetComponent<TMP_InputField>()?.isFocused != true) CloseCareer();
        return true;
    }

    static void BuildCareer()
    {
        CloseCareer();
        if (careerFlags.Count > 48) ForgetFlags();
        careerScreen = new GameObject("Battle Editor career", new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<RectTransform>() }));
        var canvasOf = careerScreen.AddComponent<Canvas>();
        canvasOf.renderMode = RenderMode.ScreenSpaceOverlay; canvasOf.sortingOrder = 31010; // over the menu
        var scaler = careerScreen.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution = new Vector2(1920, 1080); scaler.matchWidthOrHeight = 0.5f;
        careerScreen.AddComponent<GraphicRaycaster>();
        var root = careerScreen.transform;
        var back = Node("Back", root, 0, 0, 0, 0);
        back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.sizeDelta = Vector2.zero;
        back.gameObject.AddComponent<Image>().color = Back; // also keeps clicks from the menu underneath
        for (int x = 0; x < 1920; x += 64) Fill(root, x, 0, 1, 1080, Grid);
        for (int y = 0; y < 1080; y += 64) Fill(root, 0, y, 1920, 1, Grid);
        Fill(root, 0, 0, 1920, 64, Bar);
        Fill(root, 0, 64, 1920, 2, Amber);
        Btn(root, "BACK", 1784, 10, 112, 44, CloseCareer, size: 16, store: careerKeep);
        var s = Career.Load();
        if (s == null)
        {
            Text(root, "CAREER", 32, 0, 220, 64, 30, Amber, TextAlignmentOptions.Left, bold: true).characterSpacing = 12;
            Text(root, "A NEW COMPANY", 250, 0, 400, 64, 18, Dim, TextAlignmentOptions.Left, bold: true).characterSpacing = 6;
            CareerSetup(root);
            return;
        }
        FlagImage(root, s.Company, 24, 14, 54, 36);
        float tx = 96;
        for (int i = 0; i < CareerTabs.Length; i++)
        {
            int tab = i;
            var (name, width) = CareerTabs[i];
            var rect = Node("Tab " + name, root, tx, 0, width, 64);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = careerTab == i ? CardPicked : new Color(0, 0, 0, 0);
            Click(rect.gameObject, image, () => { careerTab = tab; BuildCareer(); }, careerKeep);
            Text(rect, name, 0, 0, width, 64, 18, careerTab == i ? Ink : Dim, TextAlignmentOptions.Center, bold: true).characterSpacing = 4;
            if (careerTab == i) Fill(rect, 0, 60, width, 4, Amber);
            if (i == 1 && CareerRules.Due(s, weAttack: false)) Fill(rect, width - 20, 14, 10, 10, Red); // an enemy attack this week
            tx += width;
        }
        void Stat(string label, string value, float x, float width)
        {
            Text(root, label, x, 7, width, 18, 13, Dim, TextAlignmentOptions.Left, bold: true).characterSpacing = 3;
            Text(root, value, x, 24, width, 34, 25, Ink, TextAlignmentOptions.Left, bold: true);
        }
        Stat($"FUNDS  +{CareerRules.Income(s):N0} A WEEK", s.Credits.ToString("N0"), 850, 290);
        Stat("REPUTATION", s.Reputation.ToString(), 1140, 150);
        Stat($"WEEK {s.Week}", s.Today.ToString("d MMM yyyy"), 1290, 250);
        if (s.Outcome.Length == 0) Btn(root, "END WEEK", 1560, 10, 208, 44, () => { Career.EndWeek(); BuildCareer(); }, primary: true, size: 18, store: careerKeep);
        else Text(root, s.Outcome == "won" ? "WAR WON" : "WAR LOST", 1560, 0, 208, 64, 22, s.Outcome == "won" ? Amber : Red, TextAlignmentOptions.Center, bold: true).characterSpacing = 6;
        switch (careerTab)
        {
            case 0: CareerCompanyTab(root, s); break;
            case 2: CareerResearchTab(root, s); break;
            case 3: CareerDesignsTab(root, s); break;
            case 4: CareerContractsTab(root, s); break;
            default: CareerMapTab(root, s); break;
        }
    }

    static void Heading(Transform root, string text, float x, float y, Color colour) =>
        Text(root, text, x, y, 600, 30, 22, colour, TextAlignmentOptions.Left, bold: true).characterSpacing = 8;

    static void Label(Transform root, string text, float x, float y) =>
        Text(root, text, x, y, 580, 22, 14, Dim, TextAlignmentOptions.Left, bold: true).characterSpacing = 4;

    // ---------- the new war ----------

    static void CareerSetup(Transform root)
    {
        var factions = CareerFactions();
        if (factions.Count == 0)
        {
            Text(root, "Save a design in a faction of your own first: a career's designs come from your faction.", 460, 300, 1000, 80, 26, Ink, TextAlignmentOptions.Center);
            return;
        }
        var company = careerCompany ??= CareerBanner.Random(new System.Random(), 5, company: true);
        var home = careerHome ??= CareerBanner.Random(new System.Random(), 9);
        BannerMaker(root, 40, 90, "YOUR COMPANY", company, 0, null);
        BannerMaker(root, 660, 90, "ITS COUNTRY", home, 1, null);
        string ours = Pick(factions, careerFaction);
        var enemies = CareerEnemies(ours);
        var eras = CareerEras();
        float x = 1290, y = 90;
        Heading(root, "THE WAR", x, y, Amber);
        y = 138;
        void Setting(string label, string value, Action change)
        {
            Label(root, label, x, y);
            Btn(root, value, x, y + 24, 590, 50, () => { change(); BuildCareer(); }, size: 18, store: careerKeep);
            y += 90;
        }
        Setting("YOUR DESIGNS FROM", ours, () => { careerFaction++; careerEnemy = 0; });
        Setting("ENEMY DESIGNS FROM", Pick(enemies, careerEnemy) is { Length: > 0 } enemy ? enemy : "The base game", () => careerEnemy++);
        if (eras.Count > 0) Setting("START", $"{Pick(eras, careerEra).Name} ({Pick(eras, careerEra).Start:yyyy})", () => careerEra++);
        Setting("DIFFICULTY", Pick(CareerDifficulties, careerDifficulty), () => careerDifficulty++);
        Setting("SAVES", careerIronman ? "Ironman: one save, losses are final" : "Casual: three save slots", () => careerIronman = !careerIronman);
        Text(root, "Your company designs tanks for its country's army, at war with a neighbour on a world map. The army offers "
            + "contracts and fields your designs; it chooses its own battles. Research moves your designs' technology forward.",
            x, y + 6, 590, 130, 17, Dim, TextAlignmentOptions.TopLeft);
        Btn(root, "START THE CAREER", x, 860, 590, 64, () =>
        {
            var maps = MapList().Select(m => m.Map).ToList();
            careerNote = !company.Valid || !home.Valid ? "Give the company and its country a name."
                : maps.Count == 0 || eras.Count == 0 ? "No maps or eras are available for a career." : "";
            if (careerNote.Length == 0 && Career.Start(ours, Pick(enemies, careerEnemy), (careerDifficulty % 3 + 3) % 3, careerIronman, Pick(eras, careerEra), maps, company, home))
            {
                careerCompany = careerHome = null;
                careerTab = 1; careerPicked = -1;
            }
            BuildCareer();
        }, primary: true, size: 24, store: careerKeep);
        if (careerNote.Length > 0 || Career.Report.Length > 0)
            Text(root, careerNote.Length > 0 ? careerNote : Career.Report, x, 936, 590, 60, 17, Red, TextAlignmentOptions.TopLeft);
    }

    /// The company (side 0) or its country (side 1) being made: a name, the pattern and three colours of its badge or
    /// flag, and its colour. `changed` runs after a change.
    static void BannerMaker(Transform root, float x, float y, string title, CareerBanner c, int side, Action? changed)
    {
        void Change(Action act) { act(); changed?.Invoke(); BuildCareer(); }
        string flag = side == 0 ? "BADGE" : "FLAG";
        Heading(root, title, x, y, Amber);
        Label(root, "NAME", x, y + 44);
        // No rebuild for the name: clicking away from the field ends it, and a rebuild would lose that click.
        TextInput(root, c.Name, x, y + 68, 580, 50, v => { v = v.Trim(); if (v.Length is > 0 and <= 40) { c.Name = v; changed?.Invoke(); } }, store: careerKeepText);
        Label(root, flag, x, y + 136);
        FlagImage(root, c, x, y + 160, 270, 180);
        for (int k = 0; k < CareerBanner.FlagPatterns.Length; k++)
        {
            int pattern = k;
            var frame = Node("Pattern", root, x + 292 + k % 3 * 98, y + 160 + k / 3 * 98, 90, 90);
            var image = frame.gameObject.AddComponent<Image>();
            image.color = k == c.Flag ? Amber : ButtonColour;
            Click(frame.gameObject, image, () => Change(() => c.Flag = pattern), careerKeep);
            FlagImage(frame, new CareerBanner { Name = c.Name, Flag = k, Colours = c.Colours }, 6, 6, 78, 52);
            Text(frame, CareerBanner.FlagPatterns[k].ToUpperInvariant(), 0, 62, 90, 24, 12, k == c.Flag ? Dark : Dim, TextAlignmentOptions.Center, bold: true);
        }
        Label(root, flag + " COLOURS", x, y + 362);
        int slot = Math.Clamp(careerSlot[side], 0, 2);
        for (int k = 0; k < 3; k++)
        {
            int pick = k;
            var swatch = Node("Flag colour", root, x + k * 76, y + 386, 68, 44);
            var image = swatch.gameObject.AddComponent<Image>();
            image.color = Swatch(c.Colours[k]);
            Click(swatch.gameObject, image, () => { careerSlot[side] = pick; BuildCareer(); }, careerKeep);
            if (k == slot) Frame(swatch, 68, 44);
        }
        Text(root, "Pick the colour to change, then its new colour.", x + 236, y + 386, 344, 44, 15, Dim, TextAlignmentOptions.Left);
        CareerPalette(root, x, y + 442, c.Colours[slot], i => Change(() => c.Colours[slot] = i));
        Label(root, side == 0 ? "COMPANY COLOUR" : "MAP COLOUR", x, y + 534);
        CareerPalette(root, x, y + 558, c.MapColour, i => Change(() => c.MapColour = i));
    }

    static void CareerPalette(Transform root, float x, float y, int chosen, Action<int> pick)
    {
        for (int i = 0; i < CareerBanner.Palette.Length; i++)
        {
            int colour = i;
            var swatch = Node("Swatch", root, x + i % 8 * 73, y + i / 8 * 40, 65, 34);
            var image = swatch.gameObject.AddComponent<Image>();
            image.color = Swatch(i);
            Click(swatch.gameObject, image, () => pick(colour), careerKeep);
            if (i == chosen) Frame(swatch, 65, 34);
        }
    }

    static void Frame(Transform parent, float width, float height)
    {
        Fill(parent, -3, -3, width + 6, 3, Amber); Fill(parent, -3, height, width + 6, 3, Amber);
        Fill(parent, -3, 0, 3, height, Amber); Fill(parent, width, 0, 3, height, Amber);
    }

    // ---------- the tabs ----------

    static void CareerCompanyTab(Transform root, CareerSave s)
    {
        BannerMaker(root, 40, 90, "YOUR COMPANY", s.Company, 0, Career.Changed);
        float x = 700, y = 90;
        Heading(root, "THE COMPANY", x, y, Amber);
        int held = s.Sectors.Count(z => z.Ours);
        string[] rows =
        {
            "Funds", s.Credits.ToString("N0"), "Income", $"{CareerRules.Income(s):N0} a week", "Reputation", s.Reputation.ToString(),
            "Designs in service", s.Service.Count.ToString(), "Designs from", s.Faction, "Founded", s.Start.ToString("d MMMM yyyy"),
            "Difficulty", Pick(CareerDifficulties, s.Difficulty), "Saves", s.Ironman ? "Ironman" : "Casual",
        };
        for (int k = 0; k < rows.Length; k += 2)
        {
            float ry = 140 + k / 2 * 46;
            Fill(root, x, ry + 42, 560, 1, Grid);
            Text(root, rows[k], x, ry, 240, 42, 19, Dim, TextAlignmentOptions.Left);
            Text(root, rows[k + 1], x + 240, ry, 320, 42, 19, Ink, TextAlignmentOptions.Right, bold: true);
        }
        if (!s.Ironman)
        {
            Label(root, "SAVE SLOTS", x, 540);
            for (int slot = 1; slot <= 3; slot++)
            {
                int n = slot;
                Btn(root, $"SAVE {n}", x + (n - 1) * 190, 566, 88, 44, () => { Career.SaveSlot(n); BuildCareer(); }, size: 15, store: careerKeep);
                if (Career.Slot(n) != null)
                    Btn(root, $"LOAD {n}", x + 92 + (n - 1) * 190, 566, 88, 44, () => { Career.LoadSlot(n); careerPicked = -1; BuildCareer(); }, size: 15, store: careerKeep);
            }
        }
        if (Career.Report.Length > 0) Text(root, Career.Report, x, 630, 560, 120, 17, Ink, TextAlignmentOptions.TopLeft);
        bool armed = Time.unscaledTime - careerAbandonArmed < 5;
        Btn(root, s.Outcome.Length > 0 ? "NEW CAREER" : armed ? "CLICK AGAIN TO ABANDON" : "ABANDON CAREER", x, 980, 560, 48, () =>
        {
            if (s.Outcome.Length > 0 || Time.unscaledTime - careerAbandonArmed < 5) { Career.Abandon(); careerAbandonArmed = -10; careerTab = 1; }
            else careerAbandonArmed = Time.unscaledTime;
            BuildCareer();
        }, size: 16, store: careerKeep);

        float ex = 1320;
        Heading(root, "THE WAR", ex, y, Amber);
        float cy = 140;
        foreach (var (country, ours) in new[] { (s.Country, true), (s.Enemy, false) })
        {
            FlagImage(root, country, ex, cy, 150, 100);
            Fill(root, ex, cy + 100, 150, 5, Swatch(country.MapColour));
            Text(root, country.Name, ex + 170, cy, 390, 44, 30, Ink, TextAlignmentOptions.Left, bold: true);
            int count = ours ? held : s.Sectors.Count - held;
            Text(root, (ours ? "Your company's country\n" : $"The enemy, designs from {(s.EnemyFaction.Length > 0 ? s.EnemyFaction : "the base game")}\n")
                + $"{count} sector{(count == 1 ? "" : "s")}, capital {s.Sectors[ours ? s.Home : s.EnemyCapital].Name}"
                + (ours ? "" : $"\nTechnology of {CareerRules.EnemyDate(s, Career.Tech):MMMM yyyy}"), ex + 170, cy + 46, 390, 90, 17, Dim, TextAlignmentOptions.TopLeft);
            cy += 190;
        }
    }

    static (string Id, int Seed, byte[] Regions)? careerRegions;
    static Texture2D? careerMapTexture;
    static Sprite? careerMapSprite;

    static void CareerMapTab(Transform root, CareerSave s)
    {
        int n = s.Sectors.Count;
        bool enemyDue = CareerRules.Due(s, weAttack: false), ourDue = CareerRules.Due(s, weAttack: true);
        if (careerPicked < 0 || careerPicked >= n) careerPicked = enemyDue ? s.EnemyTarget : ourDue ? s.OurTarget : s.Home;
        if (careerRegions is not { } known || known.Id != s.Id || known.Seed != s.MapSeed)
            careerRegions = known = (s.Id, s.MapSeed, CareerMap.Regions(s.MapSeed, s.Sectors.Select(x => (x.X, x.Y)).ToList()));
        var regions = known.Regions;
        var rgba = CareerMap.Picture(s.MapSeed, regions, s.Sectors.Select(x => x.Ours).ToList(), s.Country.Colour(), s.Enemy.Colour(), careerPicked, enemyDue ? s.EnemyTarget : -1);
        if (careerMapTexture == null || careerMapSprite == null)
        {
            careerMapTexture = new Texture2D(CareerMap.Width, CareerMap.Height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            careerMapSprite = Sprite.Create(careerMapTexture, new Rect(0, 0, CareerMap.Width, CareerMap.Height), new Vector2(0.5f, 0.5f));
        }
        careerMapTexture.LoadRawTextureData(rgba);
        careerMapTexture.Apply(false);
        var map = Node("World map", root, 0, MapTop, MapWidth, MapHeight);
        var picture = map.gameObject.AddComponent<Image>();
        picture.sprite = careerMapSprite;
        // A click on the map picks the region under it.
        Click(map.gameObject, picture, () =>
        {
            if (Mouse.current == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(map, Mouse.current.position.ReadValue(), null, out var local)) return;
            int px = (int)(local.x / MapWidth * CareerMap.Width), py = (int)(-local.y / MapHeight * CareerMap.Height);
            if (px < 0 || py < 0 || px >= CareerMap.Width || py >= CareerMap.Height || regions[py * CareerMap.Width + px] >= n) return;
            careerPicked = regions[py * CareerMap.Width + px];
            BuildCareer();
        }, careerKeep);
        map.GetComponent<Button>().transition = Selectable.Transition.None;

        for (int i = 0; i < n; i++)
        {
            var sector = s.Sectors[i];
            int index = i;
            bool capital = i == s.Home || i == s.EnemyCapital, picked = i == careerPicked;
            string name = capital ? sector.Name.ToUpperInvariant() : sector.Name;
            float w = 26 + name.Length * (capital ? 11 : 9.5f) + (capital ? 16 : 0);
            var pill = Node("Sector " + sector.Name, root, sector.X * MapWidth - w / 2, MapTop + sector.Y * MapHeight - 14, w, 28);
            var image = pill.gameObject.AddComponent<Image>();
            image.color = picked ? Amber : i == s.EnemyTarget && enemyDue ? Red : new Color(0.04f, 0.05f, 0.06f, 0.8f);
            Click(pill.gameObject, image, () => { careerPicked = index; BuildCareer(); }, careerKeep);
            if (capital) Fill(pill, 9, 10, 8, 8, picked ? Dark : Amber);
            var label = Text(pill, name, capital ? 16 : 0, 0, w - (capital ? 16 : 0), 28, 15, picked ? Dark : Ink, TextAlignmentOptions.Center, bold: capital || picked);
            label.enableWordWrapping = false; label.overflowMode = TextOverflowModes.Overflow;
            if (!picked && i == s.OurTarget && ourDue) Fill(pill, 0, 24, w, 4, Amber); // our army's attack this week
        }

        // The key, over the map's corner.
        float ky = MapTop + 16;
        foreach (var (country, count) in new[] { (s.Country, s.Sectors.Count(x => x.Ours)), (s.Enemy, s.Sectors.Count(x => !x.Ours)) })
        {
            Fill(root, 16, ky, 300, 40, new Color(0.04f, 0.05f, 0.06f, 0.8f));
            Fill(root, 16, ky, 6, 40, Swatch(country.MapColour));
            FlagImage(root, country, 32, ky + 8, 36, 24);
            Text(root, $"{country.Name}  ·  {count}", 78, ky, 230, 40, 17, Ink, TextAlignmentOptions.Left, bold: true);
            ky += 46;
        }

        // The picked sector.
        float x = 1484, y = 82, width = 412;
        Fill(root, MapWidth, MapTop, 1920 - MapWidth, MapHeight, Bar);
        var at = s.Sectors[careerPicked];
        var owner = at.Ours ? s.Country : s.Enemy;
        var splash = Node("Picture", root, x, y, width, 232).gameObject.AddComponent<Image>();
        splash.raycastTarget = false;
        if (Splash(at.Map) is { } sprite) splash.sprite = sprite; else splash.color = Card;
        Fill(root, x, y + 232, width, 6, Swatch(owner.MapColour));
        Text(root, at.Name.ToUpperInvariant(), x, y + 250, width, 40, 30, Ink, TextAlignmentOptions.Left, bold: true).characterSpacing = 3;
        FlagImage(root, owner, x, y + 300, 42, 28);
        Text(root, owner.Name + (careerPicked == s.Home || careerPicked == s.EnemyCapital ? "  ·  CAPITAL" : ""), x + 54, y + 296, width - 54, 36, 20, Ink, TextAlignmentOptions.Left, bold: true);
        Text(root, $"Battle map: {at.Map}\nBorders {string.Join(", ", at.Borders.Select(b => s.Sectors[b].Name))}", x, y + 342, width, 84, 17, Dim, TextAlignmentOptions.TopLeft);
        float ay = y + 436;
        bool? battle = enemyDue && careerPicked == s.EnemyTarget ? false : ourDue && careerPicked == s.OurTarget ? true : null; // this week's: our attack?
        if (s.Outcome.Length > 0)
            Text(root, s.Outcome == "won" ? "The war is won." : "The war is lost.", x, ay, width, 40, 22, s.Outcome == "won" ? Amber : Red, TextAlignmentOptions.Left, bold: true);
        else if (battle is { } weAttack)
        {
            Fill(root, x, ay, width, 34, weAttack ? Amber : Red);
            Text(root, weAttack ? "OUR ARMY ATTACKS THIS WEEK" : "THE ENEMY ATTACKS THIS WEEK", x, ay, width, 34, 16, weAttack ? Dark : Ink, TextAlignmentOptions.Center, bold: true).characterSpacing = 4;
            Btn(root, "FIGHT IT NOW · AUTO-RESOLVE", x, ay + 44, width, 56, () => { Career.Resolve(weAttack); BuildCareer(); }, size: 18, store: careerKeep);
        }
        else
            Text(root, at.Borders.Any(b => s.Sectors[b].Ours != at.Ours) ? "On the front line." : at.Ours ? "Behind our lines." : "Behind enemy lines.",
                x, ay, width, 56, 19, Ink, TextAlignmentOptions.Left);
        Text(root, "The armies choose their battles. Battles left at the week's end are auto-resolved; playing them yourself comes next.",
            x, ay + 108, width, 48, 14, Dim, TextAlignmentOptions.TopLeft);

        Text(root, "THIS WEEK", x, y + 600, width, 24, 15, Amber, TextAlignmentOptions.Left, bold: true).characterSpacing = 6;
        string week = s.Outcome == "won" ? $"{s.Country.Name} has taken the enemy capital." : s.Outcome == "lost" ? $"{s.Country.Name}'s capital has fallen."
            : (enemyDue ? $"The enemy attacks {s.Sectors[s.EnemyTarget].Name}. " : "")
              + (ourDue ? $"Our army attacks {s.Sectors[s.OurTarget].Name}." : "")
              + (!enemyDue && !ourDue ? "No battles left this week." : "");
        Text(root, week + (Career.Report.Length > 0 ? "\n\n" + Career.Report : ""), x, y + 630, width, 330, 17, Ink, TextAlignmentOptions.TopLeft);
    }

    static string DateLabel(DateTime d) => d.Month == 1 && d.Day == 1 ? d.Year.ToString() : d.ToString("MMM yyyy");

    static void CareerResearchTab(Transform root, CareerSave s)
    {
        var tech = Career.Tech;
        var buildable = tech.Buildable(s.Research);
        var enemyDate = CareerRules.EnemyDate(s, tech);
        Heading(root, "RESEARCH", 40, 84, Amber);
        Text(root, $"Your designs can be dated up to {(buildable == DateTime.MaxValue ? "any date" : buildable.ToString("d MMM yyyy"))}. "
            + "Click a line's next step to research it: one project a line, paid when it starts.", 40, 118, 1840, 26, 17, Dim, TextAlignmentOptions.Left);
        // A column for the start and each later step's date.
        var dates = CareerTech.Lines.SelectMany(l => tech.Steps[l]).Where(d => d > s.Start).Distinct().OrderBy(d => d).ToList();
        int columns = dates.Count + 1, enemyColumn = dates.FindLastIndex(d => d <= enemyDate) + 1;
        float x0 = 250, column = (1920 - x0 - 30) / columns, boxW = Math.Min(170, column - 16), boxH = 112;
        for (int c = 0; c < columns; c++)
        {
            Fill(root, x0 + c * column + column / 2, 210, 1, 820, Grid);
            Text(root, c == 0 ? $"START {s.Start:yyyy}" : DateLabel(dates[c - 1]), x0 + c * column, 160, column, 26, 17, Ink, TextAlignmentOptions.Center, bold: true);
            if (c == enemyColumn) Text(root, "ENEMY TECH", x0 + c * column, 186, column, 20, 13, Red, TextAlignmentOptions.Center, bold: true).characterSpacing = 3;
        }
        float y = 226;
        foreach (var line in CareerTech.Lines)
        {
            var steps = tech.Steps[line];
            int have = s.Research.TryGetValue(line, out int r) ? r : -1;
            var project = s.Projects.FirstOrDefault(p => p.Line == line);
            Text(root, line.ToUpperInvariant(), 40, y, 200, boxH, 17, Ink, TextAlignmentOptions.Left, bold: true).characterSpacing = 3;
            float? lastRight = null;
            for (int k = Math.Max(0, tech.StepAt(line, s.Start)); k < steps.Length; k++)
            {
                int c = steps[k] <= s.Start ? 0 : dates.IndexOf(steps[k]) + 1;
                float bx = x0 + c * column + (column - boxW) / 2;
                if (lastRight is { } from) Fill(root, from, y + boxH / 2 - 2, bx - from, 4, k <= have ? Amber : ButtonColour);
                lastRight = bx + boxW;
                bool done = k <= have, going = project?.Step == k, next = project == null && k == have + 1 && s.Outcome.Length == 0;
                var box = Node("Step", root, bx, y, boxW, boxH);
                var image = box.gameObject.AddComponent<Image>();
                image.color = done ? Amber : going ? CardPicked : next ? ButtonColour : Card;
                var ink = done ? Dark : next || going ? Ink : Dim;
                Text(box, DateLabel(steps[k]), 10, 8, boxW - 20, 26, 19, ink, TextAlignmentOptions.Left, bold: true);
                Text(box, tech.Labels[line][k], 10, 36, boxW - 20, 40, 14, ink, TextAlignmentOptions.TopLeft);
                var (cost, weeks) = CareerTech.Price(k);
                string status = done ? "RESEARCHED" : going ? $"{project!.WeeksLeft} WEEK{(project.WeeksLeft == 1 ? "" : "S")} LEFT" : next ? $"{cost:N0} · {weeks} WK" : "";
                Text(box, status, 10, boxH - 30, boxW - 20, 22, 13, ink, TextAlignmentOptions.Left, bold: true).characterSpacing = 2;
                if (!next) continue;
                Fill(box, 0, boxH - 3, boxW, 3, Amber);
                string l = line;
                Click(box.gameObject, image, () => { Career.Research(l); BuildCareer(); }, careerKeep);
            }
            y += 160;
        }
        if (Career.Report.Length > 0) Text(root, Career.Report, 40, 1036, 1840, 30, 17, Ink, TextAlignmentOptions.Left);
    }

    static void CareerDesignsTab(Transform root, CareerSave s)
    {
        Heading(root, "YOUR DESIGNS IN SERVICE", 40, 84, Amber);
        Text(root, s.Service.Count == 0 ? $"{s.Country.Name}'s army fields none of your designs yet. Deliver a contract to put one into service."
            : $"{s.Country.Name}'s army fields these: its battles draw their tanks from them, and it orders more each week.", 40, 118, 1840, 26, 17, Dim, TextAlignmentOptions.Left);
        // shortcut: the first 12 only; a long service list needs scrolling
        for (int i = 0; i < Math.Min(12, s.Service.Count); i++)
        {
            var d = s.Service[i];
            var card = Node("Design", root, 40 + i % 4 * 465, 160 + i / 4 * 210, 445, 190);
            card.gameObject.AddComponent<Image>().color = Card;
            Fill(card, 0, 0, 6, 190, Swatch(s.Company.MapColour));
            Text(card, d.Name, 22, 14, 400, 34, 24, Ink, TextAlignmentOptions.Left, bold: true);
            var f = Career.Facts(d.Path);
            Text(card, f == null ? "Its blueprint can't be read." : $"{f.Mass / 1000:0.#} t  ·  {(f.MainGun > 0 ? f.MainGun + " mm gun" : "no gun")}  ·  crew {f.Crew}\nDated {f.Date:d MMM yyyy}",
                22, 58, 400, 60, 18, Ink, TextAlignmentOptions.TopLeft);
            Text(card, $"COST {d.Cost:N0}", 22, 146, 400, 28, 16, Amber, TextAlignmentOptions.Left, bold: true).characterSpacing = 3;
        }
        var enemy = Career.EnemyDesigns(s);
        Heading(root, $"{s.Enemy.Name.ToUpperInvariant()} FIELDS", 40, 820, Red);
        Text(root, enemy.Count == 0 ? "Nothing yet: none of its designs is as old as its technology."
            : string.Join("   ·   ", enemy.Select(e => e.Name).Take(24)), 40, 860, 1840, 150, 18, Ink, TextAlignmentOptions.TopLeft);
    }

    static void CareerContractsTab(Transform root, CareerSave s)
    {
        Heading(root, "CONTRACTS", 40, 84, Amber);
        Text(root, $"{s.Country.Name}'s army wants these, new ones each week. A delivered design is paid for and goes into service. Designing for a contract comes next.",
            40, 118, 1840, 26, 17, Dim, TextAlignmentOptions.Left);
        if (s.Contracts.Count == 0) Text(root, "No contracts on offer this week.", 40, 170, 1000, 30, 20, Ink, TextAlignmentOptions.Left);
        for (int i = 0; i < Math.Min(3, s.Contracts.Count); i++)
        {
            var c = s.Contracts[i];
            var card = Node("Contract", root, 40 + i * 620, 170, 600, 420);
            card.gameObject.AddComponent<Image>().color = Card;
            Fill(card, 0, 0, 600, 6, Amber);
            Text(card, c.Title.ToUpperInvariant(), 28, 26, 544, 40, 30, Ink, TextAlignmentOptions.Left, bold: true).characterSpacing = 4;
            Text(card, $"PAYS {c.Pay:N0}  ·  +{c.Reputation} REPUTATION", 28, 72, 544, 28, 18, Amber, TextAlignmentOptions.Left, bold: true).characterSpacing = 2;
            string[] rows =
            {
                "Weight", $"up to {c.MaxMass / 1000f:0.#} t", "Top speed", $"at least {c.MinSpeed} km/h", "Main gun", c.MinGun > 0 ? $"at least {c.MinGun} mm" : "any",
                "Crew", $"up to {c.MaxCrew}", "Cost", $"up to {c.MaxCost:N0}",
            };
            for (int k = 0; k < rows.Length; k += 2)
            {
                float ry = 124 + k / 2 * 44;
                Fill(card, 28, ry + 40, 544, 1, Grid);
                Text(card, rows[k], 28, ry, 200, 40, 19, Dim, TextAlignmentOptions.Left);
                Text(card, rows[k + 1], 228, ry, 344, 40, 19, Ink, TextAlignmentOptions.Right, bold: true);
            }
            Text(card, $"{c.WeeksLeft} week{(c.WeeksLeft == 1 ? "" : "s")} left on offer", 28, 366, 544, 30, 16, Dim, TextAlignmentOptions.Left);
        }
    }

    // ---------- flags ----------

    static readonly Dictionary<string, Sprite> careerFlags = new();

    static void FlagImage(Transform parent, CareerBanner c, float x, float y, float width, float height)
    {
        string key = $"{c.Flag}:{string.Join(",", c.Colours)}";
        if (!careerFlags.TryGetValue(key, out var sprite) || sprite == null)
        {
            var texture = new Texture2D(150, 100, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            texture.LoadRawTextureData(c.FlagPicture(150, 100));
            texture.Apply(false);
            careerFlags[key] = sprite = Sprite.Create(texture, new Rect(0, 0, 150, 100), new Vector2(0.5f, 0.5f));
        }
        var image = Node("Flag", parent, x, y, width, height).gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.raycastTarget = false;
    }

    /// Flags made while picking colours pile up: dropped before a rebuild, when nothing shows them any more.
    static void ForgetFlags()
    {
        foreach (var sprite in careerFlags.Values)
            if (sprite != null) { UnityEngine.Object.Destroy(sprite.texture); UnityEngine.Object.Destroy(sprite); }
        careerFlags.Clear();
    }
}
