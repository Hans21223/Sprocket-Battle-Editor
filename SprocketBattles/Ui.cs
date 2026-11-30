using System.Globalization;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SprocketBattles;

/// The one UI kit behind every Battle Editor screen: the editor, the command view, the menu and Career. Screens are
/// written in the immediate style: each frame they call these to draw, and a uGUI overlay shows it. The game strips
/// IMGUI's colours and images, and IMGUI never hears the mouse in a battle, so input is read directly: what one frame
/// draws answers the next frame's clicks, wheel, drags and typing. Coordinates are logical pixels from the top left
/// (a 1080-pixel-high screen's size), so layouts look the same on every screen.
internal static class Ui
{
    // ---------- the look ----------
    // Near-black olive panels like the game's own, one amber accent (the Battle Editor menu's), team colours only for
    // teams, red only for what removes something.
    // The base game's own: near-black see-through panels, white text, grey hatched value bars, and the orange of its
    // small labels ("PLAYER", "Budget") as the one accent. Team colours only for teams, red only for removing.
    internal static readonly Color Back = new(0.02f, 0.022f, 0.021f, 0.9f), Raised = new(0.12f, 0.122f, 0.12f, 0.96f),
        Hover = new(0.2f, 0.202f, 0.198f, 1), Pressed = new(0.07f, 0.072f, 0.07f, 1), Edge = new(1, 1, 1, 0.1f),
        Field = new(0.2f, 0.2f, 0.2f, 0.92f), Ink = new(0.95f, 0.95f, 0.93f, 1), Dim = new(0.62f, 0.62f, 0.6f, 1),
        Faint = new(0.42f, 0.42f, 0.4f, 1), Amber = new(0.93f, 0.62f, 0.3f, 1), OnAmber = new(0.1f, 0.07f, 0.02f, 1),
        Danger = new(0.86f, 0.34f, 0.28f, 1), Blue = new(0.36f, 0.55f, 0.96f, 1), Red = new(0.9f, 0.36f, 0.3f, 1),
        Scrim = new(0, 0, 0, 0.5f), Clear = new(0, 0, 0, 0);
    internal const float Row = 30, Gap = 6, Pad = 12, Body = 15, Small = 13, Heading = 17, Big = 26;
    internal const TextAlignmentOptions Left = TextAlignmentOptions.Left, Center = TextAlignmentOptions.Center, Right = TextAlignmentOptions.Right;
    internal enum Look { Normal, Primary, Danger, Quiet }

    /// Screen pixels per logical pixel: the screen's height over 1080 (never below 1), times the player's UI scale.
    internal static float Scale { get; private set; } = 1;
    internal static float UserScale = 1;
    internal static float W => Screen.width / Scale;
    internal static float H => Screen.height / Scale;
    internal static Vector2 ToLogical(Vector2 screen) => new(screen.x / Scale, (Screen.height - screen.y) / Scale);

    // ---------- the overlay and its pooled pieces ----------

    static GameObject? root;
    static CanvasScaler? scaler;
    static TMP_FontAsset? font;
    static Sprite? round, ring, chevronDown, chevronRight, tick, cross, hatch, arrowLeft, arrowRight, eye, padlock;
    static TextMeshProUGUI? measure;
    static Il2CppSystem.Action<char>? textInput;
    static readonly Queue<char> chars = new();

    sealed class Piece { internal RectTransform R = null!; internal Image I = null!; internal Sprite? S; internal Color C; internal bool Blocks, On; }
    sealed class Txt
    {
        internal RectTransform R = null!; internal TextMeshProUGUI T = null!; internal bool On;
        internal string S = ""; internal float Size, Spacing; internal Color C; internal TextAlignmentOptions A; internal bool Bold, Wrap;
    }
    sealed class Pic { internal RectTransform R = null!; internal RawImage I = null!; internal bool On; }
    static readonly List<Piece> boxes = new();
    static readonly List<Txt> texts = new();
    static readonly List<Pic> pics = new();
    static int nBox, nText, nPic, order;

    static bool Ready()
    {
        if (root != null) return true;
        font ??= TMP_Settings.defaultFontAsset ?? UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>()?.font;
        if (font == null) return false;
        root = new GameObject("Battle Editor UI");
        UnityEngine.Object.DontDestroyOnLoad(root);
        var canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        scaler = root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        root.AddComponent<GraphicRaycaster>(); // panels keep the game's own menu under them from being clicked
        round = Shape(16, 6, (x, y) => 0.5f - RoundedBox(x, y, 16, 1)); // the game's corners are square
        ring = Shape(16, 6, (x, y) => 0.5f - Math.Abs(RoundedBox(x, y, 16, 1) + 0.75f) + 0.25f);
        hatch = Shape(8, 0, (x, y) => Math.Abs(((x + y) % 8) - 4) < 0.9f ? 1 : 0, repeat: true);
        arrowLeft = Shape(24, 0, (x, y) => Math.Min(Math.Min(x - 7, 17 - x), Math.Min(y - 12 + (x - 7) * 0.5f, 12 + (x - 7) * 0.5f - y)) + 0.5f);
        eye = Shape(24, 0, (x, y) => Math.Max(1.1f - Math.Abs((MathF.Sqrt((x - 12) * (x - 12) / 81f + (y - 12) * (y - 12) / 30f) - 1) * 5.5f),
            3.1f - MathF.Sqrt((x - 12) * (x - 12) + (y - 12) * (y - 12))));
        padlock = Shape(24, 0, (x, y) => Math.Max(Math.Min(Math.Min(x - 5.5f, 18.5f - x), Math.Min(y - 10.5f, 20.5f - y)) + 0.5f,
            y > 11 ? 0 : 1 - Math.Abs(MathF.Sqrt((x - 12) * (x - 12) + (y - 11) * (y - 11)) - 4.5f) / 1.1f));
        arrowRight = Shape(24, 0, (x, y) => Math.Min(Math.Min(x - 7, 17 - x), Math.Min(y - 12 + (17 - x) * 0.5f, 12 + (17 - x) * 0.5f - y)) + 0.5f);
        chevronDown = Shape(24, 0, (x, y) => 1.2f - Math.Min(Segment(x, y, 6, 9, 12, 15), Segment(x, y, 12, 15, 18, 9)));
        chevronRight = Shape(24, 0, (x, y) => 1.2f - Math.Min(Segment(x, y, 9, 6, 15, 12), Segment(x, y, 15, 12, 9, 18)));
        tick = Shape(24, 0, (x, y) => 1.4f - Math.Min(Segment(x, y, 5, 12.5f, 10, 17.5f), Segment(x, y, 10, 17.5f, 19.5f, 6.5f)));
        cross = Shape(24, 0, (x, y) => 1.2f - Math.Min(Segment(x, y, 7, 7, 17, 17), Segment(x, y, 17, 7, 7, 17)));
        // Text is measured on a live (invisible) label: an inactive one may never have set itself up.
        var probe = Node("Measure");
        measure = probe.gameObject.AddComponent<TextMeshProUGUI>();
        measure.font = font; measure.richText = false; measure.enableWordWrapping = false; measure.raycastTarget = false;
        measure.color = Clear; probe.sizeDelta = Vector2.zero;
        try
        {
            textInput = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<char>>(new Action<char>(c => { if (focus != null) chars.Enqueue(c); }));
            Keyboard.current?.add_onTextInput(textInput);
        }
        catch (Exception ex) { Trace.Write($"ui: typed text can't be read ({ex.Message}); text boxes take English letters only"); textInput = null; }
        return true;
    }

