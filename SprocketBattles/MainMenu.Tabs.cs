namespace SprocketBattles;

internal static partial class MainMenu
{
    static void ChooseTanksAndPlay(BattleFile battle)
    {
        // Older battles have fixed tanks. Offer player selection without rewriting the author's saved battle.
        var played = BattleFile.FromJson(battle.ToJson());
        if (played.Slots.Count == 0)
            foreach (var unit in played.Units.Where(u => u.Team == 0)) unit.Pick = true;
        if (played.PickCapacity == 0) { Tell("This battle has no Team 1 tank positions. Add them in Editor first."); return; }
        Start(played, play: true);
    }

    static void PlayAuthoredTanks(BattleFile battle)
    {
        var played = BattleFile.FromJson(battle.ToJson());
        foreach (var unit in played.Units) unit.Pick = false;
        Start(played, play: true);
    }
}
