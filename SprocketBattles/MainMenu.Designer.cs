#nullable enable
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace SprocketBattles;

internal static partial class MainMenu
{
    static RectTransform? pickerEditButton;
    static UnityAction? pickerEditClick;
    // The bars over the game's vehicle designer while the Battle Editor uses it (drawn with the Ui kit each frame).
    static (Action Save, Action Cancel, string Status, bool Ready)? designerReturn;
    static (string Name, string Limits, string Issue, string Lineup, Action Previous, Action Next, Action Add, Action Remove, Action Play,
        bool Ready, bool CanAdd, bool CanRemove, bool CanSwitch, bool Native)? battleDesigner;

    static void CreatePickerEditButton()
    {
        if (picker == null) return;
        pickerEditButton = Node("Edit selected tank", picker.transform, 0, 0, 250, 44);
        pickerEditButton.anchorMin = pickerEditButton.anchorMax = pickerEditButton.pivot = Vector2.zero;
        var background = pickerEditButton.gameObject.AddComponent<Image>();
        background.color = ButtonColour;
        var button = pickerEditButton.gameObject.AddComponent<Button>();
        button.targetGraphic = background;
        pickerEditClick = DelegateSupport.ConvertDelegate<UnityAction>(new Action(() => Guard.Run("Battle Editor vehicle designer", Menu.EditSelectedTank)))!;
        button.onClick.AddListener(pickerEditClick);
        var label = Text(pickerEditButton, "EDIT SELECTED TANK", 0, 0, 250, 44, 20, Ink, TextAlignmentOptions.Center, bold: true);
        label.rectTransform.anchorMin = Vector2.zero; label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = new Vector2(4, 0); label.rectTransform.offsetMax = new Vector2(-4, 0);
        label.enableWordWrapping = false; label.fontSizeMin = 13; label.fontSizeMax = 20; label.enableAutoSizing = true;
    }

    internal static void ShowDesignerReturn(Action saveAndReturn, Action cancel, string status, bool ready) =>
        designerReturn = (saveAndReturn, cancel, status, ready);

    internal static void HideDesignerReturn() => designerReturn = null;

    // The battle stays in the normal vehicle designer. Its scenario information goes where the game shows a scenario's
    // (BattleScenarioDisplay); this bar only when that can't be had, with no panel over the tank or the game's buttons.
    internal static void ShowBattleDesigner(string name, string limits, string issue, string lineup,
        Action previous, Action next, Action add, Action remove, Action play,
        bool ready, bool canAdd, bool canRemove, bool canSwitch)
    {
        bool native = BattleScenarioDisplay.Show(limits, issue, ready);
        battleDesigner = (name, limits, issue, lineup, previous, next, add, remove, play, ready, canAdd, canRemove, canSwitch, native);
    }

    internal static void HideBattleDesigner()
    {
        BattleScenarioDisplay.Hide();
        battleDesigner = null;
    }

    /// Every frame (from Draw): the bars, while the designer is open for the Battle Editor.
    static void DesignerDraw()
    {
        if (designerReturn is { } d)
        {
            var box = Ui.Panel(new Rect(Ui.W - 24 - 660, Ui.H - 24 - 106, 660, 106));
            var r = box.Inset(Ui.Pad);
            Ui.Label(r.TakeTop(30), d.Status, Ui.Body, Ui.Ink);
            var buttons = r.TakeTop(Ui.Row + 6).Columns(2, 10);
            Ui.Button(buttons[0], "Save & return to the battle", d.Save, Ui.Look.Primary, d.Ready,
                "The game's Save dialog opens; the saved design becomes the tank's");
            Ui.Button(buttons[1], "Return without saving", d.Cancel, tip: "Back to the battle as it was");
        }
        if (battleDesigner is not { } b) return;
        float x = Ui.W * 0.16f;
        if (!b.Native)
        {
            var info = Ui.Panel(new Rect(x, 72, 720, 190));
            var r = info.Inset(Ui.Pad);
            Ui.Label(r.TakeTop(26), b.Name, Ui.Heading, Ui.Ink, bold: true);
            Ui.Label(r.TakeTop(96), b.Limits, Ui.Body, Ui.Ink, wrap: true);
            Ui.Label(r, b.Issue, Ui.Body, Ui.Danger, wrap: true);
        }
        bool play = !b.Native || !NativeDesigner.PlayWrapped;
        if (string.IsNullOrEmpty(b.Lineup) && !play) return;
        var bar = Ui.Panel(new Rect(x, Ui.H - 150, 760, 58));
        var line = bar.Inset(Ui.Pad, 12);
        if (play) Ui.Button(line.TakeRight(150), "Play battle", b.Play, Ui.Look.Primary, b.Ready);
        if (string.IsNullOrEmpty(b.Lineup)) return;
        Ui.Button(line.TakeLeft(34), "<", b.Previous, enabled: b.CanSwitch, tip: "The tank before");
        Ui.Button(line.TakeRight(110), "Remove", b.Remove, Ui.Look.Danger, b.CanRemove);
        Ui.Button(line.TakeRight(110), "Add tank", b.Add, enabled: b.CanAdd, tip: "Add the tank in the designer to the lineup");
        Ui.Button(line.TakeRight(34), ">", b.Next, enabled: b.CanSwitch, tip: "The next tank");
        Ui.Label(line, b.Lineup, Ui.Body, Ui.Ink, Ui.Center);
    }
}