    /// A white shape, `size` texels square, for the pieces to tint: coverage from `alpha` (signed distance style),
    /// with `border` texels kept unstretched at each edge.
    static Sprite Shape(int size, float border, Func<float, float, float> alpha, bool repeat = false)
    {
        var bytes = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = (y * size + x) * 4;
                bytes[i] = bytes[i + 1] = bytes[i + 2] = 255;
                bytes[i + 3] = (byte)(Math.Clamp(alpha(x + 0.5f, size - y - 0.5f), 0, 1) * 255);
            }
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(bytes));
        texture.Apply(false);
        texture.hideFlags = HideFlags.DontUnloadUnusedAsset;
        var sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sprite;
    }

    /// Distance from (x, y) to the edge of a `size` square with corners rounded by `radius` (negative inside).
    static float RoundedBox(float x, float y, float size, float radius)
    {
        float h = size / 2f, qx = Math.Abs(x - h) - (h - radius), qy = Math.Abs(y - h) - (h - radius);
        return MathF.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    /// Distance from (x, y) to the segment (ax, ay)-(bx, by); y counts down from the top.
    static float Segment(float x, float y, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay, t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy), 0, 1);
        float ex = x - ax - t * dx, ey = y - ay - t * dy;
        return MathF.Sqrt(ex * ex + ey * ey);
    }

    static RectTransform Node(string name)
    {
        var go = new GameObject(name, new Il2CppReferenceArray<Il2CppSystem.Type>(new[] { Il2CppType.Of<RectTransform>() }));
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(root!.transform, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        return rect;
    }

    static void Place(RectTransform r, Rect a)
    {
        if (r.GetSiblingIndex() != order) r.SetSiblingIndex(order);
        order++;
        r.anchoredPosition = new Vector2(a.x, -a.y);
        r.sizeDelta = new Vector2(Math.Max(0, a.width), Math.Max(0, a.height));
    }

    // ---------- the frame ----------

    // What the last frame drew, for this frame's input.
    static readonly List<(Rect Area, Action Act)> clicks = new();
    static readonly List<Rect> blockers = new();
    static readonly List<(Rect Area, Action<int> By)> scrolls = new();
    static readonly List<(Rect Area, bool Vertical, Action<float> Set)> drags = new();
    static readonly List<(Rect Area, string Text)> tips = new();
    static readonly HashSet<string> fieldsDrawn = new();

    /// Start a frame's drawing (false: the game's font isn't loaded yet, so nothing can be drawn).
    internal static bool Begin()
    {
        if (!Ready()) return false;
        float scale = Math.Clamp(Screen.height / 1080f, 1f, 2.5f) * Math.Clamp(UserScale, 0.6f, 2f);
        if (Math.Abs(scale - Scale) > 0.001f || scaler!.scaleFactor != scale) { Scale = scale; scaler!.scaleFactor = scale; }
        nBox = nText = nPic = order = 0;
        clicks.Clear(); blockers.Clear(); scrolls.Clear(); drags.Clear(); tips.Clear(); fieldsDrawn.Clear();
        drop = null;
        return true;
    }

    /// Finish the frame: the open dropdown and the tooltip over everything, and every piece not drawn hidden.
    internal static void End()
    {
        if (root == null) return;
        Guard.Run("Battle Editor dropdown", DrawDrop);
        Guard.Run("Battle Editor tooltip", DrawTip);
        for (int i = nBox; i < boxes.Count; i++) if (boxes[i].On) { boxes[i].On = false; boxes[i].R.gameObject.SetActive(false); }
        for (int i = nText; i < texts.Count; i++) if (texts[i].On) { texts[i].On = false; texts[i].R.gameObject.SetActive(false); }
        for (int i = nPic; i < pics.Count; i++) if (pics[i].On) { pics[i].On = false; pics[i].R.gameObject.SetActive(false); }
        // A field whose screen closed is done (its value as typed).
        if (focus != null && !fieldsDrawn.Contains(focus)) Unfocus(commit: true);
    }

    /// Nothing drawn this frame (the screens are closed).
    internal static void Hide() { if (Begin()) End(); }

    // ---------- input, at the start of each frame (from Update) ----------

    /// The mouse in logical pixels from the top left; over one of last frame's panels; and whether this frame's left
    /// click was taken by the UI (the map must not act on it).
    internal static Vector2 Mouse { get; private set; }
    internal static bool Over { get; private set; }
    internal static bool Clicked { get; private set; }
    internal static bool Typing => focus != null;
    /// Typing or a dropdown list open, or this frame's keys went to one (Esc, Enter): the screens' own keys must wait.
    internal static bool Busy => focus != null || dropOpen != null || keysTaken == Time.frameCount;
    static int keysTaken = -1;

    static (Rect Area, bool Vertical, Action<float> Set)? dragging;

    internal static void Input()
    {
        Clicked = false;
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse == null) { Over = false; return; }
        Mouse = ToLogical(mouse.position.ReadValue());
        Over = blockers.Any(r => r.Contains(Mouse));
        if (focus != null) { keysTaken = Time.frameCount; Guard.Run("Battle Editor typing", TypeKeys); }
        else if (dropOpen != null && Keyboard.current?.escapeKey.wasPressedThisFrame == true) { keysTaken = Time.frameCount; dropOpen = null; }
        float wheel = mouse.scroll.ReadValue().y;
        if (wheel != 0)
            for (int i = scrolls.Count - 1; i >= 0; i--)
                if (scrolls[i].Area.Contains(Mouse)) { scrolls[i].By(Math.Sign(wheel)); break; }
        if (mouse.leftButton.wasPressedThisFrame)
        {
            bool inDrop = dropArea is { } area && area.Contains(Mouse);
            if (dropOpen != null && !inDrop && !(dropField is { } field && field.Contains(Mouse)))
            { dropOpen = null; Clicked = true; return; } // the first click away only closes the list
            if (focus != null && !(focusArea.Contains(Mouse))) Unfocus(commit: true);
            dragging = null;
            for (int i = drags.Count - 1; i >= 0; i--)
                if (drags[i].Area.Contains(Mouse)) { dragging = drags[i]; break; }
            if (dragging == null)
                for (int i = clicks.Count - 1; i >= 0; i--)
                    if (clicks[i].Area.Contains(Mouse)) { Clicked = true; clicks[i].Act(); break; }
            Clicked |= Over || dragging != null;
        }
        if (!mouse.leftButton.isPressed) dragging = null;
        if (dragging is { } d)
        {
            float f = d.Vertical ? (Mouse.y - d.Area.y) / Math.Max(1, d.Area.height) : (Mouse.x - d.Area.x) / Math.Max(1, d.Area.width);
            d.Set(Math.Clamp(f, 0, 1));
        }
    }

    static bool Hot(Rect a) => a.Contains(Mouse) && !(dropArea is { } area && area.Contains(Mouse) && dropOpen != null);
    static bool Held => UnityEngine.InputSystem.Mouse.current?.leftButton.isPressed == true;

    // ---------- pieces ----------

    /// A filled area (rounded unless `square`); `blocks`: clicks on it don't reach the map or the game's menu.
    internal static void Fill(Rect a, Color c, bool square = false, bool blocks = false, Sprite? sprite = null)
    {
        var b = nBox < boxes.Count ? boxes[nBox] : NewBox();
        nBox++;
        if (!b.On) { b.On = true; b.R.gameObject.SetActive(true); }
        Place(b.R, a);
        var s = sprite ?? (square ? null : round);
        if (b.S != s)
        {
            b.S = s; b.I.sprite = s;
            b.I.type = s == round || s == ring ? Image.Type.Sliced : s == hatch ? Image.Type.Tiled : Image.Type.Simple;
        }
        if (b.C != c) { b.C = c; b.I.color = c; }
        if (b.Blocks != blocks) { b.Blocks = blocks; b.I.raycastTarget = blocks; }
    }

    static Piece NewBox()
    {
        var r = Node("Box");
        var box = new Piece { R = r, I = r.gameObject.AddComponent<Image>(), On = true, C = Color.white, Blocks = true };
        boxes.Add(box);
        return box;
    }

    static void Outline(Rect a, Color c) => Fill(a, c, sprite: ring);
    static void Icon(Rect a, Sprite? s, Color c) => Fill(a, c, sprite: s);

    /// Text in `a`: one line cut short with "..." unless `wrap`.
    internal static void Label(Rect a, string? text, float size = Body, Color? colour = null, TextAlignmentOptions align = Left,
        bool bold = false, bool wrap = false, float spacing = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        var t = nText < texts.Count ? texts[nText] : NewText();
        nText++;
        if (!t.On) { t.On = true; t.R.gameObject.SetActive(true); }
        Place(t.R, a);
        var c = colour ?? Ink;
        if (t.S != text) { t.S = text; t.T.text = text; }
        if (t.Size != size) { t.Size = size; t.T.fontSize = size; }
        if (t.C != c) { t.C = c; t.T.color = c; }
        if (t.A != align) { t.A = align; t.T.alignment = align; }
        if (t.Bold != bold) { t.Bold = bold; t.T.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal; }
        if (t.Wrap != wrap) { t.Wrap = wrap; t.T.enableWordWrapping = wrap; }
        if (t.Spacing != spacing) { t.Spacing = spacing; t.T.characterSpacing = spacing; }
    }

    static Txt NewText()
    {
        var r = Node("Text");
        var label = r.gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font; label.richText = false; label.raycastTarget = false; label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis; label.fontSize = Body; label.alignment = Left; label.color = Ink;
        var t = new Txt { R = r, T = label, On = true, Size = Body, C = Ink, A = Left };
        texts.Add(t);
        return t;
    }

    /// A picture (a render texture or a loaded image) over `a`: stretched, or with `crop` cut to fill it unstretched.
    internal static void Picture(Rect a, Texture? texture, Color? tint = null, bool crop = false)
    {
        if (texture == null) return;
        var p = nPic < pics.Count ? pics[nPic] : NewPic();
        nPic++;
        if (!p.On) { p.On = true; p.R.gameObject.SetActive(true); }
        Place(p.R, a);
        if (p.I.texture == null || p.I.texture.Pointer != texture.Pointer) p.I.texture = texture;
        p.I.color = tint ?? Color.white;
        var uv = new Rect(0, 0, 1, 1);
        if (crop && texture.width > 0 && texture.height > 0 && a.width > 0 && a.height > 0)
        {
            float picture = (float)texture.width / texture.height, area = a.width / a.height;
            uv = picture > area ? new Rect((1 - area / picture) / 2, 0, area / picture, 1) : new Rect(0, (1 - picture / area) / 2, 1, picture / area);
        }
        p.I.uvRect = uv;
    }

    static Pic NewPic()
    {
        var r = Node("Picture");
        var p = new Pic { R = r, I = r.gameObject.AddComponent<RawImage>(), On = true };
        p.I.raycastTarget = false;
        pics.Add(p);
        return p;
    }

    /// How wide `text` is at `size`.
    internal static float Width(string text, float size = Body)
    {
        if (measure == null || string.IsNullOrEmpty(text)) return 0;
        measure.fontSize = size;
        return measure.GetPreferredValues(text).x;
    }

    /// A panel: the dark background, its edge, and the map kept from clicks under it.
    internal static Rect Panel(Rect a)
    {
        Fill(a, Back, blocks: true);
        Outline(a, Edge);
        blockers.Add(a);
        return a;
    }

    /// Keeps the map (and the game's menu) from clicks on `a` without drawing anything.
    internal static void Block(Rect a) => blockers.Add(a);

    /// A full-screen dimmer under a dialog: it takes every click.
    internal static void Shade()
    {
        var all = new Rect(0, 0, W, H);
        Fill(all, Scrim, square: true, blocks: true);
        blockers.Add(all);
    }

    /// A message box: text centred on the panel colour.
    internal static void Box(Rect a, string? text, float size = Body)
    {
        Panel(a);
        Label(a.Inset(10, 0), text, size, Ink, Center, wrap: a.height > 2 * size + 8);
    }

    /// A thin line across (or down) the panel between groups.
    internal static void Divider(Rect a) => Fill(new Rect(a.x, a.y + a.height / 2, a.width, 1), Edge, square: true);

    internal static void Tip(Rect a, string? text) { if (!string.IsNullOrEmpty(text)) tips.Add((a, text)); }

    internal static void Click(Rect a, Action act) => clicks.Add((a, act));

    internal static void Scroll(Rect a, Action<int> by) => scrolls.Add((a, by));

    /// The game's mark for what's picked: a short corner at each of the four corners of `a`.
    internal static void Brackets(Rect a, Color colour, float length = 8, float thickness = 2)
    {
        foreach (var (x, y, sx, sy) in new[] { (a.x, a.y, 1, 1), (a.xMax, a.y, -1, 1), (a.x, a.yMax, 1, -1), (a.xMax, a.yMax, -1, -1) })
        {
            Fill(new Rect(sx > 0 ? x : x - length, sy > 0 ? y : y - thickness, length, thickness), colour, square: true);
            Fill(new Rect(sx > 0 ? x : x - thickness, sy > 0 ? y : y - length, thickness, length), colour, square: true);
        }
    }

    /// A small orange capital caption over what follows (the game's "PLAYER", "Budget").
    internal static void Caption(Rect a, string text, TextAlignmentOptions align = Left) =>
        Label(a, text.ToUpperInvariant(), Small, Amber, align, bold: true, spacing: 4);

    /// A page title as the game's Scenarios screen has: large capitals over a thin line.
    internal static void Title(Rect a, string text)
    {
        Label(new Rect(a.x, a.y, a.width, a.height - 6), text.ToUpperInvariant(), Big + 8, Ink, spacing: 2);
        Fill(new Rect(a.x, a.yMax - 2, a.width, 1), new Color(1, 1, 1, 0.35f), square: true);
    }

    /// A grey hatched bar, the game's value field.
    internal static void Hatched(Rect a, bool hot = false, bool blocks = true)
    {
        Fill(a, hot ? Color.Lerp(Field, Color.white, 0.08f) : Field, square: true, blocks: blocks);
        Fill(a, new Color(1, 1, 1, 0.05f), sprite: hatch);
    }

    /// A button. Primary is the screen's main action (orange, bracketed), Danger removes something, Quiet has no
    /// background until the mouse is on it. A disabled button shows faint and does nothing; `tip` explains it either way.
    internal static void Button(Rect a, string text, Action? act, Look look = Look.Normal, bool enabled = true, string? tip = null,
        float size = Body, bool on = false)
    {
        enabled &= act != null;
        bool hot = enabled && Hot(a), down = hot && Held;
        Color back = look == Look.Quiet && !on && !hot ? Clear : down ? Pressed : hot || on ? Hover : Raised;
        Color ink = !enabled ? Faint : look == Look.Primary ? Amber : look == Look.Danger ? Danger : look == Look.Quiet && !hot && !on ? Dim : Ink;
        Fill(a, back, square: true, blocks: true);
        if (look == Look.Primary && enabled) Brackets(a, Amber, 6, 2);
        else if (on) Brackets(a, Ink, 6, 1);
        Label(a.Inset(8, 0), look == Look.Primary ? text.ToUpperInvariant() : text, size, ink, Center, bold: look == Look.Primary,
            spacing: look == Look.Primary ? 2 : 0);
        if (enabled) clicks.Add((a, act!));
        Tip(a, tip);
    }

    /// The game's back button: a dark square with its left arrow.
    internal static void BackButton(Rect a, Action act, string tip)
    {
        bool hot = Hot(a);
        Fill(a, hot ? Hover : Raised, square: true, blocks: true);
        Icon(new Rect(a.x + (a.width - 16) / 2, a.y + (a.height - 16) / 2, 16, 16), arrowLeft, hot ? Ink : Color.Lerp(Ink, Dim, 0.2f));
        clicks.Add((a, act));
        Tip(a, tip);
    }

    /// An objective's tick or a fail condition's cross, as the game's Scenarios screen marks them.
    internal static void Mark(Rect a, bool good) =>
        Icon(new Rect(a.x, a.y + (a.height - 16) / 2, 16, 16), good ? tick : cross, good ? Ink : Danger);

    internal enum Glyph { Eye, Lock }

    /// Unity's hierarchy toggles: the eye (shown in the editor, `on`) and the lock (`on`: clicks on the map skip it).
    internal static void IconToggle(Rect a, Glyph glyph, bool on, Action flip, string tip)
    {
        bool hot = Hot(a);
        Fill(a, hot ? new Color(1, 1, 1, 0.07f) : Clear, square: true, blocks: true);
        var colour = glyph == Glyph.Eye ? on ? (hot ? Ink : Dim) : new Color(1, 1, 1, hot ? 0.45f : 0.18f)
            : on ? Amber : new Color(1, 1, 1, hot ? 0.45f : 0.12f);
        Icon(new Rect(a.x + (a.width - 16) / 2, a.y + (a.height - 16) / 2, 16, 16), glyph == Glyph.Eye ? eye : padlock, colour);
        clicks.Add((a, flip));
        Tip(a, tip);
    }

    /// An icon button (the game's arrows).
    static void IconButton(Rect a, Sprite? icon, Action? act, bool enabled = true)
    {
        enabled &= act != null;
        bool hot = enabled && Hot(a);
        Fill(a, Clear, blocks: true);
        Icon(new Rect(a.x + (a.width - 16) / 2, a.y + (a.height - 16) / 2, 16, 16), icon, !enabled ? Faint : hot ? Ink : Dim);
        if (enabled) clicks.Add((a, act!));
    }

    /// A row of tabs: the picked one bracketed, as the game marks the picked side.
    internal static void Tabs(Rect a, IReadOnlyList<string> names, int picked, Action<int> pick)
    {
        var cells = a.Columns(names.Count, 2);
        for (int i = 0; i < names.Count; i++)
        {
            int index = i;
            bool hot = Hot(cells[i]), on = i == picked;
            Fill(cells[i], Clear, blocks: true);
            Label(cells[i], names[i].ToUpperInvariant(), Body, on ? Ink : hot ? Ink : Dim, Center, bold: on, spacing: 2);
            if (on) Brackets(cells[i].Inset(8, 8), Amber, 7, 1.5f);
            if (!on) clicks.Add((cells[i], () => pick(index)));
        }
        blockers.Add(a);
    }

    /// Two or more choices side by side, one picked (a team, a mode): the picked one bracketed in its colour.
    internal static void Segments(Rect a, IReadOnlyList<string> names, int picked, Action<int> pick, IReadOnlyList<Color>? colours = null,
        string? tip = null)
    {
        Fill(a, new Color(0, 0, 0, 0.25f), square: true, blocks: true);
        var cells = a.Columns(names.Count, 4);
        for (int i = 0; i < names.Count; i++)
        {
            int index = i;
            bool on = i == picked, hot = Hot(cells[i]);
            var accent = colours != null && i < colours.Count ? colours[i] : Amber;
            if (hot && !on) Fill(cells[i], new Color(1, 1, 1, 0.05f), square: true);
            if (on) Brackets(cells[i].Inset(2), accent, 7, 2);
            Label(cells[i].Inset(4, 0), names[i], Body, on ? Ink : hot ? Ink : Dim, Center, bold: on);
            if (!on) clicks.Add((cells[i], () => pick(index)));
        }
        Tip(a, tip);
    }

    /// A check box with its label; a click anywhere on the line flips it.
    internal static void Check(Rect a, bool on, string text, Action flip, string? tip = null, bool enabled = true)
    {
        bool hot = enabled && Hot(a);
        if (hot) Fill(a, new Color(1, 1, 1, 0.04f), blocks: true); else Fill(a, Clear, blocks: true);
        var box = new Rect(a.x + 2, a.y + (a.height - 18) / 2, 18, 18);
        Fill(box, on ? (enabled ? Amber : Faint) : Field);
        if (on) Icon(box.Inset(1), tick, OnAmber);
        else Outline(box, hot ? Dim : new Color(1, 1, 1, 0.2f));
        Label(new Rect(box.xMax + 8, a.y, a.width - 30, a.height), text, Body, enabled ? (hot ? Ink : Color.Lerp(Ink, Dim, 0.25f)) : Faint);
        if (enabled) clicks.Add((a, flip));
        Tip(a, tip);
    }

    /// A value with the game's arrows on its ends (a count, a time): the left one less, the right one more.
    internal static void Stepper(Rect a, string text, Action? minus, Action? plus, string? tip = null)
    {
        var r = a;
        IconButton(r.TakeLeft(22, 2), arrowLeft, minus);
        IconButton(r.TakeRight(22, 2), arrowRight, plus);
        Hatched(r);
        Label(r, text, Body, Ink, Center);
        Tip(a, tip);
    }

    /// A bar from `min` to `max` filled to `value`, with `text` on it: click or drag along it to set it.
    internal static void Slider(Rect a, float value, float min, float max, string text, Action<float> set, string? tip = null)
    {
        Fill(a, Field, blocks: true);
        float f = max > min ? Math.Clamp((value - min) / (max - min), 0, 1) : 0;
        if (f > 0) Fill(new Rect(a.x, a.y, Math.Max(6, a.width * f), a.height), new Color(Amber.r, Amber.g, Amber.b, Hot(a) ? 0.42f : 0.32f));
        Fill(new Rect(a.x + Math.Max(0, a.width * f - 2), a.y + 3, 3, a.height - 6), Amber, square: true);
        Label(a.Inset(10, 0), text, Body, Ink);
        drags.Add((a, false, x => set(min + x * (max - min))));
        Tip(a, tip);
    }

    /// A section heading that folds what's under it: true while open.
    static readonly Dictionary<string, bool> folds = new();
    internal static bool Section(Rect a, string id, string title, bool startOpen = true, string? note = null)
    {
        bool open = folds.TryGetValue(id, out bool known) ? known : startOpen;
        bool hot = Hot(a);
        Fill(a, hot ? new Color(1, 1, 1, 0.04f) : Clear, blocks: true);
        Icon(new Rect(a.x, a.y + (a.height - 18) / 2, 18, 18), open ? chevronDown : chevronRight, hot ? Ink : Amber);
        Label(new Rect(a.x + 22, a.y, a.width - 22, a.height), title.ToUpperInvariant(), Small, hot ? Ink : Amber, bold: true, spacing: 3);
        if (note != null) Label(new Rect(a.x + 22, a.y, a.width - 22, a.height), note, Small, Dim, Right);
        Fill(new Rect(a.x, a.yMax - 1, a.width, 1), Edge, square: true);
        clicks.Add((a, () => folds[id] = !open));
        return open;
    }

    internal static void SetOpen(string id, bool open) => folds[id] = open;
    internal static bool IsOpen(string id, bool startOpen = true) => folds.TryGetValue(id, out bool open) ? open : startOpen;

    /// A close (×) button.
    internal static void Close(Rect a, Action act, string tip = "Close")
    {
        bool hot = Hot(a);
        Fill(a, hot ? Hover : Clear, blocks: true);
        Icon(a.Inset((a.width - 16) / 2, (a.height - 16) / 2), cross, hot ? Ink : Dim);
        clicks.Add((a, act));
        Tip(a, tip);
    }

    // ---------- lists ----------

    static readonly Dictionary<string, int> tops = new();

    /// `count` rows of `rowHeight` in `area`, scrolled by the wheel or the bar on the right; `row` draws each shown one.
    internal static void List(Rect area, string id, int count, float rowHeight, Action<int, Rect> row)
    {
        int rows = Math.Max(1, (int)(area.height / rowHeight));
        int last = Math.Max(0, count - rows);
        int top = Math.Clamp(tops.TryGetValue(id, out int t) ? t : 0, 0, last);
        tops[id] = top;
        bool bar = count > rows;
        float width = area.width - (bar ? 12 : 0);
        for (int i = top; i < Math.Min(count, top + rows); i++)
            row(i, new Rect(area.x, area.y + (i - top) * rowHeight, width, rowHeight));
        scrolls.Add((area, by => tops[id] = Math.Clamp(tops[id] - by * 3, 0, last)));
        if (!bar) return;
        var track = new Rect(area.xMax - 6, area.y, 6, rows * rowHeight);
        Fill(track, Field);
        float size = Math.Max(24, track.height * rows / count);
        float y = track.y + (track.height - size) * top / Math.Max(1, last);
        Fill(new Rect(track.x, y, track.width, size), Hot(track.Inset(-6, 0)) ? Dim : Faint);
        drags.Add((track.Inset(-6, 0), true, f => tops[id] = Math.Clamp((int)MathF.Round(f * last), 0, last)));
    }

    /// One row of a list: `text` with a dim `note` on the right; `on` marks the picked row.
    internal static void Item(Rect a, string text, string? note, bool on, Action? act, string? tip = null, Color? mark = null)
    {
        bool hot = act != null && Hot(a);
        Fill(a, on ? new Color(1, 1, 1, 0.07f) : hot ? new Color(1, 1, 1, 0.04f) : Clear, square: true, blocks: true);
        if (on || mark != null) Fill(new Rect(a.x, a.y + 6, 2, a.height - 12), mark ?? Amber, square: true);
        float noteWidth = string.IsNullOrEmpty(note) ? 0 : Math.Min(a.width * 0.45f, Width(note!, Small) + 8);
        Label(new Rect(a.x + 10, a.y, a.width - 18 - noteWidth, a.height), text, Body, on || hot ? Ink : Color.Lerp(Ink, Dim, 0.15f), bold: on);
        if (noteWidth > 0) Label(new Rect(a.xMax - noteWidth - 6, a.y, noteWidth, a.height), note, Small, Dim, Right);
        if (act != null) clicks.Add((a, act));
        Tip(a, tip);
    }

    /// The list `id` scrolled so `index` shows (rows: how many it shows).
    internal static void ShowRow(string id, int index, int rows)
    {
        int top = tops.TryGetValue(id, out int t) ? t : 0;
        if (index < top) tops[id] = index;
        else if (index >= top + rows) tops[id] = index - rows + 1;
    }

    internal static void ScrollTop(string id) => tops[id] = 0;

    // ---------- dropdowns ----------

    static string? dropOpen;
    static Rect? dropField, dropArea;
    static (Rect Field, IReadOnlyList<string> Items, int Picked, Action<int> Pick)? drop;
    static int dropTop;

    /// A field showing `text`; a click opens `items` under it, and picking one calls `pick` with its index.
    internal static void Dropdown(Rect a, string id, string text, IReadOnlyList<string> items, int picked, Action<int> pick,
        string? tip = null, bool enabled = true)
    {
        bool open = dropOpen == id;
        var whole = a;
        bool step = enabled && items.Count > 1;
        IconButton(a.TakeLeft(22, 2), arrowLeft, step ? () => pick(((picked < 0 ? 0 : picked) - 1 + items.Count) % items.Count) : null);
        IconButton(a.TakeRight(22, 2), arrowRight, step ? () => pick(((picked < 0 ? -1 : picked) + 1) % items.Count) : null);
        bool hot = enabled && Hot(a);
        Hatched(a, hot || open);
        if (open) Brackets(a, Amber, 6, 1.5f);
        Label(new Rect(a.x + 10, a.y, a.width - 20, a.height), text, Body, enabled ? Ink : Faint);
        if (enabled && items.Count > 0)
            clicks.Add((a, () =>
            {
                if (dropOpen == id) { dropOpen = null; return; }
                dropOpen = id;
                dropTop = Math.Max(0, picked - 5);
            }));
        if (open) { drop = (whole, items, picked, pick); dropField = whole; }
        Tip(a, open ? null : tip);
    }

    static void DrawDrop()
    {
        if (dropOpen == null || drop is not { } d) { dropOpen = null; dropArea = null; dropField = null; return; }
        const float line = 28;
        int shown = Math.Min(14, Math.Min(d.Items.Count, Math.Max(3, (int)((H - 40) / line) - 1)));
        float width = Math.Max(d.Field.width, Math.Min(420, d.Items.Max(i => Width(i)) + 36));
        float height = shown * line + 8;
        float y = d.Field.yMax + 2 + height <= H - 8 ? d.Field.yMax + 2 : Math.Max(8, d.Field.y - 2 - height);
        float x = Math.Clamp(d.Field.x, 8, Math.Max(8, W - width - 8));
        var box = new Rect(x, y, width, height);
        Fill(box, new Color(0.11f, 0.115f, 0.108f, 0.99f), blocks: true);
        Outline(box, new Color(1, 1, 1, 0.14f));
        blockers.Add(box);
        dropArea = box;
        int last = Math.Max(0, d.Items.Count - shown);
        dropTop = Math.Clamp(dropTop, 0, last);
        var pick = d.Pick;
        for (int i = dropTop; i < Math.Min(d.Items.Count, dropTop + shown); i++)
        {
            int index = i;
            var r = new Rect(box.x + 4, box.y + 4 + (i - dropTop) * line, box.width - (d.Items.Count > shown ? 16 : 8), line);
            bool on = i == d.Picked, hot = r.Contains(Mouse);
            if (hot) Fill(r, Hover); else if (on) Fill(r, Raised);
            if (on) Fill(new Rect(r.x, r.y + 6, 3, r.height - 12), Amber, square: true);
            Label(new Rect(r.x + 10, r.y, r.width - 14, r.height), d.Items[i], Body, on || hot ? Ink : Color.Lerp(Ink, Dim, 0.2f));
            clicks.Add((r, () => { dropOpen = null; pick(index); }));
        }
        scrolls.Add((box, by => dropTop = Math.Clamp(dropTop - by * 2, 0, last)));
        if (d.Items.Count > shown)
        {
            var track = new Rect(box.xMax - 9, box.y + 4, 5, box.height - 8);
            Fill(track, Field);
            float size = Math.Max(20, track.height * shown / d.Items.Count);
            Fill(new Rect(track.x, track.y + (track.height - size) * dropTop / Math.Max(1, last), track.width, size), Faint);
        }
    }

    internal static void CloseDropdown() => dropOpen = null;

    // ---------- typing ----------

    static string? focus;
    static Rect focusArea;
    static string edit = "", before = "";
    static int caret;
    static bool selectAll;
    static Action<string>? typedInto;
    static bool typedLive;
    static Func<string, string?>? typedCheck;
    static float repeatAt;
    static Key repeatKey;

    /// A text box. Click it to type; Enter, Tab or a click elsewhere keeps the text, Esc puts it back. `live`: the value
    /// is set as you type (a name); otherwise when kept. `check` refuses a kept value with a reason (shown in red).
    internal static void TextBox(Rect a, string id, string value, Action<string> set, string placeholder = "", bool live = true,
        Func<string, string?>? check = null, string? tip = null, float size = Body, int max = 120)
    {
        fieldsDrawn.Add(id);
        bool focused = focus == id, hot = Hot(a);
        Fill(a, new Color(0, 0, 0, 0.55f), square: true, blocks: true); // the game's fields are dark
        Outline(a, focused ? Amber : hot ? new Color(1, 1, 1, 0.22f) : new Color(1, 1, 1, 0.1f));
        var inner = a.Inset(10, 0);
        if (!focused)
        {
            if (string.IsNullOrEmpty(value)) Label(inner, placeholder, size, Faint);
            else Label(inner, value, size, Ink);
            clicks.Add((a, () => Focus(id, a, value, set, live, check, max)));
            Tip(a, tip);
            return;
        }
        focusArea = a;
        string shownText = edit;
        int start = 0;
        // Keep the caret in view: drop leading characters until the text before it fits.
        while (start < caret && Width(edit[start..caret], size) > inner.width - 6) start++;
        shownText = edit[start..];
        if (selectAll && edit.Length > 0) Fill(new Rect(inner.x - 2, a.y + 5, Math.Min(inner.width, Width(shownText, size) + 4), a.height - 10), new Color(Amber.r, Amber.g, Amber.b, 0.3f), square: true);
        Label(inner, shownText, size, Ink);
        if (Time.unscaledTime % 1 < 0.6f)
        {
            float x = inner.x + Width(edit[start..caret], size);
            Fill(new Rect(Math.Min(x, inner.xMax), a.y + 6, 2, a.height - 12), Amber, square: true);
        }
        typedMax = max;
        if (typedError != null) Label(new Rect(a.x, a.yMax + 2, Math.Max(a.width, 320), 18), typedError, Small, Danger);
    }

    /// A number box: typed digits, kept on Enter or a click away, clamped to `min`..`max`.
    internal static void NumberBox(Rect a, string id, float value, Action<float> set, float min, float max, string format = "0",
        string? tip = null, string unit = "")
    {
        string shown = value.ToString(format, CultureInfo.InvariantCulture) + (focus == id ? "" : unit);
        float? Parse(string text)
        {
            if (unit.Length > 0) text = text.Replace(unit, "");
            return float.TryParse(text.Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : null;
        }
        TextBox(a, id, shown, text => { if (Parse(text) is { } n) set(Math.Clamp(n, min, max)); }, live: false,
            check: text => Parse(text) is not { } n ? "Type a number"
                : n < min || n > max ? $"From {min.ToString(format, CultureInfo.InvariantCulture)} to {max.ToString(format, CultureInfo.InvariantCulture)}" : null,
            tip: tip);
    }

    static int typedMax = 120;
    static string? typedError;

    static void Focus(string id, Rect a, string value, Action<string> set, bool live, Func<string, string?>? check, int max)
    {
        if (focus != null) Unfocus(commit: true);
        focus = id; focusArea = a; edit = before = value ?? ""; caret = edit.Length; selectAll = true;
        typedInto = set; typedLive = live; typedCheck = check; typedMax = max; typedError = null;
        chars.Clear();
    }

    /// Done typing: kept (commit) or put back as it was.
    internal static void Unfocus(bool commit)
    {
        if (focus == null) return;
        var set = typedInto;
        string value = commit ? edit : before;
        if (commit && typedCheck?.Invoke(edit) is { } why)
        {
            value = before;
            BattleEditor.Tell(why);
        }
        bool live = typedLive;
        focus = null; typedInto = null; typedCheck = null; typedError = null; chars.Clear();
        // A live box settles on the final text either way (kept, refused or put back); others only change when kept.
        if (live || commit && value != before) Guard.Run("Battle Editor text box", () => set?.Invoke(value));
    }

    /// Ends typing in any box without keeping it (a screen switched underneath).
    internal static void CancelTyping() => Unfocus(commit: false);

    static void TypeKeys()
    {
        var k = Keyboard.current;
        if (k == null) return;
        bool ctrl = k.ctrlKey.isPressed;
        if (k.escapeKey.wasPressedThisFrame) { Unfocus(commit: false); return; }
        if (k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame || k.tabKey.wasPressedThisFrame) { Unfocus(commit: true); return; }
        string old = edit;
        if (ctrl && k.aKey.wasPressedThisFrame) selectAll = true;
        if (ctrl && k.cKey.wasPressedThisFrame) Clipboard = edit;
        if (ctrl && k.vKey.wasPressedThisFrame) Insert(Clipboard.Replace("\r", "").Replace("\n", " "));
        if (KeyDown(k, Key.Backspace)) Erase(back: true, word: ctrl);
        if (KeyDown(k, Key.Delete)) Erase(back: false, word: ctrl);
        if (KeyDown(k, Key.LeftArrow)) { caret = selectAll ? 0 : Math.Max(0, caret - 1); selectAll = false; }
        if (KeyDown(k, Key.RightArrow)) { caret = selectAll ? edit.Length : Math.Min(edit.Length, caret + 1); selectAll = false; }
        if (k.homeKey.wasPressedThisFrame) { caret = 0; selectAll = false; }
        if (k.endKey.wasPressedThisFrame) { caret = edit.Length; selectAll = false; }
        if (textInput != null) { while (chars.TryDequeue(out char c)) if (!char.IsControl(c) && !ctrl) Insert(c.ToString()); }
        else if (!ctrl) foreach (var (key, plain, shifted) in Typeable) if (k[key].wasPressedThisFrame) Insert((k.shiftKey.isPressed ? shifted : plain).ToString());
        if (edit != old)
        {
            typedError = typedLive ? null : typedCheck?.Invoke(edit);
            if (typedLive) Guard.Run("Battle Editor text box", () => typedInto?.Invoke(edit));
        }
    }

    /// A key just pressed, or held long enough to repeat.
    static bool KeyDown(Keyboard k, Key key)
    {
        if (k[key].wasPressedThisFrame) { repeatKey = key; repeatAt = Time.unscaledTime + 0.45f; return true; }
        if (repeatKey == key && k[key].isPressed && Time.unscaledTime >= repeatAt) { repeatAt = Time.unscaledTime + 0.035f; return true; }
        return false;
    }

    static void Insert(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (selectAll) { edit = ""; caret = 0; selectAll = false; }
        text = text[..Math.Min(text.Length, Math.Max(0, typedMax - edit.Length))];
        edit = edit.Insert(caret, text);
        caret += text.Length;
    }

    static void Erase(bool back, bool word)
    {
        if (selectAll) { edit = ""; caret = 0; selectAll = false; return; }
        if (back && caret > 0)
        {
            int from = caret - 1;
            if (word) { while (from > 0 && edit[from - 1] == ' ') from--; while (from > 0 && edit[from - 1] != ' ') from--; }
            edit = edit.Remove(from, caret - from); caret = from;
        }
        else if (!back && caret < edit.Length)
        {
            int to = caret + 1;
            if (word) while (to < edit.Length && edit[to] != ' ') to++;
            edit = edit.Remove(caret, to - caret);
        }
    }

    static string Clipboard
    {
        get { try { return GUIUtility.systemCopyBuffer ?? ""; } catch { return ""; } }
        set { try { GUIUtility.systemCopyBuffer = value; } catch { /* no clipboard in this build: copying does nothing */ } }
    }

    // Used only when the game's text event can't be read: a US keyboard's letters, digits and punctuation.
    static readonly (Key Key, char Plain, char Shifted)[] Typeable = BuildTypeable();
    static (Key, char, char)[] BuildTypeable()
    {
        var keys = new List<(Key, char, char)>();
        for (int i = 0; i < 26; i++) keys.Add((Key.A + i, (char)('a' + i), (char)('A' + i)));
        string digits = "1234567890", shiftedDigits = "!@#$%^&*()";
        for (int i = 0; i < 10; i++) keys.Add((Key.Digit1 + i, digits[i], shiftedDigits[i]));
        keys.AddRange(new (Key, char, char)[]
        {
            (Key.Space, ' ', ' '), (Key.Minus, '-', '_'), (Key.Period, '.', '>'), (Key.Comma, ',', '<'), (Key.Slash, '/', '?'),
            (Key.Quote, '\'', '"'), (Key.Semicolon, ';', ':'), (Key.Equals, '=', '+'), (Key.LeftBracket, '[', '{'), (Key.RightBracket, ']', '}'),
        });
        return keys.ToArray();
    }

    // ---------- tooltips ----------

    static string? tipText;
    static float tipSince;

    static void DrawTip()
    {
        string? now = null;
        for (int i = tips.Count - 1; i >= 0; i--) if (tips[i].Area.Contains(Mouse)) { now = tips[i].Text; break; }
        if (now != tipText) { tipText = now; tipSince = Time.unscaledTime; }
        if (tipText == null || Time.unscaledTime - tipSince < 0.45f || Held || dropOpen != null) return;
        float width = Math.Min(380, Width(tipText, Small) + 20);
        int lines = Math.Max(1, (int)Math.Ceiling(Width(tipText, Small) / Math.Max(1, width - 20)));
        float height = lines * 18 + 12;
        float x = Math.Min(Mouse.x + 14, W - width - 8), y = Mouse.y + 22 + height > H - 8 ? Mouse.y - height - 8 : Mouse.y + 22;
        var box = new Rect(x, y, width, height);
        Fill(box, new Color(0.03f, 0.035f, 0.03f, 0.97f));
        Outline(box, new Color(1, 1, 1, 0.12f));
        Label(box.Inset(10, 6), tipText, Small, Ink, wrap: true);
    }
}

