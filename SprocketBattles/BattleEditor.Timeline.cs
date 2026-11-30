using UnityEngine;
using UnityEngine.InputSystem;

namespace SprocketBattles;

/// The Cinematic tab's timeline along the bottom of the screen, as in video editing software: a time ruler with the
/// playhead (the time cursor), the cuts (which camera is shown when), a track of keys for each camera and each keyed
/// tank. Click or drag on the ruler or a track to move the playhead (the view follows the picked camera), drag a key to
/// retime it, drag a cut's edge to move it, click a track's name to pick it, + adds a key (or a cut) at the playhead.
/// The wheel zooms, Shift + wheel scrolls through time. Drawn with the Ui kit.
public sealed partial class BattleEditor
{
    float tlStart, tlSpan = 30;                   // the seconds the timeline shows
    float tlX0, tlX1;                             // where its time runs on screen, as last drawn
    Rect tlArea;
    // What a press on the timeline does (as last drawn): areas from the screen's top left, and the drag that follows.
    readonly List<(Rect Area, Func<Action<float>?> Press)> tlHits = new();
    Action<float>? tlDrag;
    Action? tlDone;

    const float TrackHeight = 26, Ruler = 26, Header = 190;

    float TimeAt(float x) => tlStart + (x - tlX0) / Math.Max(1, tlX1 - tlX0) * tlSpan;
    float XAt(float t) => tlX0 + (t - tlStart) / tlSpan * (tlX1 - tlX0);
    static float Snap(float t) => Math.Max(0, MathF.Round(t * 10) / 10);

    /// The tanks with a track: those with keys, and the picked one.
    List<BattleUnit> KeyedTanks() =>
        C.Replay != null ? new() : file.Units.Where(u => C.Tanks.Any(t => t.Unit == u.Id && t.Keys.Count > 0) || u == selected).ToList();

