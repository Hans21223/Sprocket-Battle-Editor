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
                replayToOpen = replay.Battle.Cinema!.Replay!.VisualVersion >= 4 ? ReplayLaunch(replay.Battle) : replay.Battle;
                if (!ReturnToMainMenu()) { replayToOpen = null; return; }
                replayList = null;
            }
        }
        catch (Exception ex) { Trace.Write($"replay open: {ex}"); Say("Couldn't open replay: " + ex.Message); }
    }

    /// Every frame, late: the live tanks posed again (the game may set its own poses back each frame), and once per tank
    /// the trace says if it did.
    void ReplayLiveHold()
    {
        if (!editing || replayLive.Count == 0) return;
        foreach (var (actor, (part, set)) in replayProbe)
            if (part != null && Vector3.Distance(part.position, set) > 0.01f && replayDrifted.Add(actor))
                Trace.Write($"replay {actor.Unit}: the game moved model '{part.name}' {Vector3.Distance(part.position, set):0.00} m back since it was posed; it's posed again every frame");
        ReplayLiveAt(replayTime);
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
        replayLive.Clear(); replayShown.Clear(); replayProbe.Clear(); replayLiveSince = Time.unscaledTime;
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

    readonly List<(ReplayActor Actor, VehicleBehaviour Tank, List<(ReplayPart Data, Transform[] Parts, Renderer[] Renderers)> Parts, Renderer[] All)> replayLive = new();
    readonly Dictionary<ReplayActor, (Transform Part, Vector3 Set)> replayProbe = new();
    readonly HashSet<ReplayActor> replayDrifted = new();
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

    /// Finds the battle's tank for a recorded one, its parts by GUID (parents first), its bodies held still and its
    /// own belts hidden (the recorded ones show). False if that tank isn't in this battle.
    bool LiveTank(ReplayActor actor)
    {
        if (replayLive.Any(l => l.Actor == actor)) return true;
        if (Battle.TankOf(actor.Unit) is not { } tank) return false;
        // Stop & edit opens the replay in the battle it recorded, whose tanks the editor had hidden: shown again here.
        if (hiddenRenderers.Count > 0) RestoreTanks();
        var root = VehicleVisualGateway(tank)?.gameObject ?? tank.gameObject;
        var byGuid = new Dictionary<string, VehicleObject>(StringComparer.Ordinal);
        foreach (var part in root.GetComponentsInChildren<VehicleObject>(true))
            if (part != null && !string.IsNullOrEmpty(part.GUID)) byGuid.TryAdd(part.GUID, part);
        var groups = new List<(Transform[] Transforms, Renderer[] Renderers)>();
        if (VehicleVisualGateway(tank)?.RendererRegister?.Groups is { } registered)
            foreach (var group in ReplayEach(registered))
            {
                var renderers = new List<Renderer>();
                if (group?.lods != null) foreach (var lod in group.lods) if (lod?.Renderer is { } r) renderers.Add(r);
                if (group?.shadow?.Renderer is { } s) renderers.Add(s);
                groups.Add((renderers.Select(r => r.transform).GroupBy(t => t.Pointer).Select(g => g.First()).ToArray(), renderers.ToArray()));
            }
        int Depth(Transform t) { int d = 0; for (var p = t.parent; p != null; p = p.parent) d++; return d; }
        var objects = actor.Parts.Where(p => p.Key != null && byGuid.ContainsKey(p.Key))
            .Select(p => (Data: p, Parts: new[] { byGuid[p.Key!].transform }, Renderers: (Renderer[])byGuid[p.Key!].GetComponentsInChildren<Renderer>(true)))
            .OrderBy(p => Depth(p.Parts[0]));
        // The models last, so their recorded poses hold whatever their parents did.
        var models = actor.Parts.Where(p => p.Key is { } key && key.StartsWith("g:") && int.TryParse(key[2..], out int g) && g >= 0 && g < groups.Count)
            .Select(p => (Data: p, Parts: groups[int.Parse(p.Key![2..])].Transforms, Renderers: groups[int.Parse(p.Key![2..])].Renderers));
        var parts = objects.Concat(models).ToList();
        int bodies = 0;
        foreach (var body in root.GetComponentsInChildren<Rigidbody>(true)) { body.interpolation = RigidbodyInterpolation.None; body.isKinematic = true; bodies++; }
        if (actor.Belts.Count > 0) HideInstancedBelts(root); // the recorded belts show instead
        replayLive.Add((actor, tank, parts, VehicleVisualRenderers(root).ToArray()));
        Trace.Write($"replay {actor.Unit}: posing {parts.Count} of {actor.Parts.Count} recorded parts ({groups.Count} models on the tank), {bodies} bodies held, "
            + $"{actor.Belts.Count} recorded belts; tank '{tank.name}' in '{root.name}'");
        return true;
    }

    /// Every live tank posed at `time`: its body, then each part (parents first) from its pose relative to the tank.
    void ReplayLiveAt(float time)
    {
        static Vector3 V(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
        static Quaternion Q(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        bool Show(object key, Renderer[] renderers, bool visible)
        {
            if (replayShown.TryGetValue(key, out bool was) && was == visible) return false;
            replayShown[key] = visible;
            foreach (var r in renderers) if (r != null) r.forceRenderingOff = !visible;
            return true;
        }
        foreach (var (actor, tank, parts, all) in replayLive)
        {
            if (tank == null) continue;
            var pose = ReplayPoses.At(actor.Keys, time);
            var at = V(pose.Position); var rotation = Q(pose.Rotation);
            tank.transform.SetPositionAndRotation(at, rotation);
            // Not there yet, or gone: every renderer; its parts' own visibility is set again after it shows.
            if (Show(actor, all, pose.Visible)) foreach (var (data, _, _) in parts) replayShown.Remove(data);
            if (!pose.Visible) continue;
            foreach (var (data, transforms, renderers) in parts)
            {
                var p = ReplayPoses.At(data.Keys, time);
                var world = at + rotation * V(p.Position);
                foreach (var part in transforms) if (part != null) part.SetPositionAndRotation(world, rotation * Q(p.Rotation));
                if (!replayProbe.ContainsKey(actor) && data.Key?.StartsWith("g:") == true && transforms.Length > 0 && transforms[0] != null)
                    replayProbe[actor] = (transforms[0], world);
                else if (replayProbe.TryGetValue(actor, out var probe) && transforms.Length > 0 && probe.Part == transforms[0])
                    replayProbe[actor] = (probe.Part, world);
                Show(data, renderers, p.Visible);
            }
        }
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
        var box = Ui.Panel(new Rect(Ui.W - 12 - Inspector, CameraDetailsY, Inspector, 112));
        var r = box.Inset(Ui.Pad);
        Ui.Label(r.TakeTop(24), $"Recording: {C.Replay!.Actors.Count} tanks, {C.Replay.Duration:0.0} s", Ui.Body, bold: true);
        Ui.Label(r.TakeTop(40), "The tanks move as recorded. You edit the cameras, what they follow, and the cuts.", Ui.Small, Ui.Dim, wrap: true);
        Ui.Label(r.TakeTop(20), C.Replay.VisualVersion < 4 ? "Older recording: copied models; record again for the real tanks."
            : C.Replay.Simplified ? "Some tank parts were left out to keep the file small."
            : C.Replay.AudioIncomplete ? "Some sounds couldn't be recorded (see the trace log)."
            : $"{C.Replay.Sounds.Count} recorded sounds.", Ui.Small, C.Replay.Simplified ? Ui.Amber : Ui.Dim);
    }
}