/// Cutting a panel into parts.
internal static class RectParts
{
    internal static Rect Inset(this Rect r, float x, float y) => new(r.x + x, r.y + y, r.width - 2 * x, r.height - 2 * y);
    internal static Rect Inset(this Rect r, float all) => r.Inset(all, all);

    /// The left `width` of `r`; `r` becomes what's right of it, after `gap`.
    internal static Rect TakeLeft(ref this Rect r, float width, float gap = Ui.Gap)
    {
        var part = new Rect(r.x, r.y, Math.Min(width, r.width), r.height);
        r = new Rect(r.x + part.width + gap, r.y, Math.Max(0, r.width - part.width - gap), r.height);
        return part;
    }

    internal static Rect TakeRight(ref this Rect r, float width, float gap = Ui.Gap)
    {
        var part = new Rect(r.xMax - Math.Min(width, r.width), r.y, Math.Min(width, r.width), r.height);
        r = new Rect(r.x, r.y, Math.Max(0, r.width - part.width - gap), r.height);
        return part;
    }

    internal static Rect TakeTop(ref this Rect r, float height, float gap = Ui.Gap)
    {
        var part = new Rect(r.x, r.y, r.width, Math.Min(height, r.height));
        r = new Rect(r.x, r.y + part.height + gap, r.width, Math.Max(0, r.height - part.height - gap));
        return part;
    }

    internal static Rect TakeBottom(ref this Rect r, float height, float gap = Ui.Gap)
    {
        var part = new Rect(r.x, r.yMax - Math.Min(height, r.height), r.width, Math.Min(height, r.height));
        r = new Rect(r.x, r.y, r.width, Math.Max(0, r.height - part.height - gap));
        return part;
    }

    /// `n` equal columns across `r`, `gap` apart.
    internal static Rect[] Columns(this Rect r, int n, float gap = Ui.Gap)
    {
        var cells = new Rect[Math.Max(1, n)];
        float w = (r.width - gap * (cells.Length - 1)) / cells.Length;
        for (int i = 0; i < cells.Length; i++) cells[i] = new Rect(r.x + i * (w + gap), r.y, w, r.height);
        return cells;
    }
}