    /// The timeline along the bottom; returns its top edge (the panels above end there).
    float Timeline()
    {
        var c = C;
        tlHits.Clear();
        var tanks = KeyedTanks();
        int rows = 1 + Math.Max(1, c.Cameras.Count) + tanks.Count + (c.Replay != null ? 1 : 0);
        float height = Math.Min(Ruler + rows * TrackHeight + 16, Ui.H * 0.42f);
        var box = Ui.Panel(new Rect(12, Ui.H - 12 - height, Ui.W - 24, height));
        tlArea = box;
        tlX0 = box.x + Header + 10; tlX1 = box.xMax - 14;
        Ui.Scroll(box, by =>
        {
            float focus = TimeAt(Ui.Mouse.x);
            if (Keyboard.current?.shiftKey.isPressed == true) tlStart = Math.Max(0, tlStart - by * tlSpan * 0.1f);
            else
            {
                float span = Math.Clamp(tlSpan * (by > 0 ? 0.8f : 1.25f), 2, 600);
                tlStart = Math.Max(0, focus - (focus - tlStart) * span / tlSpan);
                tlSpan = span;
            }
        });
        float end = tlStart + tlSpan;
        var lineColour = new Color(1, 1, 1, 0.07f);

        // The playhead's time and steps, over the track names.
        var head = new Rect(box.x + 8, box.y + 5, Header - 4, Ruler - 6);
        Ui.Button(head.TakeLeft(30, 2), "-1", () => { scrub = Math.Max(0, scrub - 1); ScrubCameraView(scrub); }, Ui.Look.Quiet, tip: "Playhead back 1 s", size: Ui.Small);
        Ui.Button(head.TakeRight(30, 2), "+1", () => { scrub += 1; ScrubCameraView(scrub); }, Ui.Look.Quiet, tip: "Playhead on 1 s", size: Ui.Small);
        Ui.Label(head, $"{scrub:0.0} / {c.Length:0.0} s", Ui.Small, Ui.Ink, Ui.Center);

        // The ruler: a tick every step (1-2-5, at least 60 pixels apart), the time on each.
        var ruler = new Rect(tlX0, box.y + 5, tlX1 - tlX0, Ruler - 6);
        Ui.Fill(ruler, Ui.Field);
        float step = new[] { 0.1f, 0.2f, 0.5f, 1, 2, 5, 10, 20, 30, 60, 120 }.FirstOrDefault(s => s / tlSpan * (tlX1 - tlX0) >= 60, 300);
        for (float t = MathF.Ceiling(tlStart / step) * step; t <= end; t += step)
        {
            float x = XAt(t);
            Ui.Fill(new Rect(x, ruler.yMax - 7, 1, 7), Ui.Faint, square: true);
            Ui.Label(new Rect(x + 4, ruler.y, 56, ruler.height), step < 1 ? $"{t:0.0}" : $"{t:0}", Ui.Small, Ui.Dim);
        }
        tlHits.Add((ruler, () => Scrubbing()));

        float y = box.y + Ruler + 4;
        Rect Name(float at) => new(box.x + 8, at, Header - 38, TrackHeight - 3);
        Rect Plus(float at) => new(box.x + Header - 26, at, 24, TrackHeight - 3);
        Rect Track(float at) => new(tlX0, at, tlX1 - tlX0, TrackHeight - 3);
        bool Visible(float t) => t >= tlStart - 0.01f && t <= end + 0.01f;
        void Key(Rect area, bool picked, string label = "")
        {
            Ui.Fill(area, picked ? Ui.Amber : Color.Lerp(Ui.Ink, Ui.Dim, 0.35f));
            if (label.Length > 0) Ui.Label(area, label, Ui.Small, picked ? Ui.OnAmber : Ui.Back, Ui.Center, bold: true);
        }

        // Cuts: a bar for each stretch, named after the camera it shows; drag a cut's edge to move it.
        Ui.Label(Name(y), "Cuts", Ui.Body, Ui.Dim);
        Ui.Button(Plus(y), "+", AddCut, Ui.Look.Quiet, tip: "Cut to the picked camera at the playhead");
        var track = Track(y);
        Ui.Fill(track, lineColour);
        tlHits.Add((track, () => Scrubbing()));
        var cuts = c.Cuts.OrderBy(k => k.Time).ToList();
        float from = 0;
        int shown = 0;
        for (int i = 0; i <= cuts.Count; i++)
        {
            float to = i < cuts.Count ? cuts[i].Time : Math.Max(c.Length, from);
            float a = Math.Max(XAt(from), tlX0), b = Math.Min(XAt(to), tlX1);
            if (b - a > 4 && c.Cameras.Count > 0)
            {
                var bar = new Rect(a + 1, y + 2, b - a - 2, TrackHeight - 7);
                Ui.Fill(bar, shown == cam ? Color.Lerp(Ui.Raised, Ui.Amber, 0.25f) : Ui.Raised);
                Ui.Label(bar.Inset(6, 0), shown < c.Cameras.Count ? c.Cameras[shown].Name : "?", Ui.Small, Ui.Ink);
            }
            if (i < cuts.Count)
            {
                var cut = cuts[i];
                shown = cut.Camera;
                from = cut.Time;
                if (Visible(cut.Time))
                {
                    var edge = new Rect(XAt(cut.Time) - 4, y, 8, TrackHeight - 3);
                    Ui.Fill(new Rect(edge.x + 3, edge.y, 2, edge.height), Ui.Amber, square: true);
                    tlHits.Add((edge, () => Retime(cut.Time, v => cut.Time = v)));
                }
            }
        }
        y += TrackHeight;

        if (c.Replay is { } replay)
        {
            Ui.Label(Name(y), "Recording", Ui.Body, Ui.Dim);
            var recorded = Track(y);
            Ui.Fill(recorded, lineColour);
            float a = Math.Max(XAt(0), tlX0), b = Math.Min(XAt(replay.Duration), tlX1);
            if (b > a) Ui.Fill(new Rect(a, y + 4, b - a, TrackHeight - 11), new Color(Ui.Ink.r, Ui.Ink.g, Ui.Ink.b, 0.18f));
            tlHits.Add((recorded, () => Scrubbing()));
            y += TrackHeight;
        }

        // A track for each camera: its keys.
        for (int i = 0; i < c.Cameras.Count; i++)
        {
            int index = i;
            var camera = c.Cameras[i];
            Ui.Item(Name(y), camera.Name, null, index == cam, () => { cam = index; camKey = -1; selected = null; Rebuild(); }, "Pick this camera");
            Ui.Button(Plus(y), "+", () => { cam = index; AddCamKey(); }, Ui.Look.Quiet, tip: "Key it where the view is now, at the playhead");
            track = Track(y);
            Ui.Fill(track, lineColour);
            tlHits.Add((track, () => Scrubbing()));
            for (int k = 0; k < camera.Keys.Count; k++)
            {
                var key = camera.Keys[k];
                if (!Visible(key.Time)) continue;
                int keyIndex = k;
                bool picked = index == cam && k == camKey;
                var mark = new Rect(XAt(key.Time) - (picked ? 7 : 5), y + (picked ? 2 : 4), picked ? 14 : 10, TrackHeight - (picked ? 7 : 11));
                Key(mark, picked);
                tlHits.Add((mark.Inset(-3, -2), () =>
                {
                    cam = index; camKey = keyIndex; selected = null; scrub = key.Time; ScrubCameraView(scrub); Rebuild();
                    return Retime(key.Time, v => key.Time = v);
                }));
            }
            y += TrackHeight;
        }
        if (c.Cameras.Count == 0)
        {
            Ui.Label(new Rect(box.x + 8, y, tlX1 - box.x - 8, TrackHeight - 3), "No cameras yet: fly the view to a shot, then + Camera in the panel above.", Ui.Small, Ui.Dim);
            y += TrackHeight;
        }

        // A track for each keyed tank (and the picked one): its keys, a bar for each drive until it arrives.
        foreach (var unit in tanks)
        {
            var tankTrack = c.Tanks.FirstOrDefault(t => t.Unit == unit.Id);
            Ui.Item(Name(y), $"Tank {unit.Id}", null, unit == selected, () => { selected = unit; tankKey = -1; Rebuild(); }, "Pick this tank's keys",
                mark: TeamColours[unit.Team % 2]);
            Ui.Button(Plus(y), "+", () => { selected = unit; AddTankKey(unit); }, Ui.Look.Quiet, tip: "Key it at the playhead");
            track = Track(y);
            Ui.Fill(track, lineColour);
            tlHits.Add((track, () => Scrubbing()));
            if (tankTrack != null)
                foreach (var drive in Cinema.Legs(unit, tankTrack).GroupBy(p => p.Value))
                {
                    if (drive.Key.Arrives is not { } at) continue;
                    float a = Math.Max(XAt(drive.Min(p => p.Key.Time)), tlX0), b = Math.Min(XAt(Math.Min(at, drive.Key.Ends)), tlX1);
                    if (b - a < 2) continue;
                    Ui.Fill(new Rect(a, y + TrackHeight - 8, b - a, 4), new Color(Ui.Amber.r, Ui.Amber.g, Ui.Amber.b, 0.45f), square: true);
                    if (at <= drive.Key.Ends && XAt(at) < tlX1 - 70) Ui.Label(new Rect(XAt(at) + 4, y, 90, TrackHeight - 4), $"there {at:0.0} s", Ui.Small, Ui.Dim);
                }
            if (tankTrack != null)
                for (int k = 0; k < tankTrack.Keys.Count; k++)
                {
                    var key = tankTrack.Keys[k];
                    if (!Visible(key.Time)) continue;
                    int keyIndex = k;
                    bool picked = unit == selected && k == tankKey;
                    string label = (key.DriveTo != null ? "D" : key.Drives ? "d" : "") + (key.ShootAt != null ? "S" : key.Aims ? "A" : "") + (key.Fire ? "!" : "");
                    var mark = new Rect(XAt(key.Time) - 6, y + 2, Math.Max(12, 9 * label.Length + 6), TrackHeight - 7);
                    Key(mark, picked, label);
                    tlHits.Add((mark.Inset(-2, -1), () =>
                    {
                        selected = unit; tankKey = keyIndex; scrub = key.Time; ViewAt(scrub);
                        return Retime(key.Time, v => key.Time = v);
                    }));
                }
            y += TrackHeight;
        }

        // The end (drag it on the ruler), then the playhead over everything.
        if (c.Length >= tlStart && c.Length <= end)
        {
            float x = XAt(c.Length);
            Ui.Fill(new Rect(x - 1, box.y + Ruler, 2, box.height - Ruler - 4), new Color(Ui.Danger.r, Ui.Danger.g, Ui.Danger.b, 0.7f), square: true);
            var mark = new Rect(x - 18, ruler.y, 36, ruler.height);
            Ui.Fill(mark, Ui.Danger);
            Ui.Label(mark, "End", Ui.Small, Ui.Ink, Ui.Center, bold: true);
            Ui.Tip(mark, "The film ends here: drag to change");
            tlHits.Add((mark, () => Retime(c.Length, v => c.End = Math.Max(0.1f, v))));
        }
        if (Visible(scrub))
        {
            float x = XAt(scrub);
            Ui.Fill(new Rect(x - 1, box.y + 4, 2, box.height - 8), Ui.Amber, square: true);
            Ui.Fill(new Rect(x - 6, box.y + 4, 12, 9), Ui.Amber);
        }
        return box.y;
    }
    /// Dragging the playhead: the view follows the picked camera.
    Action<float> Scrubbing() => t => { scrub = Snap(t); ScrubCameraView(scrub); };

