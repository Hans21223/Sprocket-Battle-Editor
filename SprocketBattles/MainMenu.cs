using System.Text.Json;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SprocketBattles;

/// The Battle Editor's own menu, over the game's main menu: your saved battles as cards on the left (wheel scrolls),
/// the picked one on the right with its map, tanks, mission and cinematic, and Edit / Play / Duplicate / Delete; New
/// battle picks a map from the game's custom battle maps. Built from the game's own UI parts (uGUI, its font) in a look
/// of its own: a dark map table with a faint grid and amber markings.
internal static partial class MainMenu
{
    static TMP_FontAsset? font;
    static readonly List<UnityAction> keep = new();
    static readonly List<UnityAction<string>> keepText = new();
    static List<(string Path, BattleFile Battle)> battles = new();
    static int picked;
    static bool choosingMap, deleteArmed;
    static string note = "";
    static float noteUntil;
    static readonly Dictionary<string, Sprite?> splashes = new();

    // The look.
    static readonly Color Back = new(0.05f, 0.055f, 0.045f, 0.985f), Grid = new(1, 1, 1, 0.03f), Bar = new(0.1f, 0.105f, 0.08f, 1),
        Card = new(0.12f, 0.125f, 0.1f, 1), CardPicked = new(0.2f, 0.18f, 0.1f, 1), Amber = new(0.96f, 0.68f, 0.22f, 1),
        Ink = new(0.92f, 0.91f, 0.86f, 1), Dim = new(0.6f, 0.61f, 0.56f, 1), Dark = new(0.08f, 0.07f, 0.04f, 1),
        ButtonColour = new(0.17f, 0.175f, 0.14f, 1), Blue = new(0.3f, 0.5f, 0.95f, 1), Red = new(0.9f, 0.32f, 0.27f, 1);

    internal static bool IsOpen => menuOpen || careerOpen;

    internal static void Open()
    {
        font ??= TMP_Settings.defaultFontAsset ?? UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>()?.font;
        battles = Files.SavedBattles();
        picked = Math.Clamp(picked, 0, Math.Max(0, battles.Count - 1));
        maps = null; // a map the Map Framework imported since the last opening shows too
        choosingMap = false;
        deleteArmed = false;
        menuOpen = true;
    }

    internal static void Close()
    {
        Menu.Cancel();
        CloseMenu();
    }

    static void CloseMenu()
    {
        menuOpen = false; importOpen = false; choosingMap = false;
        CloseCareer();
        Ui.CloseDropdown();
        keep.Clear(); keepText.Clear();
    }

    // ---------- while a battle starts ----------

    static GameObject? cover;

