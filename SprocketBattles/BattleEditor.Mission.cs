using Sprocket;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SprocketBattles;

/// The editor's Mission tab: zones (named circles rules refer to), AT mines, obstacles, and the rules ("when this
/// happens, do that") on the map; and, in the battle, the mission's messages and its end banner.
public sealed partial class BattleEditor
{
    enum MissionTool { None, Zone, Mine, Hedgehog, Block, ATGun, Erase }
    MissionTool missionTool;
    object? missionPick;                 // the zone, mine or obstacle picked
    int minefield = 12;                  // mines a "fill the zone" lays
    int atGun, atTeam = 1;               // the AT gun the AT gun tool places, and for which team

    /// The AT guns to place: the game's own (its scenarios' AT guns) and your designs named like one.
    List<(string Path, string Name)> ATGuns() => allDesigns.Where(d => Files.IsATGun(d.Path)).ToList();
    float nextMarks;
    bool marksDirty;
    readonly List<GameObject> marks = new();

    MissionData M => file.Mission ??= new MissionData();

    void ClearMarks()
    {
        cameraWidgets.Clear();
        foreach (var o in marks) Drop(o);
        marks.Clear();
        foreach (var key in pickable.Where(p => p.Value.Part is Part.Zone or Part.Mine or Part.Obstacle or Part.CamKey).Select(p => p.Key).ToList()) pickable.Remove(key);
    }

    // ---------- on the map ----------

    static readonly Color ZoneColour = new(0.95f, 0.75f, 0.2f), PickedColour = new(1f, 1f, 0.6f);

    void MissionMarks()
    {
        var m = M;
        for (int i = 0; i < m.Zones.Count; i++)
        {
            var z = m.Zones[i];
            if (Hidden(z)) continue;
            bool picked = missionPick == z;
            var c = Files.Vector(z.Center);
            var colour = picked ? PickedColour : ZoneColour;
            // The ring: short posts around it (they follow the ground), a post in the middle to pick it by, and a ball
            // on its edge to drag its size by.
            for (int k = 0; k < 36; k++)
            {
                var a = Quaternion.Euler(0, k * 10, 0) * Vector3.forward * z.Radius;
                var b = Quaternion.Euler(0, (k + 1) * 10, 0) * Vector3.forward * z.Radius;
                var pa = Mission.Ground(c + a); var pb = Mission.Ground(c + b);
                marks.Add(Line(pa, pb, 0.4f, picked ? 0.5f : 0.3f, colour));
            }
            Mark(PrimitiveType.Cylinder, c + Vector3.up * 2, new Vector3(1.2f, 2f, 1.2f), colour, new Hit(null, Part.Zone, i));
            Mark(PrimitiveType.Sphere, Mission.Ground(c + Vector3.right * z.Radius) + Vector3.up, Vector3.one * 2.2f, colour, new Hit(null, Part.Zone, -1 - i));
        }
        for (int i = 0; i < m.Mines.Count; i++)
            if (!Hidden(m.Mines[i])) Mark(PrimitiveType.Cylinder, Files.Vector(m.Mines[i].Position) + Vector3.up * 0.15f, new Vector3(1.6f, 0.15f, 1.6f),
                 missionPick == m.Mines[i] ? PickedColour : new Color(0.75f, 0.2f, 0.15f), new Hit(null, Part.Mine, i));
        for (int i = 0; i < m.Obstacles.Count; i++)
        {
            if (Hidden(m.Obstacles[i])) continue;
            var o = Mission.Build(m.Obstacles[i], live: false);
            o.name = "Battle Editor obstacle marker";
            var pick = o.AddComponent<BoxCollider>();
            pick.center = new Vector3(0, 0.8f, 0); pick.size = new Vector3(2.2f, 1.6f, 2.2f);
            pickable[o.Pointer] = new Hit(null, Part.Obstacle, i);
            marks.Add(o);
            if (missionPick == m.Obstacles[i]) Mark(PrimitiveType.Sphere, Files.Vector(m.Obstacles[i].Position) + Vector3.up * 2.5f, Vector3.one * 0.6f, PickedColour, null);
        }
    }

