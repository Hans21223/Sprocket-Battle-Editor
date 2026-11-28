using Sprocket;
using Sprocket.Vehicles;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SprocketBattles;

/// The command view (F10 in a battle): the battle from above while it plays. Any AI tank of either team is selected and
/// ordered with the mouse; the lines show what each selected tank's AI plans: the route its path-finding computed (cyan),
/// the rest of its editor path (yellow) and its target (red). Space pauses. The tank you drive takes no orders, but
/// Drive it puts you in any selected tank.
public sealed partial class BattleEditor
{
    bool commanding;
    bool paused;
    bool allRoutes;                                       // every tank's lines, not just the selected ones
    int showTeam = -1;                                    // which team's tanks a click or box selects: -1 both
    readonly List<VehicleBehaviour> chosen = new();       // the selected tanks
    List<VehicleBehaviour> seen = new();                  // the battle's tanks, as last looked up
    readonly List<(VehicleBehaviour Tank, string Name)> names = new(); // their labels, as last looked up
    readonly Dictionary<IntPtr, VehicleBehaviour> attacking = new(); // targets given here, by tank
    readonly List<LineRenderer> drawn = new();            // the route lines and rings, reused
    int drawnUsed;
    Vector2? boxFrom, orderFrom;                          // where a left / right mouse press began (from the bottom)
    float nextDraw, nextLook;

    void StartCommand(DeathmatchGameMode mode)
    {
        commanding = true;
        paused = false;
        timeScaleBefore = Time.timeScale;
        OpenView();
        seen = Battle.Behaviours(mode);
        topView = TopView(seen.Select(t => t.Position).ToList(), view!.transform.position);
        pitch = 89;
        view.transform.SetPositionAndRotation(topView.At + Vector3.up * topView.Height, Quaternion.Euler(pitch, yaw, 0));
        nextLook = 0;
        Trace.Write($"command view open: {seen.Count} tanks, {seen.Count(Commandable)} take orders, {Battle.AICount} AIs");
        Say($"Command view: select any tanks with the left mouse button, right click to move or attack. Space pauses, {Plugin.CommandKey} goes back.");
    }

    void StopCommand(bool forPause = false)
    {
        if (puppet != null) { Puppet.Release(puppet); puppet = null; }
        commanding = false;
        foreach (var l in drawn) if (l != null) Drop(l.gameObject);
        drawn.Clear();
        chosen.Clear();
        boxFrom = orderFrom = null;
        CloseView();
        if (forPause) pausing = Time.unscaledTime; // the pause menu keeps the battle still and starts it again itself
        else Time.timeScale = timeScaleBefore;
        paused = false;
        Trace.Write("command view closed");
    }

    void Pause(bool on)
    {
        paused = on;
        Time.timeScale = on ? 0 : timeScaleBefore > 0 ? timeScaleBefore : 1;
    }

    /// A tank the AI drives (either team): one you can give orders to.
    static bool Commandable(VehicleBehaviour t) => t != null && t.ControlType != Sprocket.Vehicles.Control.ControlType.Player;

    /// Commandable, and of the team a click or box picks from.
    bool Pickable(VehicleBehaviour t) => Commandable(t) && (showTeam < 0 || GroupOf(t) == showTeam);

    static string TeamName(int team) => team == 0 ? "Blue" : team == 1 ? "Red" : $"Team {team + 1}";
    static int GroupOf(VehicleBehaviour tank) => Battle.UnitOf(tank)?.Team ?? (int)tank.ID.TeamID - 1;
    static string TankSide(VehicleBehaviour tank) => Battle.Playing?.FreeForAll == true ? "FFA" : TeamName(GroupOf(tank));

    bool OnScreen(VehicleBehaviour t, out Vector2 at)
    {
        var p = view!.WorldToScreenPoint(t.Position + Vector3.up * 2);
        at = new Vector2(p.x, p.y);
        return p.z > 0;
    }

    /// The tank drawn nearest the mouse, within 40 pixels.
    VehicleBehaviour? Nearest(IEnumerable<VehicleBehaviour> tanks, Vector2 mouse)
    {
        VehicleBehaviour? best = null;
        float bestDistance = 40;
        foreach (var t in tanks)
            if (OnScreen(t, out var at) && Vector2.Distance(at, mouse) < bestDistance) { best = t; bestDistance = Vector2.Distance(at, mouse); }
        return best;
    }

