using Sprocket.Vehicles;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SprocketBattles;

/// The editor's Cinematic tab and the cinematic playing in the battle. Cameras are made of keys (fly the editor's
/// camera where you want it, Add key at the time cursor); cuts say which camera is shown from when; a tank's keys
/// pose its turret and gun, drive it and fire it at their times (force control). Preview flies the cameras over the
/// frozen editor; Play starts the battle and the cinematic with it, with nothing on screen but the shot (Esc stops it).
public sealed partial class BattleEditor
{
    int cam;                 // the camera picked
    int camKey = -1;         // its key picked
    int tankKey = -1;        // the picked tank's key picked
    float scrub;             // the time cursor, battle seconds
    bool previewing;
    float previewAt;
    int previewFrame;

    CinemaData C => file.Cinema ??= new CinemaData();
    CameraTrack? Cam => cam >= 0 && cam < C.Cameras.Count ? C.Cameras[cam] : null;

    /// Where a tank is for a following camera, in the editor: its marker.
    (Vector3 At, float Yaw)? MarkerAnchor(string id) => C.Replay != null ? ReplayAnchor(id, replayTime) :
        file.Units.FirstOrDefault(u => u.Id == id) is { } u ? (Files.Vector(u.Position), u.Yaw) : null;
    (Vector3 At, float Yaw)? EditingAnchor(string id, float at) => C.Replay != null ? ReplayAnchor(id, at) : MarkerAnchor(id);

    static (Vector3 At, float Yaw)? TankAnchor(string id) =>
        Battle.TankOf(id) is { } t ? (t.transform.position, t.transform.eulerAngles.y) : null;