    void Mark(PrimitiveType shape, Vector3 at, Vector3 size, Color colour, Hit? hit)
    {
        var o = GameObject.CreatePrimitive(shape);
        o.name = "Battle Editor mark";
        o.transform.position = at;
        o.transform.localScale = size;
        Colour(o, colour);
        if (hit != null) pickable[o.Pointer] = hit; else NoCollider(o);
        marks.Add(o);
    }

    /// The marks again soon (a drag changes them many times a second).
    void MarksChanged() { marksDirty = true; }

    // What a drag on the Mission tab moves.
    enum MissionDrag { None, Zone, ZoneSize, Mine, Obstacle }
    MissionDrag missionDrag;

    /// Mouse on the map in the Mission tab: with a tool, click the ground to add (a zone, a mine, an obstacle) or a thing
    /// to erase it; without, click a thing to pick it and drag to move it (a zone's edge ball sizes it).
    void MissionMap(Mouse? mouse, bool overPanel)
    {
        var cam = view;
        if (mouse == null || cam == null) return;
        var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
        var m = M;
        if (mouse.leftButton.wasPressedThisFrame && !overPanel)
        {
            var hit = Pick(ray);
            if (missionTool == MissionTool.Erase)
            {
                if (hit != null && Thing(hit) is { } gone) { Erase(gone); Rebuild(); }
                return;
            }
            if (hit is { Part: Part.Zone or Part.Mine or Part.Obstacle } h)
            {
                missionPick = Thing(h);
                missionDrag = h.Part switch { Part.Zone => h.Index < 0 ? MissionDrag.ZoneSize : MissionDrag.Zone, Part.Mine => MissionDrag.Mine, _ => MissionDrag.Obstacle };
                Rebuild();
            }
            else if (hit is { Part: Part.Body, Unit: { } unit }) { tab = Tab.Tanks; Select(unit); Say($"{unit.Id} picked (Tanks tab)."); }
            else if (Ground(ray) is { } at)
            {
                var spot = Files.Array(at);
                switch (missionTool)
                {
                    case MissionTool.Zone:
                        var z = new Zone { Id = m.NewZoneId(), Center = spot };
                        z.Name = $"Zone {z.Id[1..]}";
                        m.Zones.Add(z); missionPick = z; missionDrag = MissionDrag.ZoneSize;
                        break;
                    case MissionTool.Mine: var mine = new Mine { Position = spot }; m.Mines.Add(mine); missionPick = mine; break;
                    case MissionTool.Hedgehog:
                    case MissionTool.Block:
                        var o = new Obstacle { Kind = missionTool == MissionTool.Block ? "block" : "hedgehog", Position = spot, Yaw = yaw };
                        m.Obstacles.Add(o); missionPick = o; missionDrag = MissionDrag.Obstacle;
                        break;
                    case MissionTool.ATGun:
                        var guns = ATGuns();
                        if (guns.Count == 0) { Say("No AT guns found (the game's own are in its Blueprints\\Vehicles folder)."); break; }
                        var gun = new BattleUnit { Id = file.NewId(), Team = atTeam, Blueprint = guns[atGun % guns.Count].Path, Position = spot, Yaw = yaw };
                        file.Units.Add(gun);
                        Say($"{gun.Id}: {guns[atGun % guns.Count].Name} for team {atTeam + 1}. It's a unit like the tanks: turn it or give it a target in the Tanks tab.");
                        break;
                    default: missionPick = null; break;
                }
                Rebuild();
            }
        }
        if (!mouse.leftButton.isPressed)
        {
            if (missionDrag != MissionDrag.None) { missionDrag = MissionDrag.None; Rebuild(); }
        }
        else if (missionDrag != MissionDrag.None && Ground(ray) is { } to)
        {
            switch (missionPick)
            {
                case Zone z when missionDrag == MissionDrag.ZoneSize: z.Radius = Math.Clamp((to - Files.Vector(z.Center)).Flat().magnitude, 5, 1000); break;
                case Zone z: z.Center = Files.Array(to); break;
                case Mine mine: mine.Position = Files.Array(to); break;
                case Obstacle o: o.Position = Files.Array(to); break;
            }
            MarksChanged();
        }
        if (marksDirty && Time.unscaledTime >= nextMarks) { marksDirty = false; nextMarks = Time.unscaledTime + 0.1f; Rebuild(); }
    }