    /// Dragging a key or cut by as much as the mouse moved since it was grabbed (a click alone leaves it where it is).
    static Action<float> Retime(float start, Action<float> set)
    {
        float? grabbed = null;
        return t => { grabbed ??= t; if (t != grabbed) set(Snap(start + t - grabbed.Value)); };
    }

    /// Every frame on the Cinematic tab: a press on the timeline starts what was there; the drag follows the mouse
    /// until the button is let go (then keys are put back in time order).
    void TimelineInput(Mouse? mouse)
    {
        if (mouse == null) return;
        var p = mouse.position.ReadValue();
        var gui = Ui.ToLogical(p);
        if (mouse.leftButton.wasPressedThisFrame && Inside(tlArea, gui))
        {
            tlDrag = null;
            // Keys and cut edges are drawn over the tracks: the last added under the mouse is the one on top.
            for (int i = tlHits.Count - 1; i >= 0; i--)
                if (Inside(tlHits[i].Area, gui)) { tlDrag = tlHits[i].Press(); break; }
            tlDone = () =>
            {
                // The picked keys stay picked once their order changes.
                var camPicked = Cam is { } picked && camKey >= 0 && camKey < picked.Keys.Count ? picked.Keys[camKey] : null;
                var tankPicked = PickedTankKey();
                foreach (var cam in C.Cameras) cam.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
                foreach (var tank in C.Tanks) tank.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
                C.Cuts.Sort((a, b) => a.Time.CompareTo(b.Time));
                if (camPicked != null) camKey = Cam!.Keys.IndexOf(camPicked);
                if (tankPicked != null) tankKey = C.Tanks.First(t => t.Unit == selected!.Id).Keys.IndexOf(tankPicked);
                Rebuild();
            };
        }
        if (tlDrag == null) return;
        if (mouse.leftButton.isPressed) tlDrag(TimeAt(Math.Clamp(gui.x, tlX0, tlX1)));
        else { tlDrag = null; tlDone?.Invoke(); tlDone = null; }
    }

