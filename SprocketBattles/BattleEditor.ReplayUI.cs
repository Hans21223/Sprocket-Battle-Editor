using Sprocket.Vehicles;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace SprocketBattles;

public sealed partial class BattleEditor
{
    List<(string Path, ReplaySummary Info)>? replayList;
    BattleFile? replayReturn, replayToOpen;
    Tab replayReturnTab;
    bool CanReturnFromReplay => replayReturn != null && string.Equals(replayReturn.Map, map, StringComparison.OrdinalIgnoreCase);
    readonly List<Mesh> replayMeshes = new();
    readonly List<Texture2D> replayTextures = new();
    readonly List<Material> replayMaterials = new();
    readonly Dictionary<(float R, float G, float B, float A), Material> replayLegacyMaterials = new();
    readonly List<(ReplayActor Actor, GameObject Root, List<(ReplayPart Data, GameObject Object)> Parts)> replayVisuals = new();
    ReplayData? visualReplay;
    float replayTime;

    void ListReplays()
    {
        savedList = null;
        Directory.CreateDirectory(ReplayFolder);
        replayList = Directory.EnumerateFiles(ReplayFolder, "*.replay.json")
            .OrderByDescending(File.GetLastWriteTimeUtc).Select(path => (path, ReplaySummary.Read(path))).ToList();
        Ui.ScrollTop("replays");
    }

    void ReplayListPanel()
    {
        var list = replayList!;
        Ui.Shade();
        float height = Math.Min(Ui.H - 160, 560);
        var box = Ui.Panel(new Rect((Ui.W - 680) / 2f, (Ui.H - height) / 2f, 680, height));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(28);
        Ui.Close(head.TakeRight(28, 0), () => replayList = null, "Close (Esc)");
        Ui.Label(head, $"Recorded replays · {list.Count}", Ui.Heading, bold: true);
        Ui.Label(r.TakeBottom(20), "A recording never changes: your cameras and cuts are saved apart from it.", Ui.Small, Ui.Dim);
        if (list.Count == 0) { Ui.Label(r.TakeTop(40), "No recordings yet. Record battle (Cinematic tab) plays the battle and records it.", Ui.Body, Ui.Dim, wrap: true); return; }
        Ui.List(r, "replays", list.Count, 34, (i, row) =>
        {
            var (path, info) = list[i];
            Ui.Item(row, info.Name, $"{info.Map} · {info.Duration:0.0} s", false, () => OpenReplay(path), "Open it to film it with your cameras");
        });
    }

    void OpenReplay(string path)
    {
        try
        {
            var replay = ReplayRecording.Read(path);
            if (replay.Battle.Cinema!.Replay!.VisualVersion < 4 && string.Equals(replay.Battle.Map, map, StringComparison.OrdinalIgnoreCase)) LoadReplay(replay);
            else
            {
                // Finish the native return before launching the replay's map. Never invoke a stale menu delegate.
                if (file.Cinema?.Replay == null) { replayReturn = file; replayReturnTab = tab; }
                replayToOpen =replay.Battle.Cinema!.Replay!.VisualVersion >= 4 ? ReplayLaunch(replay.Battle) : replay.Battle;
                if (!ReturnToMainMenu()) { replayToOpen = null; return; }
                replayList = null;
            }
        }
        catch (Exception ex) { Trace.Write($"replay open: {ex}"); Say("Couldn't open replay: " + ex.Message); }
    }

    /// Every frame, late: the live tanks posed again (the game may set its own poses back each frame), and once per tank
    /// the trace says if it did; then their effects run on.
    static UnityEngine.Events.UnityAction? beforeRender;