    bool Chosen(VehicleBehaviour t) => chosen.Any(c => c.Pointer == t.Pointer);

    void CommandUpdate(Keyboard keys)
    {
        var mode = Battle.Mode;
        if (mode == null || view == null) { StopCommand(); return; } // the battle ended
        var mouse = Mouse.current;
        var at = mouse?.position.ReadValue() ?? Vector2.zero;
        bool overPanel = Ui.Over || Ui.Clicked; // the panels' clicks went through the Ui kit already
        if (!commanding) return; // Back to driving
        if (Ui.Busy) return;
        FlyCamera(keys, mouse, overPanel);
        if (puppet != null) PuppetKeys(keys, mouse, overPanel);
        if (keys.spaceKey.wasPressedThisFrame) Pause(!paused);
        if (keys.pKey.wasPressedThisFrame) { allRoutes = !allRoutes; nextDraw = 0; }
        // Esc: the selection let go; with none (and no tank under your control), out and into the game's pause menu.
        if (keys.escapeKey.wasPressedThisFrame)
        {
            if (chosen.Count > 0 || puppet != null) { chosen.Clear(); nextDraw = 0; }
            else StopCommand(forPause: true);
        }
        if (keys.tKey.wasPressedThisFrame) ToChosen();
        // The battle's tanks and their labels, four times a second (with many tanks, every frame cost too much).
        if (Time.unscaledTime >= nextLook)
        {
            nextLook = Time.unscaledTime + 0.25f;
            seen = Battle.Behaviours(mode);
            chosen.RemoveAll(t => t == null || !seen.Any(s => s.Pointer == t.Pointer) || !Commandable(t));
            Label();
        }
        if (mouse != null)
        {
            Selecting(mouse, at, keys.shiftKey.isPressed, overPanel);
            Ordering(mouse, at, overPanel);
        }
        if (Time.unscaledTime >= nextDraw) { nextDraw = Time.unscaledTime + 0.2f; DrawRoutes(); }
    }

    /// Each tank's label: its battle id (or team), "(you)", its team, and what its AI does when selected.
    void Label()
    {
        names.Clear();
        foreach (var t in seen)
        {
            if (t == null) continue;
            string name = (Battle.UnitOf(t)?.Id ?? "tank") + " " + TankSide(t);
            if (t.ControlType == Sprocket.Vehicles.Control.ControlType.Player) name += " (you)";
            else if (Battle.Commanded(t)) name += " *";
            if (Chosen(t) || allRoutes) { var task = Battle.Task(t); if (task != "") name += ": " + task.Replace("Task", ""); }
            names.Add((t, name));
        }
    }

    /// Left click: the tank under the mouse (Shift: add or take it away). Left drag: every tank in the box (Shift:
    /// added). Only tanks of the team shown (both by default). A click on nothing clears the selection.
    void Selecting(Mouse mouse, Vector2 at, bool shift, bool overPanel)
    {
        if (mouse.leftButton.wasPressedThisFrame && !overPanel) boxFrom = at;
        if (boxFrom is not { } from || !mouse.leftButton.wasReleasedThisFrame) return;
        boxFrom = null;
        var pickable = seen.Where(Pickable).ToList();
        var hit = new List<VehicleBehaviour>();
        if (Vector2.Distance(from, at) > 6)
        {
            float x0 = Math.Min(from.x, at.x), x1 = Math.Max(from.x, at.x), y0 = Math.Min(from.y, at.y), y1 = Math.Max(from.y, at.y);
            hit = pickable.Where(t => OnScreen(t, out var s) && s.x >= x0 && s.x <= x1 && s.y >= y0 && s.y <= y1).ToList();
        }
        else if (Nearest(pickable, at) is { } one) hit.Add(one);
        if (shift && hit.Count == 1 && Chosen(hit[0])) chosen.RemoveAll(c => c.Pointer == hit[0].Pointer);
        else
        {
            if (!shift) chosen.Clear();
            foreach (var t in hit) if (!Chosen(t)) chosen.Add(t);
        }
        nextDraw = nextLook = 0;
    }