    void AddCut()
    {
        if (Cam == null) { Say("Pick a camera first: the cut switches to it."); return; }
        C.Cuts.RemoveAll(k => Math.Abs(k.Time - scrub) < 0.05f);
        C.Cuts.Add(new Cut { Time = scrub, Camera = cam });
        C.Cuts.Sort((a, b) => a.Time.CompareTo(b.Time));
        Say($"From {scrub:0.0} s, {Cam.Name} is shown.");
    }

    void AddTankKey(BattleUnit unit)
    {
        if (C.Replay != null) return; // Recorded tank motion is immutable; replay edits only change cameras/cuts.
        var track = C.Tanks.FirstOrDefault(t => t.Unit == unit.Id);
        if (track == null) C.Tanks.Add(track = new TankTrack { Unit = unit.Id });
        var last = track.Keys.LastOrDefault(k => k.Time <= scrub);
        // Carries on from the key before (its aim and drive) until changed; the first key leaves the tank to its AI.
        var key = last == null ? new TankKey { Time = scrub } : new TankKey
        {
            Time = scrub, Turret = last.Turret, Gun = last.Gun, AimPoint = last.AimPoint?.ToArray(), AimUnit = last.AimUnit, ShootAt = last.ShootAt,
            Throttle = last.Throttle, Steer = last.Steer, DriveTo = last.DriveTo?.ToArray(),
        };
        track.Keys.RemoveAll(k => Math.Abs(k.Time - scrub) < 0.05f);
        track.Keys.Add(key);
        track.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        tankKey = track.Keys.IndexOf(key);
        Rebuild();
    }

    /// Delete on the Cinematic tab: the picked tank key, else the picked camera key.
    void DeleteKey()
    {
        if (C.Replay == null && selected != null && C.Tanks.FirstOrDefault(t => t.Unit == selected.Id) is { } track && tankKey >= 0 && tankKey < track.Keys.Count)
        { track.Keys.RemoveAt(tankKey); tankKey = -1; Rebuild(); return; }
        if (Cam is { } cam && camKey >= 0 && camKey < cam.Keys.Count) { cam.Keys.RemoveAt(camKey); camKey = -1; Rebuild(); }
    }
}