    /// The live tanks posed once more just before each frame is drawn: the game sets its wheels back after the editor's
    /// late update ("the game moved 'axleObject'" in the trace).
    static void PoseBeforeRender()
    {
        if (beforeRender != null) return;
        beforeRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(() =>
            Guard.Run("replay tanks before render", () =>
            {
                if (instance is { editing: true } editor && editor.replayLive.Count > 0) editor.ReplayLiveAt(editor.replayTime);
            })))!;
        Application.add_onBeforeRender(beforeRender);
    }

    void ReplayLiveHold()
    {
        if (!editing || replayLive.Count == 0) return;
        foreach (var live in replayLive)
            if (live.Probe != null && !live.Drifted && (Vector3.Distance(live.Probe.position, live.ProbeAt) > 0.01f
                || Quaternion.Angle(live.Probe.rotation, live.ProbeTurn) > 1))
            {
                live.Drifted = true;
                Trace.Write($"replay {live.Actor.Unit}: the game moved '{live.Probe.name}' {Vector3.Distance(live.Probe.position, live.ProbeAt):0.00} m, "
                    + $"{Quaternion.Angle(live.Probe.rotation, live.ProbeTurn):0} deg since it was posed; it's posed again every frame");
            }
        ReplayLiveAt(replayTime);
        ReplayEffectsStep();
    }

    /// Every frame: a version 4 replay's tanks looked for again, or its map opened again with them.
    void ReplayLiveTick()
    {
        if (relaunchReplay is { } opening)
        {
            relaunchReplay = null;
            replayToOpen = opening;
            if (!ReturnToMainMenu()) replayToOpen = null;
            return;
        }
        if (replayLiveRetry > 0 && Time.unscaledTime >= replayLiveRetry && editing) { replayLiveRetry = -1; Rebuild(); }
    }

    void ReplayMenuTick()
    {
        if (replayToOpen == null || !Menu.HasCurrentCustomBattleButton || Menu.Busy) return;
        var opening = replayToOpen; replayToOpen = null;
        Menu.Launch(opening.Map, opening, play: false);
    }

    void LoadReplay(ReplayRecording recording)
    {
        if (recording.Error is { } why) { Say(why); return; }
        if (file.Cinema?.Replay == null) { replayReturn = file; replayReturnTab = tab; }
        SetEditorFile(BattleFile.FromJson(recording.Battle.ToJson()), Tab.Cinema); // Original recording is never the edit buffer.
        Say($"Editing replay: {file.Cinema!.Replay!.Duration:0.0} s. Save keeps your camera edits separately.");
    }

    // Menu opening, saved edits and original recordings must all enter the same isolated workspace.
    void SetEditorFile(BattleFile opening, Tab normalTab)
    {
        ClearCameraTools();
        ClearReplayVisuals();
        file = opening;
        savedList = null; replayList = null; selected = null;
        tool = Tool.Tanks; missionTool = MissionTool.None; drag = Drag.None; keyPick = KeyPick.None;
        Ui.CancelTyping();
        cam = 0; camKey = tankKey = -1; scrub = replayTime = tlStart = 0;
        tlDrag = null; tlDone = null; tlHits.Clear();
        tab = file.Cinema?.Replay != null ? Tab.Cinema : normalTab;
        tlSpan = Math.Clamp(file.Cinema?.Replay?.Duration ?? file.Cinema?.Length ?? 30, 30, 600);
        if (file.Cinema?.Replay != null) file.Cinema.PlayOnStart = false;
        Rebuild(); ToTopView();
        if (file.Cinema?.Replay != null)
        {
            if (file.Cinema.Cameras.All(c => c.Keys.Count == 0) && view != null) AddCamKey();
            ViewAt(0);
        }
    }

    (string Name, BattleFile? Battle)? replaySource;

    /// Where a replay goes back to: the battle it was opened from, or else the saved battle it was recorded from
    /// ("<battle> replay <date>"), so a replay opened from the menu has its way back too.
    BattleFile? ReplayBack => file.Cinema?.Replay == null ? null : replayReturn ?? ReplaySource();

    BattleFile? ReplaySource()
    {
        if (replaySource is { } known && known.Name == file.Name) return known.Battle;
        BattleFile? found = null;
        var match = System.Text.RegularExpressions.Regex.Match(file.Name ?? "", @"^(.+) replay \d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2}$");
        if (match.Success && Files.BattlePath(match.Groups[1].Value) is var path && File.Exists(path)) found = Files.ReadBattle(path);
        replaySource = (file.Name ?? "", found);
        return found;
    }

    /// Back to the battle from a replay: in place for an older replay (copied models) on its map; a version 4 replay
    /// is a battle of its own (its tanks spawned and posed), so the battle opens again.
    void BackToBattle()
    {
        if (CanReturnFromReplay && file.Cinema!.Replay!.VisualVersion < 4) { BackFromReplay(); return; }
        if (ReplayBack is not { } battle) { ReturnToMainMenu(); return; }
        var kept = replayReturn; replayReturn = null; replayToOpen = battle;
        if (!ReturnToMainMenu()) { replayToOpen = null; replayReturn = kept; }
    }

    void BackFromReplay()
    {
        if (!CanReturnFromReplay) return;
        var returning = replayReturn!; replayReturn = null;
        SetEditorFile(returning, replayReturnTab);
        Say("Back in the battle editor.");
    }

    void ClearReplayVisuals()
    {
        StopReplayAudio();
        replayBelts.Clear();
        replayVisuals.Clear(); visualReplay = null;
        replayLive.Clear(); replayShown.Clear(); replayLiveSince = Time.unscaledTime;
        foreach (var (flash, _, _) in replayFlashes) if (flash != null) Destroy(flash);
        replayFlashes.Clear(); flashAssets = null; replayEffectsAt = -1;
        foreach (var mesh in replayMeshes) if (mesh != null) Destroy(mesh);
        replayMeshes.Clear();
        foreach (var material in replayMaterials) if (material != null) Destroy(material);
        replayMaterials.Clear();
        foreach (var material in replayLegacyMaterials.Values) if (material != null) Destroy(material);
        replayLegacyMaterials.Clear();
        foreach (var texture in replayTextures) if (texture != null) Destroy(texture);
        replayTextures.Clear();
        foreach (var texture in replayLinearTextures.Values) if (texture != null) Destroy(texture);
        replayLinearTextures.Clear();
    }

    bool ReplayMarkers()
    {
        replayVisuals.Clear();
        replayBelts.Clear();
        if (file.Cinema?.Replay is not { } replay) { ClearReplayVisuals(); return false; }
        if (!ReferenceEquals(visualReplay, replay))
        {
            ClearReplayVisuals(); visualReplay = replay;
            foreach (var data in replay.Meshes)
            {
                var vertices = new Vector3[data.Vertices.Length / 3];
                for (int i = 0; i < vertices.Length; i++) vertices[i] = new Vector3(data.Vertices[i * 3], data.Vertices[i * 3 + 1], data.Vertices[i * 3 + 2]);
                var mesh = new Mesh { name = "Battle replay mesh", indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                replayMeshes.Add(mesh);
                mesh.vertices = vertices;
                if (data.Submeshes.Count > 0)
                {
                    mesh.subMeshCount = data.Submeshes.Count;
                    for (int s = 0; s < data.Submeshes.Count; s++) mesh.SetTriangles(data.Submeshes[s], s);
                }
                else mesh.triangles = data.Triangles;
                if (data.Normals.Length == data.Vertices.Length)
                    mesh.normals = Enumerable.Range(0, vertices.Length).Select(i => new Vector3(data.Normals[3*i], data.Normals[3*i+1], data.Normals[3*i+2])).ToArray();
                else mesh.RecalculateNormals();
                if (data.Uv.Length == vertices.Length * 2)
                {
                    mesh.uv = Enumerable.Range(0, vertices.Length).Select(i => new Vector2(data.Uv[2*i], data.Uv[2*i+1])).ToArray();
                    mesh.RecalculateTangents();
                }
                mesh.RecalculateBounds();
            }
            foreach (var png in replay.Textures)
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                replayTextures.Add(texture);
                if (!ImageConversion.LoadImage(texture, png, true)) throw new InvalidDataException("A replay paint texture could not load.");
            }
            foreach (var surface in replay.Surfaces) replayMaterials.Add(ReplayMaterial(surface));
        }
        bool missing = false;
        foreach (var actor in replay.Actors)
        {
            var unit = file.Units.FirstOrDefault(u => u.Id == actor.Unit);
            if (unit == null) continue;
            var root = new GameObject("Replay tank " + actor.Unit);
            markers.Add((unit, root));
            var parts = new List<(ReplayPart Data, GameObject Object)>();
            if (replay.VisualVersion >= 4)
            {
                // The battle's own tank, picked by an invisible box the size of a tank; its parts are posed in ReplayAt.
                var pick = root.AddComponent<BoxCollider>(); pick.center = new Vector3(0, 1.1f, 0); pick.size = new Vector3(3.4f, 2.4f, 7f);
                pickable[root.Pointer] = new Hit(unit, Part.Body, 0);
                missing |= !LiveTank(actor);
            }
            else foreach (var part in actor.Parts)
            {
                var o = new GameObject("Replay visual part"); o.transform.SetParent(root.transform, false);
                o.AddComponent<MeshFilter>().sharedMesh = replayMeshes[part.Mesh];
                var renderer = o.AddComponent<MeshRenderer>();
                if (part.Surfaces.Count > 0) renderer.sharedMaterials = part.Surfaces.Select(i => replayMaterials[i]).ToArray();
                else
                {
                    var key = (part.Colour[0], part.Colour[1], part.Colour[2], part.Colour[3]);
                    if (!replayLegacyMaterials.TryGetValue(key, out var material))
                        replayLegacyMaterials[key] = material = ReplayMaterial(new ReplaySurface { Colour = part.Colour });
                    renderer.sharedMaterial = material;
                }
                var bounds = replayMeshes[part.Mesh].bounds;
                var box = o.AddComponent<BoxCollider>(); box.center = bounds.center;
                box.size = new Vector3(Math.Max(.05f, bounds.size.x), Math.Max(.05f, bounds.size.y), Math.Max(.05f, bounds.size.z));
                pickable[o.Pointer] = new Hit(unit, Part.Body, 0); parts.Add((part, o));
            }
            if (actor.Parts.Count == 0)
                Block(root, new Vector3(0, 1, 0), new Vector3(3, 2, 6), TeamColours[unit.Team % 2], new Hit(unit, Part.Body, 0));
            replayVisuals.Add((actor, root, parts));
            ReplayBeltMarkers(actor, root);
        }
        // A version 4 replay needs its own tanks in the battle: its map is opened again with them (or, while this
        // battle's tanks are still being placed, they're looked for again shortly).
        if (missing)
        {
            if (string.Equals(Battle.Playing?.Name, file.Name, StringComparison.Ordinal) && Time.unscaledTime - replayLiveSince < 20) replayLiveRetry = Time.unscaledTime + 0.5f;
            else if (relaunchReplay == null) { relaunchReplay = ReplayLaunch(file); Say("Opening the replay's map with its tanks..."); }
        }
        ReplayAt(scrub);
        return true;
    }

    // ---------- version 4: the battle's own tanks, posed ----------

    /// A version 4 replay's tank in this battle: its recorded transforms found by their places, its wheels' axles, its
    /// own effects, and one moving transform the trace watches for the game posing it back.
    sealed class Posed
    {
        internal ReplayActor Actor = null!;
        internal VehicleBehaviour Tank = null!;
        internal readonly List<(ReplayPart Data, Transform Part, Vector3 Axle, float Side)> Parts = new();
        internal Renderer[] All = Array.Empty<Renderer>();
        internal UnityEngine.VFX.VisualEffect[] Smoke = Array.Empty<UnityEngine.VFX.VisualEffect>();
        internal ParticleSystem[] Particles = Array.Empty<ParticleSystem>();
        internal (float[] Forward, float[] Turn) Rolled;
        internal (UnityEngine.VFX.VisualEffect Effect, int Rate, int Richness)[] Exhausts = Array.Empty<(UnityEngine.VFX.VisualEffect, int, int)>();
        internal Transform? Probe;
        internal Vector3 ProbeAt;
        internal Quaternion ProbeTurn;
        internal bool Drifted, SmokeTold;
        internal float SmokeRun;
    }
    readonly List<Posed> replayLive = new();
    readonly List<(GameObject Flash, UnityEngine.VFX.VisualEffect Effect, float Born)> replayFlashes = new();
    Dictionary<string, UnityEngine.VFX.VisualEffectAsset>? flashAssets;
    float replayEffectsAt = -1;
    bool flashMissingTold;
    readonly Dictionary<object, bool> replayShown = new();
    BattleFile? relaunchReplay;
    float replayLiveRetry = -1, replayLiveSince;

    /// The copy a version 4 replay's map is opened with: every recorded tank spawned, nothing ordered, no rules.
    static BattleFile ReplayLaunch(BattleFile replay)
    {
        var copy = BattleFile.FromJson(replay.ToJson());
        copy.Mission = null;
        foreach (var unit in copy.Units) { unit.ClearPath(); unit.SetTarget(null); unit.Reserve = false; unit.Pick = false; unit.AtSpawn = false; }
        return copy;
    }

    /// Finds the battle's tank for a recorded one, its recorded transforms by their places, its bodies held still and its
    /// own belts hidden (the recorded ones show). False if that tank isn't in this battle.
    bool LiveTank(ReplayActor actor)
    {
        if (replayLive.Any(l => l.Actor == actor)) return true;
        if (Battle.TankOf(actor.Unit) is not { } tank) return false;
        // Stop & edit opens the replay in the battle it recorded, whose tanks the editor had hidden: shown again here.
        if (hiddenRenderers.Count > 0) RestoreTanks();
        var root = VehicleVisualGateway(tank)?.gameObject ?? tank.gameObject;
        var live = new Posed { Actor = actor, Tank = tank, All = VehicleVisualRenderers(root).ToArray(),
            Rolled = ReplayPoses.Rolled(actor.Keys, visualReplay?.Duration ?? 0),
            Exhausts = TankExhausts(root).ToArray(), Particles = root.GetComponentsInChildren<ParticleSystem>(true).ToArray() };
        live.Smoke = root.GetComponentsInChildren<UnityEngine.VFX.VisualEffect>(true).Concat(live.Exhausts.Select(e => e.Effect))
            .GroupBy(v => v.Pointer).Select(g => g.First()).ToArray();
        // The replay's tank may not have its engine running: its smoke plays as recorded.
        if (actor.Smoke.Count > 0) foreach (var (vfx, _, _) in live.Exhausts) vfx.Play();
        var recorded = new Dictionary<string, ReplayPart>(StringComparer.Ordinal);
        foreach (var part in actor.Parts) if (part.Key != null) recorded.TryAdd(part.Key, part);
        foreach (var (t, place) in Places(root.transform))
            if (recorded.TryGetValue(place, out var data))
                // A wheel turns about the tank's right (in its own space), as far as its side of the tank rolled.
                live.Parts.Add((data, t, data.Radius > 0 ? t.InverseTransformDirection(tank.transform.right) : Vector3.zero,
                    data.Radius > 0 ? tank.transform.InverseTransformPoint(t.position).x : 0));
        // Wheels a recording didn't keep (older ones, or wheels that never bounced) turn too, as the tank rolled.
        var posed = new HashSet<IntPtr>(live.Parts.Select(p => p.Part.Pointer));
        foreach (var (wheel, radius) in TankWheels(root))
            if (posed.Add(wheel.Pointer))
            {
                wheel.GetLocalPositionAndRotation(out var at, out var turn);
                live.Parts.Add((new ReplayPart { Mesh = -1, Radius = radius, Keys = { LocalKey(at, turn, 0) } }, wheel,
                    wheel.InverseTransformDirection(tank.transform.right), tank.transform.InverseTransformPoint(wheel.position).x));
            }
        // Watched for the game setting it back: a wheel if there is one, else a recorded moving part.
        live.Probe = (live.Parts.FirstOrDefault(p => p.Data.Radius > 0).Part ?? live.Parts.FirstOrDefault(p => p.Data.Keys.Count > 2).Part);
        int bodies = 0;
        foreach (var body in root.GetComponentsInChildren<Rigidbody>(true)) { body.interpolation = RigidbodyInterpolation.None; body.isKinematic = true; bodies++; }
        if (actor.Belts.Count > 0) HideInstancedBelts(root); // the recorded belts show instead
        replayLive.Add(live);
        PoseBeforeRender();
        Trace.Write($"replay {actor.Unit}: posing {live.Parts.Count} of {actor.Parts.Count} recorded parts ({live.Parts.Count(p => p.Data.Radius > 0)} wheels), "
            + $"{bodies} bodies held, {live.Smoke.Length + live.Particles.Length} effects ({live.Exhausts.Length} exhausts, {actor.Smoke.Count} smoke keys), "
            + $"{actor.Belts.Count} recorded belts ({silencedBelts.Count} of the game's swapped out); tank '{tank.name}' in '{root.name}'");
        return true;
    }

    /// Every live tank posed at `time`: its body, then each recorded transform's local pose (a wheel also turned).
    void ReplayLiveAt(float time)
    {
        static Vector3 V(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
        static Quaternion Q(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        foreach (var live in replayLive)
        {
            if (live.Tank == null) continue;
            var pose = ReplayPoses.At(live.Actor.Keys, time);
            live.Tank.transform.SetPositionAndRotation(V(pose.Position), Q(pose.Rotation));
            // Not there yet, or gone: every renderer.
            if (!replayShown.TryGetValue(live.Actor, out bool shown) || shown != pose.Visible)
            {
                replayShown[live.Actor] = pose.Visible;
                foreach (var r in live.All) if (r != null) r.forceRenderingOff = !pose.Visible;
            }
            if (!pose.Visible) continue;
            foreach (var (data, part, axle, side) in live.Parts)
            {
                if (part == null) continue;
                var p = ReplayPoses.At(data.Keys, time);
                var rotation = Q(p.Rotation);
                if (data.Radius > 0) rotation *= Quaternion.AngleAxis(ReplayPoses.WheelTurn(live.Rolled, time, side, data.Radius), axle);
                part.SetLocalPositionAndRotation(V(p.Position), rotation);
            }
            if (live.Probe != null) { live.ProbeAt = live.Probe.position; live.ProbeTurn = live.Probe.rotation; }
        }
    }

    /// The game's effects on the replay's tanks (engine smoke) and the recorded gun flashes, run on by the replay's own
    /// time while the battle is held still (time scale 0): a paused replay holds them too.
    void ReplayEffectsStep()
    {
        float dt = Math.Clamp(replayTime - replayEffectsAt, 0, 0.1f);
        // Flashes the playhead passed, playing on (not when it jumps).
        if (visualReplay is { } replay && replayEffectsAt >= 0 && replayTime > replayEffectsAt && replayTime - replayEffectsAt < 1)
            foreach (var e in replay.Effects)
                if (e.Time > replayEffectsAt && e.Time <= replayTime) Guard.Run("replay gun flash", () => PlayFlash(e));
        replayEffectsAt = replayTime;
        for (int i = replayFlashes.Count - 1; i >= 0; i--)
            // Gone once its smoke has cleared (or played back to before it), at most 20 s on.
            if (replayFlashes[i].Flash == null || replayTime < replayFlashes[i].Born || replayTime > replayFlashes[i].Born + 20
                || replayTime > replayFlashes[i].Born + 1 && replayFlashes[i].Effect != null && replayFlashes[i].Effect.aliveParticleCount == 0)
            { if (replayFlashes[i].Flash != null) Destroy(replayFlashes[i].Flash); replayFlashes.RemoveAt(i); }
        if (dt <= 0 || Time.timeScale > 0) return; // running time moves them itself
        foreach (var live in replayLive)
        {
            if (live.Actor.Smoke.Count > 0)
            {
                var (rate, dark) = ReplayPoses.SmokeAt(live.Actor.Smoke, replayTime);
                foreach (var (vfx, rateId, darkId) in live.Exhausts)
                {
                    if (vfx == null) continue;
                    if (vfx.HasFloat(rateId)) vfx.SetFloat(rateId, rate);
                    if (vfx.HasFloat(darkId)) vfx.SetFloat(darkId, dark);
                }
            }
            foreach (var vfx in live.Smoke) if (vfx != null) vfx.Simulate(dt, 1);
            foreach (var ps in live.Particles) if (ps != null) ps.Simulate(dt, true, false, false);
            if (!live.SmokeTold && (live.SmokeRun += dt) > 2)
            {
                live.SmokeTold = true;
                Trace.Write($"replay {live.Actor.Unit}: after 2 s of playing, {live.Smoke.Where(v => v != null).Sum(v => v.aliveParticleCount)} effect particles "
                    + $"({live.Exhausts.Where(e => e.Effect != null).Sum(e => e.Effect.aliveParticleCount)} exhaust smoke)");
            }
        }
        foreach (var (_, vfx, _) in replayFlashes) if (vfx != null) vfx.Simulate(dt, 1);
    }

    /// A recorded gun flash: the game's effect for that calibre (found loaded by its name), at the gun on the posed tank.
    void PlayFlash(ReplayEffect e)
    {
        var live = replayLive.FirstOrDefault(l => l.Actor.Unit == e.Unit);
        if (live?.Tank == null) return;
        flashAssets ??= Resources.FindObjectsOfTypeAll<UnityEngine.VFX.VisualEffectAsset>().Where(a => a != null)
            .GroupBy(a => a.name).ToDictionary(g => g.Key, g => g.First());
        if (!flashAssets.TryGetValue(e.Asset, out var asset) || asset == null)
        {
            if (!flashMissingTold) { flashMissingTold = true; Trace.Write($"replay: the gun flash effect '{e.Asset}' isn't loaded; shots show no flash"); }
            return;
        }
        var t = live.Tank.transform;
        var o = new GameObject("Replay gun flash");
        o.transform.SetPositionAndRotation(t.TransformPoint(new Vector3(e.Position[0], e.Position[1], e.Position[2])),
            t.rotation * new Quaternion(e.Rotation[0], e.Rotation[1], e.Rotation[2], e.Rotation[3]));
        o.transform.localScale = Vector3.one * e.Scale;
        var vfx = o.AddComponent<UnityEngine.VFX.VisualEffect>();
        vfx.visualEffectAsset = asset;
        vfx.Play();
        replayFlashes.Add((o, vfx, e.Time));
    }

    Material ReplayMaterial(ReplaySurface surface)
    {
        var shader = (!string.IsNullOrEmpty(surface.Shader) ? Shader.Find(surface.Shader) : null)
            ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        if (shader == null) throw new InvalidOperationException("The tank lighting shader is unavailable.");
        var material = new Material(shader) { name = "Battle replay tank paint", enableInstancing = true };
        var colour = new Color(surface.Colour[0], surface.Colour[1], surface.Colour[2], surface.Colour[3]);
        if (material.HasColor("_BaseColor")) material.SetColor("_BaseColor", colour);
        else if (material.HasColor("_Color")) material.SetColor("_Color", colour);
        if (material.HasFloat("_Metallic")) material.SetFloat("_Metallic", surface.Metallic);
        if (material.HasFloat("_Smoothness")) material.SetFloat("_Smoothness", surface.Smoothness);
        if (material.HasFloat("_DoubleSidedEnable")) material.SetFloat("_DoubleSidedEnable", 1);
        if (surface.Texture >= 0)
        {
            string property = material.HasTexture("_BaseColorMap") ? "_BaseColorMap"
                : material.HasTexture("_BaseMap") ? "_BaseMap" : "_MainTex";
            material.SetTexture(property, replayTextures[surface.Texture]);
            material.SetTextureScale(property, new Vector2(surface.Tiling[0], surface.Tiling[1]));
            material.SetTextureOffset(property, new Vector2(surface.Offset[0], surface.Offset[1]));
        }
        if (surface.Shader == shader.name) ApplyReplayShader(material, surface);
        if (shader.name == "HDRP/Lit") HDMaterial.ValidateMaterial(material);
        return material;
    }

    void ReplayAt(float time, bool sync = false)
    {
        replayTime = time;
        foreach (var (actor, root, parts) in replayVisuals)
        {
            ApplyPose(root, ReplayPoses.At(actor.Keys, time), local: false);
            foreach (var (data, o) in parts) ApplyPose(o, ReplayPoses.At(data.Keys, time), local: true);
        }
        ReplayLiveAt(time);
        ReplayBeltsAt(time);
        if (sync && replayVisuals.Count > 0) Physics.SyncTransforms(); // Scrubbing keeps frozen-scene picking at the displayed pose.
    }
    static void ApplyPose(GameObject o, ReplayPoses.Pose pose, bool local)
    {
        o.SetActive(pose.Visible);
        var at = new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z);
        var rotation = new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W);
        if (local) { o.transform.localPosition = at; o.transform.localRotation = rotation; }
        else o.transform.SetPositionAndRotation(at, rotation);
        o.transform.localScale = new Vector3(pose.Scale.X, pose.Scale.Y, pose.Scale.Z);
    }
    (Vector3 At, float Yaw)? ReplayAnchor(string id, float time)
    {
        if (C.Replay?.Actors.FirstOrDefault(a => a.Unit == id) is not { } actor) return null;
        var pose = ReplayPoses.At(actor.Keys, time);
        return (new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z),
            new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W).eulerAngles.y);
    }

    void ReplayInfoPanel()
    {
        var box = Ui.Panel(new Rect(Ui.W - 12 - Inspector, CameraDetailsY, Inspector, 130));
        var r = box.Inset(Ui.Pad);
        var replay = C.Replay!;
        Ui.Label(r.TakeTop(24), $"Recording: {replay.Actors.Count} tanks, {replay.Duration:0.0} s", Ui.Body, bold: true);
        Ui.Label(r.TakeTop(40), "The tanks move as recorded. You edit the cameras, what they follow, and the cuts.", Ui.Small, Ui.Dim, wrap: true);
        // Version 4 recordings made before transforms were watched kept only the parts' GUIDs: nothing of them moves.
        bool old = replay.VisualVersion < 4 || replay.Actors.Any(a => a.Parts.Count > 0 && a.Parts.All(p => p.Key?.StartsWith("t:") != true));
        Ui.Label(r.TakeTop(38), old ? "Recorded by an older version: turrets, guns and flashes don't show. Back to the battle and record it again."
            : replay.Simplified ? "Some tank parts were left out to keep the file small."
            : replay.AudioIncomplete ? "Some sounds couldn't be recorded (see the trace log)."
            : $"{replay.Sounds.Count} sounds, {replay.Effects.Count} gun flashes recorded.", Ui.Small, old || replay.Simplified ? Ui.Amber : Ui.Dim, wrap: true);
    }
}