    /// Right click (a right drag turns the camera instead): on a tank, each selected tank of another team attacks it;
    /// on the ground, they drive there side by side, facing the way they're going.
    void Ordering(Mouse mouse, Vector2 at, bool overPanel)
    {
        if (mouse.rightButton.wasPressedThisFrame && !overPanel) orderFrom = at;
        if (orderFrom is not { } from || !mouse.rightButton.wasReleasedThisFrame) return;
        orderFrom = null;
        if (Vector2.Distance(from, at) > 6 || chosen.Count == 0) return;
        if (Nearest(seen.Where(t => t != null && !Chosen(t)), at) is { } enemy)
        {
            int sent = 0, sameTeam = 0;
            foreach (var t in chosen)
            {
                if (Battle.Playing?.FreeForAll != true && t.ID.TeamID == enemy.ID.TeamID) { sameTeam++; continue; }
                if (Battle.SendAgainst(t, enemy)) { attacking[t.Pointer] = enemy; sent++; }
            }
            Say(sameTeam == chosen.Count ? $"That tank is on the same team ({TankSide(enemy)}): right click a tank of the other team to attack."
                : $"{sent} of {chosen.Count} tanks attack{(sameTeam > 0 ? $" ({sameTeam} are on its team)" : "")}.");
        }
        else if (Ground(view!.ScreenPointToRay(at)) is { } spot) MoveChosen(spot);
        nextDraw = nextLook = 0;
    }

    void MoveChosen(Vector3 to)
    {
        var centre = chosen.Aggregate(Vector3.zero, (s, t) => s + t.Position) / chosen.Count;
        var ahead = to - centre;
        ahead.y = 0;
        ahead = ahead.sqrMagnitude > 1 ? ahead.normalized : Vector3.forward;
        var side = new Vector3(ahead.z, 0, -ahead.x);
        var line = chosen.OrderBy(t => Vector3.Dot(t.Position - centre, side)).ToList(); // keeps their order, so paths don't cross
        int sent = 0;
        for (int i = 0; i < line.Count; i++)
        {
            var spot = to + side * ((i - (line.Count - 1) / 2f) * 12f);
            spot = Ground(new Ray(spot + Vector3.up * 300, Vector3.down)) ?? spot;
            attacking.Remove(line[i].Pointer);
            if (Battle.SendTo(line[i], spot, ahead)) sent++;
        }
        Say(sent == chosen.Count ? $"{sent} tanks on the move." : $"{sent} of {chosen.Count} tanks on the move (the rest can't take orders).");
    }

    /// The selected tanks back to the game's own AI: no orders of yours, its own orders and formations again.
    void FreeChosen()
    {
        foreach (var t in chosen) { Battle.Free(t); attacking.Remove(t.Pointer); }
        Say($"{chosen.Count} tanks back to the game's AI.");
        nextDraw = nextLook = 0;
    }

    void ForceStopChosen()
    {
        if (chosen.Count == 0) { Say("Select one or more AI tanks to force stop."); return; }
        if (puppet != null && Chosen(puppet)) ReleasePuppet();
        int stopped = 0;
        foreach (var tank in chosen)
            if (Battle.ForceStop(tank)) { attacking.Remove(tank.Pointer); stopped++; }
        Say($"{stopped} of {chosen.Count} tanks held in place. They can still aim and fire; a new move or attack order releases them.");
        nextDraw = nextLook = 0;
    }

    void DriveChosen()
    {
        if (chosen.Count != 1) { Say("Select one tank to drive."); return; }
        var tank = chosen[0];
        if (!Battle.Drive(tank)) { Say("Couldn't put you in that tank."); return; }
        chosen.Clear();
        attacking.Remove(tank.Pointer);
        StopCommand();
    }

    void ToChosen()
    {
        var spots = (chosen.Count > 0 ? chosen : seen).Select(t => t.Position).ToList();
        if (spots.Count == 0 || view == null) return;
        var over = TopView(spots, view.transform.position);
        pitch = 89;
        view.transform.SetPositionAndRotation(over.At + Vector3.up * over.Height, Quaternion.Euler(pitch, yaw, 0));
    }

