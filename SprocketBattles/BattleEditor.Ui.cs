using UnityEngine;

namespace SprocketBattles;

/// The editor's screens draw with the Ui kit (Ui.cs). These keep the older screens' calls working on it.
public sealed partial class BattleEditor
{
    const float Row = Ui.Row, Pad = Ui.Pad;

    static Rect Panel(Rect r) => Ui.Panel(r);
    static void Button(Rect area, string text, Action act) => Ui.Button(area, text, act);
    static void Toggle(Rect area, bool on, string text, Action act) => Ui.Check(area, on, text.Trim(), act);
    static void Slider(Rect area, float value, float min, float max, string label, Action<float> set) => Ui.Slider(area, value, min, max, label, set);
    static void TextButton(Rect area, string what, string value, string empty, Action<string> set) => Ui.TextBox(area, what, value, set, empty);
    static bool Inside(Rect r, Vector2 p) => r.Contains(p);
    static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";
}
