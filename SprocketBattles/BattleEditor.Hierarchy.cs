using UnityEngine;

namespace SprocketBattles;

/// The editor's Hierarchy, as Unity's: the battle's tanks by team, the mission's zones, mines and obstacles, and the
/// cinematic's cameras, in one tree at the top of the right column. A click picks (a click on what's already picked
/// flies there); the eye hides an item's marker in the editor; the lock keeps clicks on the map from picking it.
public sealed partial class BattleEditor
{
    readonly HashSet<object> hiddenInEditor = new(), lockedInEditor = new();
    float rightTop; // where the right column's own panel starts, under the hierarchy

    bool Hidden(object thing) => hiddenInEditor.Contains(thing);
    bool LockedAt(Hit hit) => hit.Unit != null ? lockedInEditor.Contains(hit.Unit)
        : hit.Part is Part.Zone or Part.Mine or Part.Obstacle && Thing(hit) is { } thing && lockedInEditor.Contains(thing);

    sealed record TreeLine(int Depth, string Text, string? Note, object? Thing, Color? Mark, bool Picked, Action? Pick, string? Fold);

    /// Draws the hierarchy at most `most` high and sets rightTop under it.
    void HierarchyPanel(float most)
    {
        var area = new Rect(Ui.W - 12 - Inspector, Bar + 12, Inspector, 0);
        var lines = new List<TreeLine>();
        void Group(string fold, string text, string? note, Action inside)
        {
            lines.Add(new TreeLine(0, text, note, null, null, false, null, fold));
            if (Ui.IsOpen("hierarchy " + fold)) inside();
        }
        bool ffa = file.FreeForAll;
        for (int team = 0; team < 2; team++)
        {
            int side = team;
            var units = file.Units.Where(u => u.Team % 2 == side).ToList();
            Group($"team {side}", ffa ? (side == 0 ? "Blue group" : "Red group") : side == 0 ? "Blue team" : "Red team", units.Count.ToString(), () =>
            {
                foreach (var unit in units)
                    lines.Add(new TreeLine(1, $"{unit.Id} {System.IO.Path.GetFileNameWithoutExtension(unit.Blueprint)}",
                        unit.Control == "player" ? "you" : unit.Reserve ? "reserve" : unit.Pick && unit.Team == 0 ? "player picks" : null,
                        unit, TeamColours[side], unit == selected, () => PickTank(unit), null));
            });
        }
        var m = M;
        Group("mission", "Mission", $"{m.Rules.Count} rules", () =>
        {
            foreach (var zone in m.Zones)
                lines.Add(new TreeLine(1, Mission.Name(zone), $"{zone.Radius:0} m", zone, ZoneColour, missionPick == zone, () => PickThing(zone, Files.Vector(zone.Center), zone.Radius * 3), null));
            for (int i = 0; i < m.Mines.Count; i++)
            {
                var mine = m.Mines[i];
                lines.Add(new TreeLine(1, $"Mine {i + 1}", null, mine, null, missionPick == mine, () => PickThing(mine, Files.Vector(mine.Position), 60), null));
            }
            for (int i = 0; i < m.Obstacles.Count; i++)
            {
                var o = m.Obstacles[i];
                lines.Add(new TreeLine(1, o.Kind == "block" ? $"Block {i + 1}" : $"Hedgehog {i + 1}", null, o, null, missionPick == o, () => PickThing(o, Files.Vector(o.Position), 60), null));
            }
            if (m.Zones.Count + m.Mines.Count + m.Obstacles.Count == 0) lines.Add(new TreeLine(1, "No zones, mines or obstacles", null, null, null, false, null, null));
        });
        var c = C;
        Group("cinematic", "Cinematic", $"{c.Cameras.Count} cameras", () =>
        {
            for (int i = 0; i < c.Cameras.Count; i++)
            {
                int index = i;
                lines.Add(new TreeLine(1, c.Cameras[i].Name, $"{c.Cameras[i].Keys.Count} keys", null, null, tab == Tab.Cinema && index == cam,
                    () => { if (tab != Tab.Cinema) SwitchTab(Tab.Cinema); cam = index; camKey = -1; selected = null; Rebuild(); }, null));
            }
            if (c.Cameras.Count == 0) lines.Add(new TreeLine(1, "No cameras yet", null, null, null, false, null, null));
        });
        const float row = 24;
        bool open = Ui.IsOpen("hierarchy");
        area.height = open ? Math.Min(most, 2 * Ui.Pad + 30 + lines.Count * row) : 2 * Ui.Pad + 28;
        var box = Ui.Panel(area);
        var r = box.Inset(Ui.Pad);
        if (Ui.Section(r.TakeTop(28), "hierarchy", "Hierarchy", note: $"{file.Units.Count} tanks") && r.height > row)
            Ui.List(r, "hierarchy rows", lines.Count, row, (i, line) => HierarchyLine(lines[i], line));
        rightTop = box.yMax + 12;
    }

    void HierarchyLine(TreeLine l, Rect a)
    {
        var r = a;
        // Unity's gutter: the eye, then the lock, for what has a marker.
        var eyeCell = r.TakeLeft(20, 0);
        var lockCell = r.TakeLeft(20, 4);
        if (l.Thing is { } thing)
        {
            bool shown = !hiddenInEditor.Contains(thing), locked = lockedInEditor.Contains(thing);
            Ui.IconToggle(eyeCell, Ui.Glyph.Eye, shown, () => { if (shown) hiddenInEditor.Add(thing); else hiddenInEditor.Remove(thing); Rebuild(); },
                shown ? "Hide its marker in the editor (the battle keeps it)" : "Show its marker again");
            Ui.IconToggle(lockCell, Ui.Glyph.Lock, locked, () => { if (locked) lockedInEditor.Remove(thing); else lockedInEditor.Add(thing); },
                locked ? "Let clicks on the map pick it again" : "Lock: clicks on the map go past it");
        }
        r.TakeLeft(l.Depth * 14, 0);
        if (l.Fold is { } fold)
        {
            Ui.Section(r, "hierarchy " + fold, l.Text, note: l.Note);
            return;
        }
        Ui.Item(r, l.Text, l.Note, l.Picked, l.Pick, l.Pick == null ? null : l.Picked ? "Fly there" : "Pick it", l.Mark);
    }

    /// A tank picked from the hierarchy: in the tab where tanks are picked (the Tanks tab, or the Cinematic tab for its
    /// keys); picked again, the view flies to it.
    void PickTank(BattleUnit unit)
    {
        if (unit == selected) { FlyTo(Files.Vector(unit.Position), 60); return; }
        if (tab == Tab.Cinema && file.Cinema?.Replay == null) { selected = unit; tankKey = -1; Rebuild(); return; }
        if (tab != Tab.Tanks) SwitchTab(Tab.Tanks);
        Select(unit);
    }

    void PickThing(object thing, Vector3 at, float height)
    {
        if (missionPick == thing) { FlyTo(at, height); return; }
        if (tab != Tab.Mission) SwitchTab(Tab.Mission);
        missionPick = thing;
        Rebuild();
    }
}