    /// For each selected tank (every tank with P): its planned route, the rest of its editor path, the line to its
    /// target, and a ring around it. The lines are kept and reused, not made anew each time.
    void DrawRoutes()
    {
        drawnUsed = 0;
        foreach (var t in seen)
        {
            if (t == null) continue;
            bool picked = Chosen(t);
            if (!picked && !allRoutes) continue;
            var route = Battle.Route(t);
            if (route.Count > 1) Trail(route, new Color(0.2f, 0.9f, 1f), picked ? 0.7f : 0.4f);
            var (path, target) = Battle.Plan(t);
            if (path.Count > 0) Trail(path.Prepend(t.Position).ToList(), Color.yellow, 0.4f);
            var enemy = attacking.TryGetValue(t.Pointer, out var given) && given != null ? given : target;
            if (enemy != null) Trail(new List<Vector3> { t.Position, enemy.Position }, new Color(1f, 0.2f, 0.1f), 0.3f);
            if (picked)
                Trail(Enumerable.Range(0, 25).Select(i => t.Position + Quaternion.Euler(0, i * 15, 0) * Vector3.forward * 5).ToList(),
                      new Color(0.3f, 1f, 0.4f), 0.3f);
        }
        for (int i = drawnUsed; i < drawn.Count; i++) if (drawn[i] != null && drawn[i].gameObject.activeSelf) drawn[i].gameObject.SetActive(false);
    }

    void Trail(List<Vector3> points, Color colour, float width)
    {
        if (drawnUsed == drawn.Count || drawn[drawnUsed] == null)
        {
            var line = new GameObject("Battle Editor route").AddComponent<LineRenderer>();
            if (drawnUsed == drawn.Count) drawn.Add(line); else drawn[drawnUsed] = line;
        }
        var l = drawn[drawnUsed++];
        if (!l.gameObject.activeSelf) l.gameObject.SetActive(true);
        l.widthMultiplier = width;
        l.positionCount = points.Count;
        for (int i = 0; i < points.Count; i++) l.SetPosition(i, points[i] + Vector3.up * 1.5f);
        Colour(l.gameObject, colour);
    }

    // ---------- force control: one tank's drive, guns and trigger yours ----------

    VehicleBehaviour? puppet;
    bool aimAtMouse = true;
    float cruise;

    void TakeChosen()
    {
        if (chosen.Count != 1) { Say("Select one tank to take control of."); return; }
        if (puppet != null) Puppet.Release(puppet);
        puppet = chosen[0];
        var state = Puppet.Take(puppet, Battle.UnitOf(puppet)?.Id ?? "tank");
        cruise = 0;
        state.Turret = 0; state.Gun = 0;
        Battle.Free(puppet); // no orders of yours or the game's on it while you drive it
        Say("Force control: arrow keys drive, the guns follow the mouse (or the sliders), G fires. Release gives it back to its AI.");
    }

    void ReleasePuppet()
    {
        if (puppet != null) Puppet.Release(puppet);
        puppet = null;
    }

    /// Arrow keys: throttle and steering while held (else the cruise throttle, straight). The mouse: where the guns aim,
    /// over the map. G: fire.
    void PuppetKeys(Keyboard keys, Mouse? mouse, bool overPanel)
    {
        if (puppet == null || Puppet.Of(puppet) is not { } s) { puppet = null; return; }
        s.Throttle = keys.upArrowKey.isPressed ? 1 : keys.downArrowKey.isPressed ? -1 : cruise;
        s.Steer = keys.rightArrowKey.isPressed ? 1 : keys.leftArrowKey.isPressed ? -1 : 0;
        if (aimAtMouse && mouse != null && view != null && !overPanel)
        {
            var ray = view.ScreenPointToRay(mouse.position.ReadValue());
            foreach (var h in Physics.RaycastAll(ray, 5000).OrderBy(h => h.distance))
            {
                if (h.collider == null || h.collider.isTrigger || h.collider.transform.IsChildOf(puppet.transform.root)) continue;
                s.AimAt = h.point;
                break;
            }
        }
        else if (!aimAtMouse) s.AimAt = null;
        if (keys.gKey.wasPressedThisFrame) s.Shots++; // (F flies the camera down)
    }