    object? Thing(Hit h) => h.Part switch
    {
        Part.Zone => M.Zones.ElementAtOrDefault(h.Index < 0 ? -1 - h.Index : h.Index),
        Part.Mine => M.Mines.ElementAtOrDefault(h.Index),
        Part.Obstacle => M.Obstacles.ElementAtOrDefault(h.Index),
        _ => null,
    };

    void Erase(object thing)
    {
        var m = M;
        switch (thing)
        {
            case Zone z:
                m.Zones.Remove(z);
                m.Rules.RemoveAll(r => r.Zone == z.Id || r.Then.Zone == z.Id);
                Say($"{Mission.Name(z)} and the rules using it removed.");
                break;
            case Mine mine: m.Mines.Remove(mine); break;
            case Obstacle o: m.Obstacles.Remove(o); break;
        }
        if (missionPick == thing) missionPick = null;
    }

    void RemoveMissionPick() { if (missionPick != null) { Erase(missionPick); Rebuild(); } }

    void TurnObstacle(float by)
    {
        if (missionPick is Obstacle o) { o.Yaw = (o.Yaw + by + 360) % 360; Rebuild(); }
    }

    /// Mines spread over the picked zone, none closer than 6 m to another.
    void FillZone(Zone z, int count)
    {
        var c = Files.Vector(z.Center);
        var placed = new List<Vector3>();
        for (int tries = 0; placed.Count < count && tries < count * 40; tries++)
        {
            var r = UnityEngine.Random.insideUnitCircle * z.Radius;
            var at = c + new Vector3(r.x, 0, r.y);
            if (placed.Any(p => (p - at).Flat().magnitude < 6)) continue;
            placed.Add(at);
            M.Mines.Add(new Mine { Position = Files.Array(Mission.Ground(at)) });
        }
        Say($"{placed.Count} mines laid in {Mission.Name(z)}.");
        Rebuild();
    }

    // ---------- the panels ----------