    /// A battle starting behind the menu: the menu closed (its scene gone before the battle loads) and a plain cover
    /// over the game's Custom Battle screen while it's filled in and started.
    internal static void Cover(string text)
    {
        CloseMenu();
        Uncover();
        cover = new GameObject("Battle Editor cover", new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<RectTransform>() }));
        var c = cover.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 31000;
        var scaler = cover.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution = new Vector2(1920, 1080); scaler.matchWidthOrHeight = 0.5f;
        cover.AddComponent<GraphicRaycaster>();
        var back = Node("Back", cover.transform, 0, 0, 0, 0);
        back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.sizeDelta = Vector2.zero;
        back.gameObject.AddComponent<Image>().color = Color.black; // and it takes the clicks
        Text(cover.transform, text, 0, 500, 1920, 60, 30, Ink, TextAlignmentOptions.Center);
    }

    internal static void Uncover()
    {
        if (cover != null) UnityEngine.Object.Destroy(cover);
        cover = null;
    }

    /// The menu out of the way of the game's Custom Battle screen, shown as it is for the player to pick tanks on.
    internal static void Hide() => CloseMenu();

    // ---------- the player picking their tanks on the game's screen ----------

    static GameObject? picker;
    static UnityAction? pickerClick;
    static RectTransform? pickerButton;
    static TextMeshProUGUI? pickerStatus;

    /// Over the game's Custom Battle screen while the player picks their tanks: a Start battle button on the screen's
    /// own start (that one would start the battle without its tanks placed or its mission) and a line above it on what
    /// is picked, and what's wrong. Placed in screen pixels each frame, over where the game's button is (PlacePicker).
    internal static void ShowPicker(Action start)
    {
        if (picker != null) return;
        font ??= TMP_Settings.defaultFontAsset ?? UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>()?.font;
        picker = new GameObject("Battle Editor picks", new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<RectTransform>() }));
        var c = picker.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 31000;
        picker.AddComponent<GraphicRaycaster>();
        pickerButton = Node("Start battle", picker.transform, 0, 0, 200, 60);
        pickerButton.anchorMin = pickerButton.anchorMax = pickerButton.pivot = Vector2.zero;
        var image = pickerButton.gameObject.AddComponent<Image>();
        image.color = Amber;
        var button = pickerButton.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        // Held here, not in the menu's list (cleared when the menu closes, which it is while this shows).
        pickerClick = DelegateSupport.ConvertDelegate<UnityAction>(new Action(() => Guard.Run("Battle Editor picks", start)))!;
        button.onClick.AddListener(pickerClick);
        var label = Text(pickerButton, "START BATTLE", 0, 0, 200, 60, 22, Dark, TextAlignmentOptions.Center, bold: true);
        label.rectTransform.anchorMin = Vector2.zero; label.rectTransform.anchorMax = Vector2.one; label.rectTransform.sizeDelta = Vector2.zero;
        label.rectTransform.anchoredPosition = Vector2.zero;
        label.enableWordWrapping = false; label.fontSizeMin = 14; label.fontSizeMax = 22; label.enableAutoSizing = true;
        pickerStatus = Text(picker.transform, "", 0, 0, 900, 90, 20, Ink, TextAlignmentOptions.BottomRight);
        pickerStatus.rectTransform.anchorMin = pickerStatus.rectTransform.anchorMax = pickerStatus.rectTransform.pivot = Vector2.zero;
        pickerStatus.outlineWidth = 0.2f; pickerStatus.outlineColor = Color.black;
        CreatePickerEditButton();
    }

    /// The button over the game's start (its screen corners: bottom left, top right), the status line over it.
    internal static void PlacePicker(Vector2 low, Vector2 high, string status, bool wrong)
    {
        if (pickerButton == null || pickerStatus == null) return;
        float width = Math.Max(220, high.x - low.x), height = Math.Max(38, high.y - low.y);
        var left = new Vector2(high.x - width, low.y);
        pickerButton.anchoredPosition = left;
        pickerButton.sizeDelta = new Vector2(width, height);
        pickerStatus.rectTransform.anchoredPosition = new Vector2(high.x - 900, high.y + 8);
        pickerStatus.text = status;
        pickerStatus.color = wrong ? new Color(1f, 0.55f, 0.4f) : Ink;
        if (pickerEditButton != null)
        {
            pickerEditButton.anchoredPosition = new Vector2(left.x, high.y + 110);
            pickerEditButton.sizeDelta = new Vector2(width, 44);
        }
    }

    internal static void HidePicker()
    {
        if (picker != null) UnityEngine.Object.Destroy(picker);
        picker = null; pickerButton = null; pickerStatus = null;
        pickerEditButton = null; pickerEditClick = null;
    }

    /// A message on the menu (opened again if it was closed: a battle that couldn't start).
    internal static void Tell(string text)
    {
        note = text; noteUntil = Time.unscaledTime + 8;
        if (!IsOpen) Open();
    }

    /// Every frame: Esc closes the open dialog, the map picker, then the menu (typing and lists take their own Esc).
    internal static void Update()
    {
        if (CareerScreenUpdate() || !menuOpen) return;
        if (Keyboard.current is { } keys && keys.escapeKey.wasPressedThisFrame && !Ui.Busy)
        {
            if (importOpen) importOpen = false;
            else if (choosingMap) choosingMap = false;
            else Close();
        }
    }

    /// A rule as a sentence: "After 30 s: message "The battle begins."".
    static string Sentence(Rule r, MissionData m)
    {
        string Z(string? id) => m.Zones.FirstOrDefault(z => z.Id == id) is { } z ? Mission.Name(z) : "?";
        string when = When(r, m);
        var a = r.Then;
        string then = a.Do switch
        {
            "message" => $"\"{a.Text}\"",
            "victory" => "VICTORY" + (a.Text.Length > 0 ? $": {a.Text}" : ""),
            "defeat" => "DEFEAT" + (a.Text.Length > 0 ? $": {a.Text}" : ""),
            "artillery" => $"{a.Shells} {Mission.Calibre(a.Power)} mm shells on {Z(a.Zone)} over {a.Seconds:0} s",
            "reserves" => $"team {a.Team + 1}'s reserves arrive",
            "teamTo" => $"team {a.Team + 1} drives to {Z(a.Zone)}",
            "unitTo" => $"{a.Unit} drives to {Z(a.Zone)}",
            _ => a.Do,
        };
        return $"{when}:  {then}";
    }

    static string When(Rule r, MissionData m)
    {
        string Z(string? id) => m.Zones.FirstOrDefault(z => z.Id == id) is { } z ? Mission.Name(z) : "?";
        return r.When switch
        {
            "time" => $"After {r.Seconds:0} s",
            "destroyed" => $"When {r.Unit} is destroyed",
            "wipedOut" => $"When team {r.Team + 1} is wiped out",
            "losses" => $"When team {r.Team + 1} has lost {r.Count}",
            "teamEnters" => $"When team {r.Team + 1} enters {Z(r.Zone)}",
            "unitEnters" => $"When {r.Unit} enters {Z(r.Zone)}",
            "holds" => $"When team {r.Team + 1} holds {Z(r.Zone)} for {r.Seconds:0} s",
            _ => r.When,
        };
    }

    /// A rule's condition as an objective: "Team 1 holds the hill for 30 s".
    static string Condition(Rule r, MissionData m)
    {
        var when = When(r, m);
        if (when.StartsWith("When ")) when = when[5..];
        return when.Length > 0 ? char.ToUpperInvariant(when[0]) + when[1..] : when;
    }

    /// The game's custom battle maps (its scenario configs that are deathmatches), in its order, with their pictures
    /// (custom battle and scenario) and how many tanks a side they take.
    internal static int PlayerSpawnCapacity(string map) => MapList().FirstOrDefault(m => m.Map == map).Spawns;
    internal static int EnemySpawnCapacity(string map)
    { _ = MapList(); return enemySpawnCapacities.GetValueOrDefault(map); }
    internal static List<(string Path, string Name)> GauntletDesigns(GauntletSettings settings) =>
        RandomDesigns(Math.Clamp(Array.IndexOf(QuickPools, settings.Pool), 0, QuickPools.Length - 1), null, settings.EnemyFaction);

    static List<(string Map, string Splash, string ScenarioSplash, int Spawns)> MapList()
    {
        if (maps != null) return maps;
        var list = new List<(int Order, string Map, string Splash, string ScenarioSplash, int Spawns)>();
        // The game's own list (so maps a mod like the Map Framework adds are in it); its config files if that fails. Only
        // the custom battle maps: Ambush has a setup in its scene, but without the Map Framework's repair the game's start
        // throws on it and the battle never leaves the loading screen.
        try
        {
            var defined = Sprocket.UI.ScenarioLoader.GetScenarioDefinitions(System.IO.Path.Combine(Application.streamingAssetsPath, "Scenarios", "Configs"));
            for (int i = 0; i < defined.Length; i++)
                if (defined[i]?.Config is { Deathmatch: true } c)
                {
                    list.Add((c.Order, c.Identifier, c.CustomBattleSplashPath ?? "", c.ScenarioSplashPath ?? "",
                              c.TeamSpawnsSupported is { Length: > 0 } s ? s[0] : 0));
                    enemySpawnCapacities[c.Identifier] = c.TeamSpawnsSupported is { Length: > 1 } e ? e[1] : 0;
                }
        }
        catch (Exception ex) { Trace.Write($"menu: the game's map list couldn't be read ({ex.Message}); reading its files"); list.Clear(); enemySpawnCapacities.Clear(); }
        if (list.Count == 0)
            try
            {
                var dir = System.IO.Path.Combine(Application.streamingAssetsPath, "Scenarios", "Configs");
                foreach (var f in Directory.GetFiles(dir, "*.json"))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("Deathmatch", out var d) || !d.GetBoolean()) continue;
                    string Text(string key) => r.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
                    int spawns = r.TryGetProperty("TeamSpawnsSupported", out var s) && s.GetArrayLength() > 0 ? s[0].GetInt32() : 0;
                    list.Add((r.GetProperty("Order").GetInt32(), Text("Identifier"), Text("CustomBattleSplashPath"), Text("ScenarioSplashPath"), spawns));
                    enemySpawnCapacities[Text("Identifier")] = s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 1 ? s[1].GetInt32() : 0;
                }
            }
            catch (Exception ex) { Trace.Write($"menu: couldn't read the maps: {ex.Message}"); return new(); }
        return maps = list.OrderBy(m => m.Order).Select(m => (m.Map, m.Splash, m.ScenarioSplash, m.Spawns)).ToList();
    }

    // Read again whenever the map picker opens: Map Framework can finish importing a map at any time.
    static List<(string Map, string Splash, string ScenarioSplash, int Spawns)>? maps;
    static readonly Dictionary<string, int> enemySpawnCapacities = new(StringComparer.Ordinal);

    // ---------- doing ----------

    static void Start(BattleFile b, bool play)
    {
        if (Menu.Busy) return; // already starting one
        if (!play && b.Locked) { Tell($"{b.Name} was shared locked by its maker: it can be played, not edited."); return; }
        if (play)
        {
            for (int t = 0; t < 2; t++)
                if (!b.Units.Any(u => u.Team == t && !u.Reserve))
                { Tell($"{(b.FreeForAll ? "Spawn group" : "Team")} {t + 1} has no tanks on the map at the start. Place a tank in each loading group before playing."); return; }
        }
        if (string.IsNullOrEmpty(b.Map)) { Tell("This battle has no map."); return; }
        if (MapList().Count > 0 && !MapList().Any(m => string.Equals(m.Map, b.Map, StringComparison.OrdinalIgnoreCase)))
        { Tell($"{b.Map} isn't one of the game's custom battle maps, so a battle can't start there."); return; }
        Menu.Launch(b.Map, b, play);
    }

    static string UniqueName(string name)
    {
        string candidate = name;
        for (int n = 2; File.Exists(Files.BattlePath(candidate)); n++) candidate = $"{name} {n}";
        return candidate;
    }

    static void Duplicate(BattleFile b)
    {
        var copy = BattleFile.FromJson(b.ToJson());
        copy.Name = UniqueName(b.Name + " copy");
        Directory.CreateDirectory(Files.Battles);
        SavedFiles.Write(Files.BattlePath(copy.Name), copy.ToJson(), overwrite: false);
        picked = 0;
        Open();
    }

    // Import a shared battle's dropdown: the shared battles found when it opened.
    static bool importOpen;
    static List<string>? sharedZips;

    /// A battle written as one zip to send (its designs and decal pictures in it), its folder opened.
    static void Share(BattleFile b, bool locked)
    {
        try
        {
            var zip = Sharing.Export(b, Files.Root, Files.Shared, locked);
            Trace.Write($"menu: shared '{b.Name}'{(locked ? " locked" : "")} as {zip} ({new FileInfo(zip).Length / 1024} KB)");
            Tell($"Shared{(locked ? " locked (others can play it, not edit it)" : "")} as \"{Path.GetFileName(zip)}\" in My Games\\Sprocket\\Battles\\Shared (opened): send that file.");
            OpenFolder(Files.Shared);
        }
        catch (Exception ex) { Trace.Write($"menu: sharing '{b.Name}' failed: {ex}"); Tell($"Couldn't share it: {ex.Message}"); }
    }

    /// A shared battle put in (Sharing.Import), then the list shown with it at the top.
    static void Import(string zip)
    {
        try
        {
            var (battle, path, added, reused) = Sharing.Import(zip, Files.Root, Files.BattlePath);
            Trace.Write($"menu: put in {zip} as {path}: {added} designs added, {reused} already there");
            importOpen = false; sharedZips = null; picked = 0;
            Open();
            Tell($"{battle.Name} is in your battles. " +
                 (added > 0 ? $"{added} of its designs went into the {Sharing.Faction} faction." : "Its designs were already there."));
        }
        catch (Exception ex) { Trace.Write($"menu: putting in {zip} failed: {ex}"); Tell($"Couldn't put it in: {ex.Message}"); }
    }

    static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        Application.OpenURL(new Uri(dir + Path.DirectorySeparatorChar).AbsoluteUri);
    }

    static void Rename(string path, BattleFile b, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == b.Name) return;
        var to = Files.BattlePath(name);
        if (File.Exists(to)) { Tell($"There's already a battle named {name}."); return; }
        b.Name = name;
        try { SavedFiles.Write(to, b.ToJson(), overwrite: false); File.Delete(path); }
        catch (Exception ex) { Tell($"Couldn't rename it: {ex.Message}"); return; }
        picked = 0;
        Open();
    }

    /// A map's picture from the game's own files (its custom battle splash), kept once loaded.
    static Sprite? Splash(string map, string? relative = null)
    {
        // A known miss (null) stays one; a picture unloaded with a scene (a dead object, not null) is loaded again.
        if (splashes.TryGetValue(map, out var known) && (known is null || known != null)) return known;
        Sprite? sprite = null;
        try
        {
            relative ??= MapList().FirstOrDefault(m => m.Map == map).Splash;
            var file = string.IsNullOrEmpty(relative) ? null : System.IO.Path.Combine(Application.streamingAssetsPath, relative.Replace('\\', System.IO.Path.DirectorySeparatorChar));
            if (file != null && File.Exists(file))
            {
                var texture = new Texture2D(2, 2);
                if (ImageConversion.LoadImage(texture, File.ReadAllBytes(file)))
                {
                    texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                    sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
                }
            }
        }
        catch (Exception ex) { Trace.Write($"menu: no picture for {map}: {ex.Message}"); }
        return splashes[map] = sprite;
    }

    // ---------- parts ----------

    static RectTransform Node(string name, Transform parent, float x, float y, float width, float height)
    {
        var go = new GameObject(name, new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<RectTransform>() }));
        var rect = go.GetComponent<RectTransform>(); rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y); rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    static void Fill(Transform parent, float x, float y, float width, float height, Color colour)
    {
        var image = Node("Fill", parent, x, y, width, height).gameObject.AddComponent<Image>();
        image.color = colour;
        image.raycastTarget = false;
    }

    static TextMeshProUGUI Text(Transform parent, string text, float x, float y, float width, float height, float size, Color colour,
                                TextAlignmentOptions align, bool bold = false)
    {
        var label = Node("Text", parent, x, y, width, height).gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font; label.fontSize = size; label.color = colour; label.raycastTarget = false;
        label.richText = false; label.enableWordWrapping = true; label.overflowMode = TextOverflowModes.Ellipsis;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.alignment = align;
        label.text = text;
        return label;
    }

    static void Click(GameObject o, Graphic graphic, Action act, List<UnityAction>? store = null)
    {
        var button = o.AddComponent<Button>();
        button.targetGraphic = graphic;
        var colours = button.colors;
        colours.highlightedColor = new Color(1.18f, 1.15f, 1.05f, 1); colours.pressedColor = new Color(0.8f, 0.78f, 0.7f, 1);
        colours.colorMultiplier = 1.2f;
        button.colors = colours;
        var callback = DelegateSupport.ConvertDelegate<UnityAction>(new Action(() => Guard.Run("Battle Editor menu", act)))!;
        (store ?? keep).Add(callback);
        button.onClick.AddListener(callback);
    }

    static void Btn(Transform parent, string text, float x, float y, float width, float height, Action act, bool primary = false, float size = 20,
        List<UnityAction>? store = null)
    {
        var rect = Node("Button " + text, parent, x, y, width, height);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = primary ? Amber : ButtonColour;
        Click(rect.gameObject, image, act, store);
        if (!primary) Fill(rect, 0, height - 3, width, 3, new Color(Amber.r, Amber.g, Amber.b, 0.6f));
        Text(rect, text, 0, 0, width, height, size, primary ? Dark : Ink, TextAlignmentOptions.Center, bold: true).characterSpacing = 4;
    }

    /// A text field (the game's own TextMeshPro input): `done` on Enter or leaving it (or on each change with keepOnChange).
    static void TextInput(Transform parent, string text, float x, float y, float width, float height, Action<string> done, bool keepOnChange = false,
        List<UnityAction<string>>? store = null)
    {
        var rect = Node("Text input", parent, x, y, width, height);
        var background = rect.gameObject.AddComponent<Image>();
        background.color = new Color(0.09f, 0.095f, 0.08f, 1);
        var field = rect.gameObject.AddComponent<TMP_InputField>();
        field.targetGraphic = background;
        var viewport = Node("Viewport", rect, 12, 6, width - 24, height - 12);
        viewport.gameObject.AddComponent<RectMask2D>();
        field.textViewport = viewport;
        var value = Text(viewport, "", 0, 0, width - 24, height - 12, 22, Ink, TextAlignmentOptions.Left);
        value.enableWordWrapping = false; value.overflowMode = TextOverflowModes.Overflow;
        field.textComponent = value;
        var hint = Text(viewport, "type a name", 0, 0, width - 24, height - 12, 22, Dim, TextAlignmentOptions.Left);
        field.placeholder = hint;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.SetTextWithoutNotify(text);
        Fill(rect, 0, height - 2, width, 2, Amber);
        var callback = DelegateSupport.ConvertDelegate<UnityAction<string>>(new Action<string>(v => Guard.Run("Battle Editor menu", () => done(v))))!;
        (store ?? keepText).Add(callback);
        if (keepOnChange) field.onValueChanged.AddListener(callback);
        else field.onEndEdit.AddListener(callback);
    }
}