    void PuppetPanel()
    {
        if (puppet == null || Puppet.Of(puppet) is not { } s) return;
        float height = 2 * Ui.Pad + 32 + 2 * 34 + 36 + (aimAtMouse ? 32 : 72) + 36;
        var box = Ui.Panel(new Rect(Ui.W - 12 - Inspector, Bar + 12, Inspector, height));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Close(head.TakeRight(26, 0), ReleasePuppet, "Release: back to its AI");
        Ui.Label(head, $"Driving {s.Name} · {TankSide(puppet)}", Ui.Heading, bold: true);
        var checks1 = r.TakeTop(28).Columns(2);
        Ui.Check(checks1[0], s.Drive, "Drive", () => { s.Drive = !s.Drive; Puppet.Changed(); }, "Off: its AI drives");
        Ui.Check(checks1[1], s.Aim, "Aim", () => { s.Aim = !s.Aim; Puppet.Changed(); }, "Off: its AI aims");
        var checks2 = r.TakeTop(28).Columns(2);
        Ui.Check(checks2[0], s.HoldFire, "Hold fire", () => { s.HoldFire = !s.HoldFire; Puppet.Changed(); }, "Its AI won't shoot either");
        Ui.Check(checks2[1], aimAtMouse, "Aim at mouse", () => { aimAtMouse = !aimAtMouse; if (!aimAtMouse) s.AimAt = null; }, "Off: aim with the sliders");
        Ui.Slider(r.TakeTop(Ui.Row), cruise, -1, 1, $"Cruise  {cruise:0.00}", v => cruise = MathF.Round(v * 20) / 20, "Throttle when no arrow key is held");
        if (!aimAtMouse)
        {
            Ui.Slider(r.TakeTop(Ui.Row), s.Turret, -180, 180, $"Turret  {s.Turret:0}° from the front", v => s.Turret = MathF.Round(v));
            Ui.Slider(r.TakeTop(Ui.Row), s.Gun, -20, 45, $"Gun  {s.Gun:0}° up", v => s.Gun = MathF.Round(v));
        }
        else Ui.Label(r.TakeTop(26), "Arrow keys drive · the guns aim at the mouse · G fires", Ui.Small, Ui.Dim);
        var buttons = r.TakeTop(Ui.Row).Columns(3, 4);
        Ui.Button(buttons[0], "Fire", () => s.Shots++, Ui.Look.Primary, tip: "G");
        Ui.Button(buttons[1], "Stop", () => { cruise = 0; s.Throttle = 0; s.Steer = 0; });
        Ui.Button(buttons[2], "Look at it", () =>
        {
            if (view == null) return;
            var p = puppet.Position; pitch = 35;
            view.transform.SetPositionAndRotation(p + Quaternion.Euler(0, yaw, 0) * new Vector3(0, 12, -22), Quaternion.Euler(pitch, yaw, 0));
        });
    }

