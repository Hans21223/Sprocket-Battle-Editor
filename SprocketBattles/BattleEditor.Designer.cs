namespace SprocketBattles;

/// Edit design: the picked tank opened in the game's own vehicle designer, on this battle's map. The battle is saved,
/// the game goes to its main menu and opens the designer with that design; saving there (the game's own dialog, under
/// any name) makes the saved design that tank's, and the editor opens on the battle again with the tank picked.
public sealed partial class BattleEditor
{
    (BattleFile Battle, string Unit, string Path)? designToEdit;
    static string? selectAfterOpen;

    void EditDesign(BattleUnit unit)
    {
        string path = Files.Absolute(unit.Blueprint);
        if (!File.Exists(path)) { Say("This tank's design file is gone. Pick another design for it first."); return; }
        if (Menu.Busy) { Say("The game is still busy loading. Try again in a moment."); return; }
        Save();
        designToEdit = (BattleFile.FromJson(file.ToJson()), unit.Id, path);
        if (!ReturnToMainMenu()) { designToEdit = null; return; }
        Trace.Write($"editor: {unit.Id}'s design {path} goes to the vehicle designer on {map}");
    }

    /// Every frame from the menu tick: once the main menu is back, the designer opens with the design.
    void DesignMenuTick()
    {
        if (designToEdit is not { } edit || !Menu.HasCurrentCustomBattleButton || Menu.Busy) return;
        designToEdit = null;
        var battle = edit.Battle;
        var spot = battle.Units.FirstOrDefault(u => u.Id == edit.Unit) is { } placed ? Files.Vector(placed.Position) : (UnityEngine.Vector3?)null;
        bool opened = NativeDesigner.BeginEdit(battle.Map, edit.Path, spot, saved =>
        {
            if (!string.IsNullOrEmpty(saved) && battle.Units.FirstOrDefault(u => u.Id == edit.Unit) is { } unit)
            {
                unit.Blueprint = Files.Relative(saved);
                SavedFiles.Write(Files.BattlePath(battle.Name), battle.ToJson());
                Trace.Write($"editor: {unit.Id} is now {unit.Blueprint}");
            }
            selectAfterOpen = edit.Unit;
            Menu.Launch(battle.Map, battle, play: false);
        });
        if (!opened) MainMenu.Tell("The vehicle designer couldn't open. Open the battle again and retry Edit design.");
    }
}