    /// The left panel: the tools, the picked thing, the zones, and the way to the player tank limits.
    void MissionPanels()
    {
        var m = M;
        var box = Ui.Panel(new Rect(12, Bar + 12, Side + 40, Ui.H - Bar - 12 - 42));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Label(head, "Mission", Ui.Heading, bold: true);
        Ui.Label(head, $"{m.Rules.Count} rules · {m.Zones.Count} zones · {m.Mines.Count} mines", Ui.Small, Ui.Dim, Ui.Right);
        var limits = r.TakeBottom(Ui.Row, Ui.Gap + 4);
        Ui.Button(limits, file.PickCapacity > 0 ? $"Player tank limits · {file.PickCapacity} chosen" : "Player tank limits", () => playerLimitsOpen = true,
            tip: "How many tanks the player chooses at Play, their budget and eras");
        Ui.Fill(new Rect(limits.x, limits.y - 6, limits.width, 1), Ui.Edge, square: true);

        // The tools: pick one, then click the ground.
        void Tool(Rect cell, MissionTool which, string text, string tip) =>
            Ui.Button(cell, text, () => missionTool = missionTool == which ? MissionTool.None : which, on: missionTool == which, tip: tip);
        var tools1 = r.TakeTop(Ui.Row).Columns(3, 4);
        Tool(tools1[0], MissionTool.Zone, "Zone", "A named circle rules can talk about: click its middle, drag its size");
        Tool(tools1[1], MissionTool.Mine, "Mine", "An anti-tank mine, set off by a vehicle on it");
        Tool(tools1[2], MissionTool.Hedgehog, "Hedgehog", "A Czech hedgehog: breaks like the game's");
        var tools2 = r.TakeTop(Ui.Row).Columns(3, 4);
        Tool(tools2[0], MissionTool.Block, "Block", "A concrete block that doesn't break");
        Tool(tools2[1], MissionTool.ATGun, "AT gun", "An anti-tank gun: a unit like the tanks");
        Tool(tools2[2], MissionTool.Erase, "Erase", "Click a zone, mine or obstacle to remove it");
        r.TakeTop(2);

        // The picked thing (or, with the AT gun tool, which gun and team it places).
        var guns = missionTool == MissionTool.ATGun ? ATGuns() : new();
        switch (missionTool == MissionTool.ATGun ? "gun" : missionPick)
        {
            case "gun":
                Ui.Label(r.TakeTop(24), "AT gun: click the ground to place one", Ui.Body, bold: true);
                if (guns.Count == 0) { Ui.Label(r.TakeTop(40), "No AT guns found. The game's own are in its Blueprints\\Vehicles folder.", Ui.Small, Ui.Dim, wrap: true); break; }
                Ui.Dropdown(r.TakeTop(Ui.Row), "at gun", guns[atGun % guns.Count].Name, guns.Select(g => g.Name).ToList(), atGun % guns.Count, i => atGun = i);
                Ui.Segments(r.TakeTop(Ui.Row), new[] { "Blue team", "Red team" }, atTeam, t => atTeam = t, new[] { Ui.Blue, Ui.Red });
                Ui.Label(r.TakeTop(40), "Your designs count as AT guns when named ... AT gun. Turn it or give it a target in the Tanks tab.", Ui.Small, Ui.Dim, wrap: true);
                break;
            case Zone z:
                Ui.Label(r.TakeTop(24), "Zone", Ui.Body, bold: true);
                Ui.TextBox(r.TakeTop(Ui.Row), "zone name", z.Name, v => z.Name = v, "Name it (rules show this name)");
                Ui.Slider(r.TakeTop(Ui.Row), z.Radius, 5, 300, $"Radius  {z.Radius:0} m", v => { z.Radius = MathF.Round(v); MarksChanged(); },
                    "Or drag the ball on its edge");
                var mines = r.TakeTop(Ui.Row);
                Ui.Button(mines.TakeRight(130), "Lay minefield", () => FillZone(z, minefield), tip: "Mines spread over the zone, 6 m apart at least");
                Ui.Stepper(mines, $"{minefield} mines", () => minefield = Math.Max(1, minefield - 4), () => minefield = Math.Min(200, minefield + 4));
                Ui.Button(r.TakeTop(Ui.Row), "Remove zone and its rules", () => { Erase(z); Rebuild(); }, Ui.Look.Danger);
                break;
            case Mine mine:
                Ui.Label(r.TakeTop(24), "Anti-tank mine", Ui.Body, bold: true);
                Ui.Slider(r.TakeTop(Ui.Row), mine.Power, 1000, 20000, $"Blast  {mine.Power:0}", v => mine.Power = MathF.Round(v / 250) * 250,
                    "The game's own mines: 5000");
                Ui.Button(r.TakeTop(Ui.Row), "Remove mine", () => { Erase(mine); Rebuild(); }, Ui.Look.Danger);
                break;
            case Obstacle o:
                Ui.Label(r.TakeTop(24), o.Kind == "block" ? "Concrete block" : "Czech hedgehog", Ui.Body, bold: true);
                var turn = r.TakeTop(Ui.Row);
                Ui.Label(turn.TakeLeft(64), "Turn", Ui.Body, Ui.Dim);
                Ui.Stepper(turn, $"{o.Yaw:0}°", () => TurnObstacle(-15), () => TurnObstacle(15), "15° a step (Q / E; Shift: 1°)");
                var kind = r.TakeTop(Ui.Row).Columns(2);
                Ui.Button(kind[0], o.Kind == "block" ? "Make it a hedgehog" : "Make it a block", () => { o.Kind = o.Kind == "block" ? "hedgehog" : "block"; Rebuild(); });
                Ui.Button(kind[1], "Remove", () => { Erase(o); Rebuild(); }, Ui.Look.Danger);
                break;
            default:
                Ui.Label(r.TakeTop(44), "Nothing picked. Pick a tool and click the ground, or click a zone, mine or obstacle on the map.",
                    Ui.Small, Ui.Dim, wrap: true);
                break;
        }
        r.TakeTop(2);

        // The zones, to pick and fly to.
        if (Ui.Section(r.TakeTop(28), "mission zones", "Zones", note: m.Zones.Count == 0 ? "none yet" : null))
        {
            if (m.Zones.Count == 0) Ui.Label(r.TakeTop(40), "Zones are the places rules talk about: enter it, hold it, shell it, send tanks to it.", Ui.Small, Ui.Dim, wrap: true);
            else Ui.List(r, "zone list", m.Zones.Count, 28, (i, row) =>
            {
                var z = m.Zones[i];
                Ui.Item(row, Mission.Name(z), $"{z.Radius:0} m", missionPick == z, () => { missionPick = z; FlyTo(Files.Vector(z.Center), z.Radius * 3); Rebuild(); },
                    "Pick it and fly there");
            });
        }
        RulesPanel();
    }

