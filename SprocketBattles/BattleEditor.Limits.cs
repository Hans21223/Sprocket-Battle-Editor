using UnityEngine;

namespace SprocketBattles;

/// Player selection belongs to the battle's mission, not to the saved-battle menu or an individual tank's panel.
public sealed partial class BattleEditor
{
    bool playerLimitsOpen;

    /// The Mission tab's left column: a button opening the player tank limits, or, open, the limits themselves (the tools
    /// and zones come back when it's closed; the rules stay). True while open.
    bool MissionLimitsPanel()
    {
        if (!playerLimitsOpen)
        {
            var closed = Ui.Panel(new Rect(12, Bar + 12, Side + 140, Ui.Row + 2 * Ui.Pad));
            var line = closed.Inset(Ui.Pad);
            Ui.Label(line, file.PickCapacity > 0 ? $"Players choose {file.PickCapacity} tanks" : "The battle's own tanks", Ui.Body, Ui.Dim);
            Ui.Button(line.TakeRight(170), "Player tank limits", () => playerLimitsOpen = true,
                tip: "How many tanks the player may choose at Play, their budget and eras");
            return false;
        }
        var box = Ui.Panel(new Rect(12, Bar + 12, Side + 140, Ui.H - Bar - 12 - 42));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Close(head.TakeRight(26, 0), () => playerLimitsOpen = false, "Back to the mission tools");
        Ui.Label(head, "Player tank limits", Ui.Heading, bold: true);
        Ui.Label(r.TakeTop(38), "When the player picks their own tanks at Play. 0 means no extra limit; Save keeps these with the battle.",
            Ui.Small, Ui.Dim, wrap: true);
        var limits = file.Limits ?? new PickLimits();
        void Number(string id, string label, int amount, Action<PickLimits, int> set, string tip)
        {
            var row = r.TakeTop(Ui.Row);
            Ui.Label(row.TakeLeft(200), label, Ui.Body, Ui.Dim);
            Ui.NumberBox(row, id, amount, v => set(file.Limits ??= new PickLimits(), (int)v), 0, 1_000_000_000, "N0", tip);
        }
        Number("player.maximum", "Maximum tanks", limits.MaxTanks, (l, n) => l.MaxTanks = n, "At most this many chosen tanks");
        Number("player.budget", "Total tank budget", limits.Budget, (l, n) => l.Budget = n, "What all chosen tanks may cost together");
        Number("player.cost", "Maximum cost per tank", limits.MaxCost, (l, n) => l.MaxCost = n, "What one chosen tank may cost");
        r.TakeTop(4);
        Ui.Label(r.TakeTop(24), $"Player positions: {file.Slots.Count}, so at most {file.PickCapacity} chosen tanks", Ui.Body);
        var positions = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(positions[0], "Add player position", AddPlayerPosition, tip: "A blue tank whose design the player chooses, beside the first blue tank");
        bool any = file.Units.Any(u => u.Team == 0);
        bool all = any && file.Units.Where(u => u.Team == 0).All(u => u.Pick);
        Ui.Check(positions[1], all, "All blue tanks", () =>
        {
            foreach (var unit in file.Units.Where(u => u.Team == 0)) unit.Pick = !all;
            Rebuild();
        }, any ? "Players choose every Team 1 tank" : "Place a Team 1 tank in the Tanks tab first", enabled: any);
        Ui.Label(r.TakeTop(22), "One position at a time: select a tank in the Tanks tab.", Ui.Small, Ui.Dim);
        r.TakeTop(4);
        var erasHead = r.TakeTop(Ui.Row);
        Ui.Label(erasHead, "Allowed eras", Ui.Body, bold: true);
        Ui.Button(erasHead.TakeRight(110), "Any era", () => (file.Limits ??= new PickLimits()).Eras.Clear(), on: limits.Eras.Count == 0,
            tip: "Every era is allowed");
        var eraNames = Files.EraList().Select(e => e.Name).Concat(limits.Eras).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (eraNames.Count == 0) { Ui.Label(r.TakeTop(24), "No era list found; every era is allowed.", Ui.Body, Ui.Dim); return true; }
        Ui.List(r, "player eras", eraNames.Count, 28, (i, row) =>
        {
            string eraName = eraNames[i];
            bool allowed = limits.Eras.Count == 0 || limits.Eras.Contains(eraName, StringComparer.OrdinalIgnoreCase);
            Ui.Check(row, allowed, eraName, () =>
            {
                var chosen = file.Limits ??= new PickLimits();
                if (chosen.Eras.Count == 0) chosen.Eras = new List<string>(eraNames);
                if (allowed)
                {
                    if (chosen.Eras.Count <= 1) { Say("Keep at least one era, or choose Any era."); return; }
                    chosen.Eras.RemoveAll(e => string.Equals(e, eraName, StringComparison.OrdinalIgnoreCase));
                }
                else chosen.Eras.Add(eraName);
            });
        });
        return true;
    }

    void AddPlayerPosition()
    {
        var source = file.Units.FirstOrDefault(u => u.Team == 0);
        if (source == null) { Say("Place a Team 1 tank in the Tanks tab first, then add player positions."); return; }
        int maximum = MainMenu.PlayerSpawnCapacity(map);
        if (maximum > 0 && file.Units.Count(u => u.Team == 0) >= maximum)
        { Say($"{map} supports {maximum} Team 1 tanks. Remove a tank to make room first."); return; }
        var marker = Mission.Ground(Files.Vector(source.Position) + Vector3.right * 6);
        var added = new BattleUnit { Id = file.NewId(), Team = 0, Blueprint = source.Blueprint, Pick = true, AtSpawn = true,
            Position = Files.Array(marker), Yaw = source.Yaw };
        file.Units.Add(added);
        Select(added);
        Say($"Added player position {added.Id}. Drag its marker in the Tanks tab to choose its exact place.");
    }
}