    void CinemaMarks()
    {
        // The picked tank's keys: where it drives (yellow), aims (orange) and shoots (red), from where it starts.
        if (selected != null && C.Tanks.FirstOrDefault(t => t.Unit == selected.Id) is { } keyed)
        {
            var from = Files.Vector(selected.Position);
            foreach (var k in keyed.Keys)
            {
                if (k.DriveTo is { } to)
                {
                    marks.Add(Line(from, Files.Vector(to), 0.5f, 0.4f, Color.yellow));
                    Mark(PrimitiveType.Cylinder, Files.Vector(to) + Vector3.up * 0.6f, new Vector3(1.4f, 0.6f, 1.4f), Color.yellow, null);
                }
                if (k.AimPoint is { } aim) marks.Add(Line(from, Files.Vector(aim), 2.5f, 0.15f, new Color(1f, 0.6f, 0.2f)));
                if ((k.ShootAt ?? k.AimUnit) is { } id && file.Units.FirstOrDefault(u => u.Id == id) is { } target)
                    marks.Add(Line(from, Files.Vector(target.Position), 2.8f, k.ShootAt != null ? 0.35f : 0.15f, k.ShootAt != null ? new Color(1f, 0.15f, 0.1f) : new Color(1f, 0.6f, 0.2f)));
            }
        }
        if (Cam is not { } track) return;
        // The camera's path through its keys, and a camera at each key (yellow: picked).
        var path = new List<Vector3>();
        if (track.Keys.Count > 1)
        {
            float from = track.Keys[0].Time, to = track.Keys[^1].Time;
            for (int i = 0; i <= 80; i++)
            {
                float at = from + (to - from) * i / 80;
                if (Cinema.CameraAt(track, at, id => EditingAnchor(id, at)) is { } p) path.Add(p.Position);
            }
        }
        for (int i = 0; i + 1 < path.Count; i++) marks.Add(Line(path[i], path[i + 1], 0, 0.25f, new Color(0.4f, 0.9f, 1f)));
        for (int camera = 0; camera < C.Cameras.Count; camera++)
        for (int i = 0; i < C.Cameras[camera].Keys.Count; i++)
            if (Cinema.CameraAt(C.Cameras[camera], C.Cameras[camera].Keys[i].Time,
                id => EditingAnchor(id, C.Cameras[camera].Keys[i].Time)) is { } p)
            {
                var o = GameObject.CreatePrimitive(PrimitiveType.Cube);
                o.name = "Battle Editor camera key";
                o.transform.SetPositionAndRotation(p.Position, p.Rotation);
                o.transform.localScale = new Vector3(1.4f, 1f, 2f);
                Colour(o, camera == cam && i == camKey ? Color.yellow : new Color(0.4f, 0.9f, 1f));
                pickable[o.Pointer] = new Hit(null, Part.CamKey, i);
                cameraWidgets[o.Pointer] = (camera, i, o);
                marks.Add(o);
                var lens = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                lens.transform.SetParent(o.transform, false);
                lens.transform.localPosition = new Vector3(0, 0, 0.7f);
                lens.transform.localRotation = Quaternion.Euler(90, 0, 0);
                lens.transform.localScale = new Vector3(0.6f, 0.3f, 0.6f);
                NoCollider(lens);
                Colour(lens, Color.white);
            }
        foreach (var mark in marks)
            if (mark != null) foreach (var part in mark.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = CameraGizmoLayer;
        if (view != null)
        {
            cameraViewMask ??= view.cullingMask;
            view.cullingMask |= 1 << CameraGizmoLayer;
        }
    }

    /// Mouse on the map in the Cinematic tab: select and drag a camera key without moving the editing view; a tank
    /// picks it for its keys.
    // A tank key's point or target, picked with the next click on the map.
    enum KeyPick { None, AimPoint, DrivePoint, Tank }
    KeyPick keyPick;

    /// The other team's first tank (a target to start with), or null.
    string? Enemy(BattleUnit unit) => file.Units.FirstOrDefault(u => u.Team != unit.Team)?.Id;

    TankKey? PickedTankKey() =>
        selected != null && C.Tanks.FirstOrDefault(t => t.Unit == selected.Id) is { } track && tankKey >= 0 && tankKey < track.Keys.Count ? track.Keys[tankKey] : null;

    void CinemaMap(Mouse? mouse, bool overPanel)
    {
        if (mouse == null || view == null || !mouse.leftButton.wasPressedThisFrame || overPanel) return;
        var ray = view.ScreenPointToRay(mouse.position.ReadValue());
        if (keyPick != KeyPick.None && PickedTankKey() is { } key)
        {
            var what = keyPick;
            keyPick = KeyPick.None;
            if (what == KeyPick.Tank)
            {
                if (Pick(ray) is { Part: Part.Body or Part.Tip, Unit: { } target } && target != selected)
                {
                    if (key.ShootAt != null) key.ShootAt = target.Id; else key.AimUnit = target.Id;
                    Say($"{selected!.Id} {(key.ShootAt != null ? "shoots at" : "aims at")} {target.Id} from {key.Time:0.0} s.");
                }
                else Say("No tank there: click Target again, then a tank.");
            }
            else if (Ground(ray) is { } at)
            {
                if (what == KeyPick.AimPoint) key.AimPoint = Files.Array(at + Vector3.up * 1.5f); else key.DriveTo = Files.Array(at);
                Say(what == KeyPick.AimPoint ? $"{selected!.Id} aims there from {key.Time:0.0} s." : $"{selected!.Id} drives there from {key.Time:0.0} s.");
            }
            Rebuild();
            return;
        }
        if (PickCamera(ray) is { } camera) { BeginCameraMove(camera.Camera, camera.Key, mouse); return; }
        var hit = Pick(ray);
        if (hit is { Part: Part.Body or Part.Tip, Unit: { } unit }) { selected = unit; tankKey = -1; Rebuild(); }
    }

    /// The editor's view put where the picked camera is at `t` (the one being edited), or for `shown`, the camera the
    /// cuts show then (as it will play).
    void ViewAt(float t, bool shown = false)
    {
        ReplayAt(t, sync: !previewing);
        if (view == null || C.Cameras.Count == 0) return;
        var track = !shown && Cam is { Keys.Count: > 0 } picked ? picked : C.Cameras[Cinema.Shown(C, t)];
        if (Cinema.CameraAt(track, t, MarkerAnchor) is not { } p) return;
        view.transform.SetPositionAndRotation(p.Position, p.Rotation);
        view.fieldOfView = p.Fov;
        var e = p.Rotation.eulerAngles;
        pitch = e.x > 180 ? e.x - 360 : e.x; yaw = e.y;
    }

    void AddCamKey()
    {
        if (view == null) return;
        if (Cam is not { } track) { C.Cameras.Add(track = new CameraTrack { Name = $"Camera {C.Cameras.Count + 1}" }); cam = C.Cameras.Count - 1; }
        var key = Cinema.Key(scrub, view.transform.position, view.transform.rotation, view.fieldOfView, track, MarkerAnchor);
        int same = track.Keys.FindIndex(k => Math.Abs(k.Time - scrub) < 0.05f);
        if (same >= 0) track.Keys[same] = key; else track.Keys.Add(key);
        track.Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        camKey = track.Keys.IndexOf(key);
        Say($"{track.Name}: key at {scrub:0.0} s ({track.Keys.Count} keys).");
        Rebuild();
    }

    // ---------- preview over the frozen editor ----------

    void StartPreview()
    {
        if (C.Cameras.All(c => c.Keys.Count == 0)) { Say("Add camera keys first."); return; }
        previewing = true; previewAt = scrub < C.Length ? scrub : 0; previewFrame = Time.frameCount;
        StartReplayAudio(previewAt);
        foreach (var o in marks) if (o != null) o.SetActive(false);
    }

    void Preview(Keyboard keys)
    {
        previewAt += Time.unscaledDeltaTime * Math.Max(0.05f, C.Speed);
        ViewAt(previewAt, shown: true);
        ReplayAudioAt(previewAt);
        bool click = Time.frameCount > previewFrame && Mouse.current is { } m && m.leftButton.wasPressedThisFrame; // not the Preview click itself
        if (previewAt > C.Length + 0.5f || keys.escapeKey.wasPressedThisFrame || click)
        {
            StopPreview();
        }
    }

    void StopPreview()
    {
        previewing = false;
        StopReplayAudio();
        scrub = Math.Min(previewAt, C.Length);
        Rebuild();
        Say("Preview stopped. Continue editing cameras or the timeline.");
    }

    // ---------- the panels ----------

    static readonly float[] Speeds = { 0.25f, 0.5f, 1 };
    static readonly string[] SpeedNames = { "0.25x", "0.5x", "1x" };

    void PreviewPanel()
    {
        var strip = new Rect((Ui.W - 520) / 2f, Ui.H - 58, 520, 40);
        Ui.Panel(strip);
        var r = strip.Inset(10, 5);
        Ui.Button(r.TakeRight(90), "Stop", StopPreview, tip: $"{Plugin.EditorKey} or Esc stops too");
        Ui.Label(r, $"Preview  {previewAt:0.0} / {C.Length:0.0} s", Ui.Body, Ui.Ink);
    }

    void CinemaPanels()
    {
        float top = Ui.H - 12;
        Guard.Run("timeline", () => top = Timeline());
        CinemaPanel(new Rect(12, Bar + 12, Side, Math.Max(200, top - Bar - 24)));
        if (C.Replay != null) { Guard.Run("camera view panel", CameraPovPanel); Guard.Run("replay details panel", ReplayInfoPanel); }
        else if (selected != null) Guard.Run("tank keys panel", TankKeysPanel);
        else Guard.Run("camera view panel", CameraPovPanel);
    }

    /// The left panel: preview and recording, the cameras, the picked camera, and how the cinematic plays.
    void CinemaPanel(Rect area)
    {
        var c = C;
        bool replay = c.Replay != null;
        var box = Ui.Panel(area);
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Label(head, replay ? "Replay" : "Cinematic", Ui.Heading, bold: true);
        Ui.Label(head, $"{c.Cameras.Count} cameras · {c.Length:0.0} s", Ui.Small, Ui.Dim, Ui.Right);
        var main = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(main[0], replay ? "Play replay" : "Preview", StartPreview, Ui.Look.Primary, enabled: c.Cameras.Any(k => k.Keys.Count > 0),
            tip: c.Cameras.Any(k => k.Keys.Count > 0) ? "Watch it through the cuts from the playhead (Enter)" : "Add a camera key first");
        if (replay) Ui.Button(main[1], "Save edits", Save, tip: "Your cameras and cuts, saved apart from the recording");
        else Ui.Button(main[1], "Record battle", RecordReplay, tip: "Play the battle and record it as a replay you can film afterwards");
        if (replay)
        {
            var more = r.TakeTop(Ui.Row).Columns(2);
            Ui.Button(more[0], "Recordings", ListReplays, tip: "Open another recorded replay");
            Ui.Button(more[1], "Saved edits", LoadSaved, tip: "Open replay edits saved on this map");
            // A version 4 replay is a battle of its own (its tanks spawned and posed): back opens the battle again.
            bool inPlace = CanReturnFromReplay && c.Replay!.VisualVersion < 4;
            Ui.Button(r.TakeTop(Ui.Row), replayReturn != null ? "Back to the battle" : "Main menu", () =>
            {
                if (inPlace) BackFromReplay();
                else if (replayReturn is { } battle)
                {
                    replayReturn = null; replayToOpen = battle;
                    if (!ReturnToMainMenu()) { replayToOpen = null; replayReturn = battle; }
                }
                else ReturnToMainMenu();
            }, tip: replayReturn != null ? $"Back to editing {replayReturn.Name}" : "Leave for the main menu");
        }
        else Ui.Button(r.TakeTop(Ui.Row), "Recorded replays", ListReplays, Ui.Look.Quiet, tip: "Open a recording to film it with your cameras");
        r.TakeTop(2);

        // The cameras.
        var cameras = r.TakeTop(28);
        Ui.Button(cameras.TakeRight(84, 0).Inset(0, 2), "+ Camera", AddCinemaCamera, Ui.Look.Quiet, tip: "A new camera, keyed where the view is now");
        if (Ui.Section(cameras, "cinema cameras", "Cameras"))
        {
            int rows = Math.Clamp(c.Cameras.Count, 1, 4);
            var list = r.TakeTop(rows * 28);
            if (c.Cameras.Count == 0) Ui.Label(list, "None yet: fly the view to a shot, then + Camera.", Ui.Small, Ui.Dim, wrap: true);
            else Ui.List(list, "cinema camera list", c.Cameras.Count, 28, (i, row) =>
            {
                int pick = i;
                var t = c.Cameras[i];
                Ui.Item(row, t.Name, $"{t.Keys.Count} keys" + (t.Follow != null ? $" · on {t.Follow}" : ""), i == cam,
                    () => { cam = pick; camKey = -1; selected = null; Rebuild(); });
            });
        }

        // The picked camera.
        if (Cam is { } track && Ui.Section(r.TakeTop(28), "cinema camera", track.Name, note: camKey >= 0 && camKey < track.Keys.Count ? $"key at {track.Keys[camKey].Time:0.0} s" : null))
        {
            Ui.TextBox(r.TakeTop(Ui.Row), "camera name", track.Name, v => track.Name = string.IsNullOrWhiteSpace(v) ? track.Name : v, "Camera name");
            var keyRow = r.TakeTop(Ui.Row).Columns(2);
            Ui.Button(keyRow[0], $"Key at {scrub:0.0} s", AddCamKey, tip: "Key this camera where the view is now, at the playhead");
            Ui.Button(keyRow[1], "Cut to it here", AddCut, tip: $"From {scrub:0.0} s the film shows this camera");
            var units = new List<string> { "No tank" }.Concat(file.Units.Select(u => u.Id)).ToList();
            var follow = r.TakeTop(Ui.Row);
            Ui.Label(follow.TakeLeft(80), "Follows", Ui.Body, Ui.Dim);
            Ui.Dropdown(follow, "camera follows", track.Follow ?? "No tank", units, track.Follow == null ? 0 : units.IndexOf(track.Follow), i =>
            {
                string? was = track.Follow, next = i == 0 ? null : units[i];
                Cinema.Refollow(track, next, EditingAnchor); // Each key stays where it was seen at its own time.
                if (next != null && (track.LookAt == null || track.LookAt == was)) track.LookAt = next;
                if (next == null && track.LookAt == was) track.LookAt = null;
                Rebuild();
            }, "A following camera's keys move with the tank");
            var looks = new List<string> { "Where its keys point" }.Concat(file.Units.Select(u => u.Id)).ToList();
            var look = r.TakeTop(Ui.Row);
            Ui.Label(look.TakeLeft(80), "Looks at", Ui.Body, Ui.Dim);
            Ui.Dropdown(look, "camera looks", track.LookAt ?? looks[0], looks, track.LookAt == null ? 0 : looks.IndexOf(track.LookAt), i =>
            { track.LookAt = i == 0 ? null : looks[i]; ScrubCameraView(scrub); Rebuild(); }, "Always point at a tank, or as the keys point");
            Ui.Slider(r.TakeTop(Ui.Row), CameraFovValue, 10, 110, $"Field of view  {CameraFovValue:0}°",
                v => { if (EnsureCameraKey() is { } key) key.Fov = MathF.Round(v); }, "Zoom of the key at the playhead");
            var height = r.TakeTop(Ui.Row);
            Ui.Label(height.TakeLeft(80), "Height", Ui.Body, Ui.Dim);
            Ui.Button(height.TakeRight(100), "Use view", CameraUseView, tip: "Put the key where the editor's view is now");
            Ui.Stepper(height, "1 m", () => CameraHeight(-1), () => CameraHeight(1), "Raise or lower the key (Shift-drag it on the map too)");
            var turn = r.TakeTop(Ui.Row).Columns(3, 4);
            Ui.Stepper(turn[0], "Yaw", () => CameraRotate(-5, 0, 0), () => CameraRotate(5, 0, 0), "Turn the key 5° (Ctrl-drag it on the map too)");
            Ui.Stepper(turn[1], "Pitch", () => CameraRotate(0, -5, 0), () => CameraRotate(0, 5, 0), "Tilt the key 5°");
            Ui.Stepper(turn[2], "Roll", () => CameraRotate(0, 0, -5), () => CameraRotate(0, 0, 5), "Roll the key 5°");
            var last = r.TakeTop(Ui.Row);
            Ui.Button(last.TakeRight(110), "Delete camera", () =>
            {
                C.Cameras.Remove(track);
                C.Cuts.RemoveAll(k => k.Camera == cam);
                foreach (var k in C.Cuts) if (k.Camera > cam) k.Camera--;
                cam = Math.Max(0, cam - 1); camKey = -1; Rebuild();
            }, Ui.Look.Danger);
            Ui.Check(last, cameraPovEnabled, "Camera view", () => cameraPovEnabled = !cameraPovEnabled, "Show what this camera sees in a small window");
            Ui.Label(r.TakeTop(20), "On the map: drag a camera to move it, Shift-drag for height, Ctrl-drag to turn", Ui.Small, Ui.Dim);
        }

        // How it plays.
        if (Ui.Section(r.TakeTop(28), "cinema playback", "Playback"))
        {
            if (!replay) Ui.Check(r.TakeTop(28), c.PlayOnStart, "Plays when the battle starts", () => c.PlayOnStart = !c.PlayOnStart,
                "Off: the battle plays without it");
            var speed = r.TakeTop(Ui.Row);
            Ui.Label(speed.TakeLeft(120), replay ? "Replay speed" : "Battle speed", Ui.Body, Ui.Dim);
            int now = Math.Max(0, Array.FindIndex(Speeds, s => Math.Abs(s - c.Speed) < 0.01f));
            Ui.Dropdown(speed, "cinema speed", SpeedNames[now], SpeedNames, now, i => c.Speed = Speeds[i], "Slow motion for the whole film");
            if (!replay) Ui.Label(r.TakeTop(40), "Tanks: click one on the map to key its aim, drive and fire.", Ui.Small, Ui.Dim, wrap: true);
        }
    }

    /// The picked tank's keys: its turret and gun pose, drive and shots at times.
    void TankKeysPanel()
    {
        var unit = selected!;
        var track = C.Tanks.FirstOrDefault(t => t.Unit == unit.Id);
        var key = PickedTankKey();
        string aimMode = key == null ? "none" : key.ShootAt != null ? "shoot" : key.AimUnit != null ? "tank" : key.AimPoint != null ? "point" : key.Aims ? "angles" : "none";
        string driveMode = key == null ? "none" : key.DriveTo != null ? "to" : key.Drives ? "manual" : "none";
        const float line = Ui.Row + Ui.Gap; // every row below takes its height and a gap
        float height = 2 * Ui.Pad + 32 + 2 * line + (key == null ? 46 : 3 * line
            + (aimMode == "angles" ? 2 * line : aimMode is "point" or "tank" or "shoot" ? line : 0) + (aimMode != "none" ? 32 : 0)
            + (driveMode == "manual" ? 2 * line : driveMode == "to" ? line + 32 : 0) + 34);
        var box = Ui.Panel(new Rect(Ui.W - 12 - Inspector, rightTop, Inspector, height));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Close(head.TakeRight(26, 0), () => { selected = null; tankKey = -1; Rebuild(); }, "Done with this tank");
        Ui.Label(head, $"{unit.Id} keys · {track?.Keys.Count ?? 0}", Ui.Heading, bold: true);
        Ui.Button(r.TakeTop(Ui.Row), $"Add key at {scrub:0.0} s", () => AddTankKey(unit), Ui.Look.Primary,
            tip: "A key carries on from the one before until you change it");
        int count = track?.Keys.Count ?? 0;
        Ui.Stepper(r.TakeTop(Ui.Row), count == 0 ? "No keys: its AI does as it likes" : tankKey < 0 ? $"{count} keys: pick one" : $"Key {tankKey + 1} of {count} · {key!.Time:0.0} s",
            count == 0 ? null : () => { tankKey = Math.Max(0, tankKey - 1); Rebuild(); },
            count == 0 ? null : () => { tankKey = Math.Min(count - 1, tankKey + 1); Rebuild(); }, "Or click a key on the timeline");
        if (key == null || track == null) { Ui.Label(r.TakeTop(40), "Keys pose its turret and gun, drive it and fire it at their times.", Ui.Small, Ui.Dim, wrap: true); return; }
        var edit = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(edit[0], "Move to playhead", () => { key.Time = scrub; track.Keys.Sort((a, b) => a.Time.CompareTo(b.Time)); tankKey = track.Keys.IndexOf(key); Rebuild(); });
        Ui.Button(edit[1], "Delete key", () => { track.Keys.Remove(key); tankKey = -1; Rebuild(); }, Ui.Look.Danger);
        // Aim: its AI's, angles, a point, a tank, or a tank to shoot at.
        string[] aims = { "Its AI's", "Turret and gun angles", "A point", "A tank", "Shoot at a tank" };
        string[] aimKeys = { "none", "angles", "point", "tank", "shoot" };
        var aim = r.TakeTop(Ui.Row);
        Ui.Label(aim.TakeLeft(64), "Aim", Ui.Body, Ui.Dim);
        Ui.Dropdown(aim, "tank key aim", aims[Array.IndexOf(aimKeys, aimMode)], aims, Array.IndexOf(aimKeys, aimMode), i =>
        {
            key.ClearAim();
            switch (aimKeys[i])
            {
                case "angles": key.Turret = 0; key.Gun = 0; break;
                case "point": key.AimPoint = Files.Array(Files.Vector(unit.Position) + Quaternion.Euler(0, unit.Yaw, 0) * Vector3.forward * 50); break;
                case "tank": key.AimUnit = Enemy(unit); break;
                case "shoot": key.ShootAt = Enemy(unit); break;
            }
            Rebuild();
        });
        switch (aimMode)
        {
            case "angles":
                Ui.Slider(r.TakeTop(Ui.Row), key.Turret ?? 0, -180, 180, $"Turret  {key.Turret ?? 0:0}° from the front", v => key.Turret = MathF.Round(v));
                Ui.Slider(r.TakeTop(Ui.Row), key.Gun ?? 0, -20, 45, $"Gun  {key.Gun ?? 0:0}° up", v => key.Gun = MathF.Round(v));
                break;
            case "point":
                Ui.Button(r.TakeTop(Ui.Row), keyPick == KeyPick.AimPoint ? "Click the map..." : "Pick the point on the map", () => keyPick = KeyPick.AimPoint, on: keyPick == KeyPick.AimPoint);
                break;
            case "tank":
            case "shoot":
                Ui.Button(r.TakeTop(Ui.Row), keyPick == KeyPick.Tank ? "Click a tank on the map..." : $"Target: {(key.ShootAt ?? key.AimUnit) ?? "none"} · pick another",
                    () => keyPick = KeyPick.Tank, on: keyPick == KeyPick.Tank);
                break;
        }
        if (aimMode != "none") Ui.Label(r.TakeTop(26), TurretTurn(unit, track, key), Ui.Small, Ui.Dim);
        // Drive: its AI's, throttle and steering, or a point its AI drives to.
        string[] drives = { "Its AI's", "Throttle and steering", "To a point" };
        string[] driveKeys = { "none", "manual", "to" };
        var drive = r.TakeTop(Ui.Row);
        Ui.Label(drive.TakeLeft(64), "Drive", Ui.Body, Ui.Dim);
        Ui.Dropdown(drive, "tank key drive", drives[Array.IndexOf(driveKeys, driveMode)], drives, Array.IndexOf(driveKeys, driveMode), i =>
        {
            key.ClearDrive();
            if (driveKeys[i] == "manual") { key.Throttle = 0; key.Steer = 0; }
            if (driveKeys[i] == "to") key.DriveTo = Files.Array(Files.Vector(unit.Position) + Quaternion.Euler(0, unit.Yaw, 0) * Vector3.forward * 60);
            Rebuild();
        });
        if (driveMode == "manual")
        {
            Ui.Slider(r.TakeTop(Ui.Row), key.Throttle ?? 0, -1, 1, $"Throttle  {key.Throttle ?? 0:0.00}", v => key.Throttle = MathF.Round(v * 20) / 20);
            Ui.Slider(r.TakeTop(Ui.Row), key.Steer ?? 0, -1, 1, $"Steering  {key.Steer ?? 0:0.00}", v => key.Steer = MathF.Round(v * 20) / 20);
        }
        else if (driveMode == "to")
        {
            Ui.Button(r.TakeTop(Ui.Row), keyPick == KeyPick.DrivePoint ? "Click the map..." : "Pick where it drives", () => keyPick = KeyPick.DrivePoint, on: keyPick == KeyPick.DrivePoint);
            Ui.Label(r.TakeTop(26), Arrival(unit, track, key), Ui.Small, Ui.Dim);
        }
        Ui.Check(r.TakeTop(28), key.Fire, "Fire at this key", () => key.Fire = !key.Fire);
    }

    /// How long the turret takes to come round to a key's aim (Travel's turret timing).
    string TurretTurn(BattleUnit unit, TankTrack track, TankKey key)
    {
        if (Cinema.AimTurn(unit, track, key, id => file.Units.FirstOrDefault(u => u.Id == id)) is not { } degrees) return "Turret: (pick its target)";
        var (state, rate) = Travel.TurretState(unit.Blueprint);
        return state switch
        {
            "known" => $"Turret turns {degrees:0}°: about {Travel.TurnSeconds(unit.Blueprint, degrees):0.0} s (top {rate:0}°/s)",
            "none" => $"Turns {degrees:0}°: no turret, so the hull has to turn",
            _ => $"Turret turns {degrees:0}°: play the battle once to time it",
        };
    }

    /// When a "drive to" key gets the tank there (Travel's estimate).
    static string Arrival(BattleUnit unit, TankTrack track, TankKey key)
    {
        var leg = Cinema.Legs(unit, track)[key];
        string far = $"{leg.Metres:0} m";
        if (leg.Arrives is not { } at)
            return Travel.State(unit.Blueprint) == "working" ? $"{far}: working out how fast it drives..." : $"{far}: play the battle once to time this design";
        return at <= leg.Ends
            ? $"{far}: there at about {at:0.0} s ({at - key.Time:0.0} s, top {Travel.TopSpeed(unit.Blueprint) * 3.6f:0} km/h" +
              (Travel.DrivesMeasured(unit.Blueprint) is > 0 and var n ? $", from {n} real drives)" : ")")
            : $"{far}: not there by the next key at {leg.Ends:0.0} s (needs {at:0.0} s)";
    }

    // ---------- playing in the battle ----------

    bool cinemaPlaying;
    float cinemaStart, cinemaTimeBefore = 1;
    CinemaData? playingCinema;

    /// The battle's tanks are placed (Battle.PlaceSpawned): its cinematic starts if it plays on start.
    internal static void Started(BattleFile battle, Dictionary<string, VehicleBehaviour> tanks)
    {
        Puppet.ReleaseAll();
        instance?.AllowPlayReturn(battle);
        if (instance?.pendingReplay is { } requested && ReferenceEquals(requested, battle))
        { instance.BeginReplayCapture(battle, tanks); return; }
        if (instance == null || battle.Cinema is not { PlayOnStart: true } cinema || cinema.Cameras.All(c => c.Keys.Count == 0)) return;
        instance.StartCinema(cinema);
    }

    void StartCinema(CinemaData cinema)
    {
        if (editing || commanding) return;
        playingCinema = cinema;
        cinemaPlaying = true;
        cinemaStart = Time.time;
        cinemaTimeBefore = Time.timeScale;
        Time.timeScale = Math.Clamp(cinema.Speed, 0.05f, 4);
        Cinema.Reset();
        OpenView(cinematic: true);
        Trace.Write($"cinematic: playing {cinema.Cameras.Count} cameras, {cinema.Length:0.0} s at {cinema.Speed:0.##}x");
    }

    void StopCinema(string why)
    {
        if (!cinemaPlaying) return;
        cinemaPlaying = false;
        playingCinema = null;
        CloseView();
        Time.timeScale = cinemaTimeBefore > 0 ? cinemaTimeBefore : 1;
        Puppet.ReleaseAll();
        Trace.Write($"cinematic: {why}");
        Say($"Cinematic {why}. {Plugin.CommandKey} opens commands.");
    }

    void CinemaTick()
    {
        if (!cinemaPlaying || playingCinema is not { } c) return;
        if (Battle.Mode == null || view == null) { StopCinema("ended with the battle"); return; }
        float t = Time.time - cinemaStart;
        GameInputOff();
        var track = c.Cameras[Cinema.Shown(c, t)];
        if (Cinema.CameraAt(track, t, TankAnchor) is { } p)
        {
            view.transform.SetPositionAndRotation(p.Position, p.Rotation);
            view.fieldOfView = p.Fov;
        }
        Cinema.Tanks(c, t, Battle.TankOf);
        if (t > c.Length + 1) StopCinema("finished");
    }
}