    void CommandPanels()
    {
        if (Battle.Mode == null || view == null) return;
        foreach (var (t, name) in names)
            if (t != null && OnScreen(t, out var s))
            {
                var p = Ui.ToLogical(new Vector2(s.x, s.y));
                float width = Ui.Width(name, Ui.Small) + 14;
                var tag = new Rect(p.x - width / 2, p.y - 32, width, 22);
                Ui.Fill(tag, new Color(0, 0, 0, 0.55f));
                Ui.Label(tag, name, Ui.Small, Ui.Ink, Ui.Center);
            }
        // The box being dragged (screen pixels, counted up from the bottom).
        var mouse = Mouse.current;
        if (boxFrom is { } from && mouse != null && Vector2.Distance(from, mouse.position.ReadValue()) > 6)
        {
            var start = Ui.ToLogical(from); var end = Ui.ToLogical(mouse.position.ReadValue());
            var area = Rect.MinMaxRect(Math.Min(start.x, end.x), Math.Min(start.y, end.y), Math.Max(start.x, end.x), Math.Max(start.y, end.y));
            Ui.Fill(area, new Color(Ui.Amber.r, Ui.Amber.g, Ui.Amber.b, 0.12f), square: true);
            Ui.Fill(new Rect(area.x, area.y, area.width, 1), Ui.Amber, square: true);
            Ui.Fill(new Rect(area.x, area.yMax - 1, area.width, 1), Ui.Amber, square: true);
            Ui.Fill(new Rect(area.x, area.y, 1, area.height), Ui.Amber, square: true);
            Ui.Fill(new Rect(area.xMax - 1, area.y, 1, area.height), Ui.Amber, square: true);
        }

        // Across the top: the battle's clock and what applies to all of it.
        var bar = new Rect(0, 0, Ui.W, Bar);
        Ui.Fill(bar, Ui.Back, square: true, blocks: true);
        Ui.Fill(new Rect(0, Bar - 1, Ui.W, 1), Ui.Edge, square: true);
        Ui.Block(bar);
        var top = bar.Inset(10, 8);
        Ui.Label(top.TakeLeft(170), "Command view", Ui.Heading, bold: true);
        Ui.Label(top.TakeLeft(300), $"{seen.Count} tanks · {chosen.Count} selected" + (paused ? " · paused" : ""), Ui.Body, paused ? Ui.Amber : Ui.Dim);
        Ui.Button(top.TakeRight(150), "Back to driving", () => StopCommand(), Ui.Look.Quiet, tip: $"{Plugin.CommandKey} too");
        Ui.Button(top.TakeRight(110), paused ? "Resume" : "Pause", () => Pause(!paused), paused ? Ui.Look.Primary : Ui.Look.Normal, tip: "Space");
        if (Battle.Playing != null)
            Ui.Button(top.TakeRight(150), "Record battle", RecordRunningBattle, tip: "Record a replay from now, without restarting the battle");

        // The left panel: what the selected tanks do.
        var box = Ui.Panel(new Rect(12, Bar + 12, Side, Ui.H - Bar - 12 - 42));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Label(head, "Orders", Ui.Heading, bold: true);
        Ui.Label(head, chosen.Count == 0 ? "none selected" : $"{chosen.Count} selected", Ui.Small, Ui.Dim, Ui.Right);
        bool ffa = Battle.Playing?.FreeForAll == true;
        Ui.Segments(r.TakeTop(Ui.Row), new[] { "All", ffa ? "Blue group" : "Blue", ffa ? "Red group" : "Red" }, showTeam + 1, i => showTeam = i - 1,
            new[] { Ui.Amber, Ui.Blue, Ui.Red }, "Which tanks a click or a box picks");
        var row1 = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(row1[0], "Select all", () => { chosen.Clear(); chosen.AddRange(seen.Where(Pickable)); nextDraw = nextLook = 0; });
        Ui.Button(row1[1], allRoutes ? "Lines: all" : "Lines: selected", () => { allRoutes = !allRoutes; nextDraw = nextLook = 0; }, on: allRoutes,
            tip: "Show every tank's route and target, or the selected ones' (P)");
        var row2 = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(row2[0], "Force stop", ForceStopChosen, tip: "Hold position; a new move or attack releases it");
        Ui.Button(row2[1], "Release to AI", FreeChosen, tip: "Drop your orders: the game's AI takes over");
        var row3 = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(row3[0], "Drive it", DriveChosen, tip: "Get into the selected tank yourself");
        bool controlling = puppet != null && chosen.Count == 1 && chosen[0].Pointer == puppet.Pointer;
        Ui.Button(row3[1], controlling ? "Controlling" : "Take control", TakeChosen, on: controlling,
            tip: "Drive and aim the selected tank from up here (arrow keys, mouse, G)");
        r.TakeTop(2);
        Ui.Check(r.TakeTop(28), Battle.OverrideGame, "Override the game's orders", () => Battle.OverrideGame = !Battle.OverrideGame,
            "Tanks you gave orders to ignore the game's own (marked *)");
        var sight = r.TakeTop(Ui.Row);
        Ui.Label(sight.TakeLeft(90), "AI sight", Ui.Body, Ui.Dim);
        string[] sights = { $"Auto (1 in {Battle.SightNow})", "Every frame", "1 in 2 frames", "1 in 3 frames" };
        Ui.Dropdown(sight, "ai sight", sights[Battle.SightEvery], sights, Battle.SightEvery, i => Battle.SightEvery = i,
            "How often the AI looks for targets: less often runs big battles faster");
        var help = r.TakeTop(28);
        if (Ui.Section(help, "command help", "Mouse and keys", startOpen: false))
        {
            Ui.Label(r.TakeTop(112), "Left click or drag a box: select (Shift adds) · Esc: none\n"
                + (ffa ? "Right click the ground: move · right click a tank: attack\n" : "Right click the ground: move · right click an enemy: attack\n")
                + "Right drag: look · middle drag: pan · wheel: zoom\nSpace: pause · P: all lines · T: look at the selected",
                Ui.Small, Ui.Dim, wrap: true);
        }
        Ui.Label(r.TakeBottom(20), $"{1000 / Math.Max(1, frameMs):0} fps · {physicsPerFrame:0.0} physics steps · {Battle.AICount} AIs · mod {modMs:0.00} ms",
            Ui.Small, Ui.Dim);
        PuppetPanel();
    }
}
