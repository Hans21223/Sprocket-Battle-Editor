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
            if (string.Equals(replay.Battle.Map, map, StringComparison.OrdinalIgnoreCase)) LoadReplay(replay);
            else
            {
                // Finish the native return before launching the replay's map. Never invoke a stale menu delegate.
                replayToOpen = replay.Battle;
                if (!ReturnToMainMenu()) { replayToOpen = null; return; }
                replayList = null;
            }
        }
        catch (Exception ex) { Trace.Write($"replay open: {ex}"); Say("Couldn't open replay: " + ex.Message); }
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
        foreach (var actor in replay.Actors)
        {
            var unit = file.Units.FirstOrDefault(u => u.Id == actor.Unit);
            if (unit == null) continue;
            var root = new GameObject("Replay tank " + actor.Unit);
            markers.Add((unit, root));
            var parts = new List<(ReplayPart Data, GameObject Object)>();
            foreach (var part in actor.Parts)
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
        ReplayAt(scrub);
        return true;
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
        Ui.Label(r.TakeTop(20), C.Replay.VisualVersion < 3 ? "Older recording: record again for painted tanks."
            : C.Replay.Simplified ? "Some tank parts were left out to keep the file small."
            : C.Replay.AudioIncomplete ? "Some sounds couldn't be recorded (see the trace log)."
            : $"{C.Replay.Sounds.Count} recorded sounds.", Ui.Small, C.Replay.Simplified ? Ui.Amber : Ui.Dim);
    }
}