    /// The camera over `at`, looking down at an angle from `height` up.
    void FlyTo(Vector3 at, float height)
    {
        if (view == null) return;
        pitch = 60;
        height = Math.Clamp(height, 40, 900);
        var back = Quaternion.Euler(0, yaw, 0) * Vector3.back * (height / MathF.Tan(60 * Mathf.Deg2Rad));
        view.transform.SetPositionAndRotation(at + Vector3.up * height + back, Quaternion.Euler(pitch, yaw, 0));
    }

    static string Describe(string when) => when switch
    {
        "time" => "time passes", "destroyed" => "a tank is destroyed", "wipedOut" => "a team is wiped out", "losses" => "a team loses",
        "teamEnters" => "a team enters", "unitEnters" => "a tank enters", "holds" => "a team holds", _ => when,
    };

    static string DescribeAction(string what) => what switch
    {
        "message" => "show a message", "victory" => "VICTORY", "defeat" => "DEFEAT", "artillery" => "artillery on", "reserves" => "reserves arrive",
        "teamTo" => "send a team to", "unitTo" => "send a tank to", _ => what,
    };

    /// The rules, a card each: "When <condition>" and "then <action>", every part a dropdown or a box.
    void RulesPanel()
    {
        var m = M;
        float width = Math.Min(600, Ui.W - Side - 40 - 60 - Inspector);
        const float card = 2 * Ui.Row + 3 * Ui.Gap + 8;
        // As tall as its rules, no taller than the screen: no rules is one line, not a column over the map.
        float height = Math.Min(Ui.H - Bar - 12 - 42, 2 * Ui.Pad + 48 + (m.Rules.Count == 0 ? 44 : m.Rules.Count * card));
        var box = Ui.Panel(new Rect(Ui.W - 24 - Inspector - width, Bar + 12, width, height));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(28);
        Ui.Button(head.TakeRight(110, 0), "+ Add rule", () =>
        {
            m.Rules.Add(new Rule { When = "time", Seconds = 10, Then = new RuleAction { Do = "message", Text = "The battle begins." } });
            Ui.ShowRow("rules", m.Rules.Count - 1, 1);
        }, tip: "When something happens, do something (once)");
        Ui.Label(head, $"Rules · {m.Rules.Count}", Ui.Heading, bold: true);
        Ui.Label(r.TakeTop(20), "When this happens, do that. Each rule runs once.", Ui.Small, Ui.Dim);
        if (m.Rules.Count == 0)
        {
            Ui.Label(r.TakeTop(44), "No rules: the battle is the game's own, fought to the last tank.", Ui.Body, Ui.Dim, wrap: true);
            return;
        }
        var units = file.Units.Select(u => u.Id).ToList();
        var zoneIds = m.Zones.Select(z => z.Id).ToList();
        var zoneNames = m.Zones.Select(z => Mission.Name(z)).ToList();
        var conditions = Mission.Conditions.ToList();
        var actions = Mission.Actions.ToList();
        var teams = new[] { "Team 1", "Team 2" };
        Ui.List(r, "rules", m.Rules.Count, card, (i, area) =>
        {
            var rule = m.Rules[i];
            var a = rule.Then;
            var inner = area.Inset(0, 3);
            Ui.Fill(inner, new Color(1, 1, 1, 0.03f));
            var rows = inner.Inset(8, 4);
            var when = rows.TakeTop(Ui.Row);
            Ui.Close(when.TakeRight(28, 0), () => m.Rules.Remove(rule), "Remove this rule");
            Ui.Label(when.TakeLeft(74), $"{i + 1}  When", Ui.Body, Ui.Dim);
            Ui.Dropdown(when.TakeLeft(168), $"rule {i} when", Describe(rule.When), conditions.Select(Describe).ToList(), conditions.IndexOf(rule.When),
                k => { rule.When = conditions[k]; if (rule.When is "time" or "holds" && rule.Seconds < 1) rule.Seconds = 30; });
            void Team(ref Rect line, string id, int now, Action<int> set) => Ui.Dropdown(line.TakeLeft(96), id, teams[now % 2], teams, now % 2, set);
            void Unit(ref Rect line, string id, string? now, Action<string> set)
            {
                if (units.Count == 0) { Ui.Label(line.TakeLeft(110), "no tanks", Ui.Body, Ui.Faint); return; }
                Ui.Dropdown(line.TakeLeft(96), id, now ?? "pick tank", units, now == null ? -1 : units.IndexOf(now), k => set(units[k]));
            }
            void ZoneOf(ref Rect line, string id, string? now, Action<string> set)
            {
                if (zoneIds.Count == 0) { Ui.Label(line.TakeLeft(130), "no zones yet", Ui.Body, Ui.Faint); return; }
                int at = now == null ? -1 : zoneIds.IndexOf(now);
                Ui.Dropdown(line.TakeLeft(130), id, at >= 0 ? zoneNames[at] : "pick zone", zoneNames, at, k => set(zoneIds[k]));
            }
            void Seconds(ref Rect line, string id, float now, Action<float> set) => Ui.NumberBox(line.TakeLeft(80), id, now, set, 0, 3600, "0", "Seconds", " s");
            switch (rule.When)
            {
                case "time": Seconds(ref when, $"rule {i} seconds", rule.Seconds, v => rule.Seconds = v); break;
                case "destroyed": Unit(ref when, $"rule {i} unit", rule.Unit, v => rule.Unit = v); break;
                case "wipedOut": Team(ref when, $"rule {i} team", rule.Team, v => rule.Team = v); break;
                case "losses":
                    Team(ref when, $"rule {i} team", rule.Team, v => rule.Team = v);
                    Ui.NumberBox(when.TakeLeft(96), $"rule {i} count", rule.Count, v => rule.Count = Math.Max(1, (int)v), 1, 64, "0", "Tanks lost", " tanks");
                    break;
                case "teamEnters": Team(ref when, $"rule {i} team", rule.Team, v => rule.Team = v); ZoneOf(ref when, $"rule {i} zone", rule.Zone, v => rule.Zone = v); break;
                case "unitEnters": Unit(ref when, $"rule {i} unit", rule.Unit, v => rule.Unit = v); ZoneOf(ref when, $"rule {i} zone", rule.Zone, v => rule.Zone = v); break;
                case "holds":
                    Team(ref when, $"rule {i} team", rule.Team, v => rule.Team = v);
                    ZoneOf(ref when, $"rule {i} zone", rule.Zone, v => rule.Zone = v);
                    Seconds(ref when, $"rule {i} seconds", rule.Seconds, v => rule.Seconds = v);
                    break;
            }
            var then = rows.TakeTop(Ui.Row);
            Ui.Label(then.TakeLeft(74), "   then", Ui.Body, Ui.Dim);
            Ui.Dropdown(then.TakeLeft(168), $"rule {i} do", DescribeAction(a.Do), actions.Select(DescribeAction).ToList(), actions.IndexOf(a.Do), k => a.Do = actions[k]);
            switch (a.Do)
            {
                case "message":
                case "victory":
                case "defeat":
                    Ui.TextBox(then, $"rule {i} text", a.Text, v => a.Text = v, a.Do == "message" ? "Type the message" : "A line under the banner");
                    break;
                case "artillery":
                    ZoneOf(ref then, $"rule {i} action zone", rule.ActionZone(m)?.Id, v => a.Zone = v);
                    Ui.NumberBox(then.TakeLeft(88), $"rule {i} shells", a.Shells, v => a.Shells = Math.Max(1, (int)v), 1, 200, "0", "How many shells", " shells");
                    var calibres = Mission.Calibres.Select(k => $"{k} mm").ToList();
                    int calibre = Math.Max(0, Array.IndexOf(Mission.Calibres, Mission.Calibre(a.Power)));
                    Ui.Dropdown(then.TakeLeft(90), $"rule {i} calibre", calibres[calibre], calibres, calibre, k => a.Power = Mission.PowerOf(Mission.Calibres[k]));
                    Seconds(ref then, $"rule {i} action seconds", a.Seconds, v => a.Seconds = Math.Max(1, v));
                    break;
                case "reserves": Team(ref then, $"rule {i} action team", a.Team, v => a.Team = v); break;
                case "teamTo": Team(ref then, $"rule {i} action team", a.Team, v => a.Team = v); ZoneOf(ref then, $"rule {i} action zone", rule.ActionZone(m)?.Id, v => a.Zone = v); break;
                case "unitTo": Unit(ref then, $"rule {i} action unit", a.Unit, v => a.Unit = v); ZoneOf(ref then, $"rule {i} action zone", rule.ActionZone(m)?.Id, v => a.Zone = v); break;
            }
        });
    }

    // ---------- in the battle ----------

    /// The mission's messages, and its end banner (the battle paused) with what to do next.
    void MissionOverlay()
    {
        float y = 64;
        foreach (var (text, _) in Mission.Messages.ToList())
        {
            float width = Math.Min(Ui.W - 40, Math.Max(360, Ui.Width(text) + 48));
            Ui.Box(new Rect((Ui.W - width) / 2f, y, width, 36), text);
            y += 42;
        }
        if (Mission.Banner is not { } banner) return;
        ShowCursor();
        Ui.Shade();
        var box = Ui.Panel(new Rect((Ui.W - 620) / 2f, Ui.H * 0.3f, 620, 230));
        var r = box.Inset(24, 20);
        Ui.Label(r.TakeTop(44), banner.Title, Ui.Big + 4, banner.Won ? Ui.Amber : Ui.Danger, Ui.Center, bold: true);
        Ui.Label(r.TakeTop(60), banner.Text, Ui.Body, Ui.Ink, Ui.Center, wrap: true);
        var buttons = r.TakeBottom(Ui.Row + 4);
        if (Gauntlet.IsCurrent(Battle.Playing))
        {
            var g = buttons.Columns(2);
            if (Gauntlet.CanRefit) Ui.Button(g[0], "Repair & refit", Gauntlet.Refit, Ui.Look.Primary);
            Ui.Button(g[1], "End run · Main menu", Gauntlet.EndRun);
            return;
        }
        var b = buttons.Columns(4);
        Ui.Button(b[0], "Edit battle", SwitchToEditMode);
        Ui.Button(b[1], "Play again", () =>
        {
            Mission.Dismiss();
            if (Battle.Mode is { } mode && Battle.Playing is { } again) Say(Battle.Play(mode, again) ?? "Playing again.");
        }, Ui.Look.Primary);
        Ui.Button(b[2], "Keep playing", () => Mission.Dismiss());
        Ui.Button(b[3], "Main menu", () => ReturnToMainMenu());
    }
}
