using Sprocket.ContinuousTracks.Instanced;
using Sprocket.Vehicles;
using Sprocket.Vehicles.Tracks.Belts;
using UnityEngine;

namespace SprocketBattles;

public sealed partial class BattleEditor
{
    sealed class CapturedBelt
    {
        internal TrackBelt? Belt; // the game's belt part, where it still has one (not on 0.2.57)
        internal TrackBeltInstancedRenderer Renderer = null!;
        internal int Variant;
        internal bool Stopped, Local; // Local: its segments are kept relative to the renderer's parent, not the world
        internal ReplayBelt Data = new();
    }
    sealed class BeltVisual
    {
        internal ReplayBelt Data = null!;
        internal GameObject[] Segments = Array.Empty<GameObject>();
        internal int Frame = -1;
        internal float[] Before = Array.Empty<float>(), After = Array.Empty<float>();
        internal (float[] Forward, float[] Turn) Rolled; // how far its tank rolled, to run the segments on between frames
        internal float Side; // how far right of the tank's centre the belt runs
        internal (float X, float Z) Centre; // where its middle is kept against the hull
    }
    readonly List<(TrackBeltInstancedRenderer Renderer, bool Visible)> hiddenBelts = new();
    readonly List<BeltVisual> replayBelts = new();

    /// The tank's belts that hadn't drawn yet, tried again.
    void CaptureBelts(Capture c, CapturedActor actor)
    {
        for (int i = actor.PendingBelts.Count - 1; i >= 0; i--)
        {
            var (renderer, belt) = actor.PendingBelts[i];
            if (CaptureInstancedBelt(c, actor, renderer, belt) is not { } done) continue;
            actor.PendingBelts.RemoveAt(i);
            if (!done) c.Data.Simplified = true;
        }
    }

    /// A belt's segments recorded from its instanced renderer: true when kept, false when it can't be, null when the
    /// renderer hasn't drawn yet.
    bool? CaptureInstancedBelt(Capture c, CapturedActor actor, TrackBeltInstancedRenderer renderer, TrackBelt? belt)
    {
        try
        {
            if (renderer._transformBuffers is not { } buffers || renderer._variantCountCache is not { } counts
                || !Enumerable.Range(0, Math.Min(buffers.Length, counts.Length)).Any(v => counts[v] > 0 && buffers[v] != null)) return null;
            bool local = BeltIsLocal(actor, renderer, buffers);
            string? shader = null;
            for (int variant = 0; variant < Math.Min(buffers.Length, counts.Length); variant++)
            {
                int count = counts[variant];
                if (count < 1) continue;
                if (count > 2048 || c.Actors.Sum(a => a.Data.Belts.Sum(b => b.Count)) + actor.Data.Belts.Sum(b => b.Count) + count > 8192)
                { c.Data.Simplified = true; continue; }
                Mesh? mesh = null; int? index = null;
                for (int lod = 0; lod < renderer.lodCount; lod++)
                    if ((mesh = renderer.GetMeshForLOD(variant, lod)) != null && (index = BeltGeometry(c, mesh)) != null) break;
                if (index == null) { c.Data.Simplified = true; continue; }
                var data = new ReplayBelt { Count = count, Mesh = index.Value,
                    Surface = CaptureSurface(c, belt?.segmentMaterialOverride?.Material ?? belt?.segmentMaterial?.Material ?? renderer.material) };
                // Without the game's belt part only the renderer's own material is known, which may draw from the game's
                // instance buffer: a replay's plain segments take the lit shader, with its colour and texture.
                if (belt == null && c.Data.Surfaces[data.Surface] is { Shader: not "HDRP/Lit" } surface)
                { shader = surface.Shader; surface.Shader = "HDRP/Lit"; surface.Keywords = Array.Empty<string>(); }
                var captured = new CapturedBelt { Belt = belt, Renderer = renderer, Variant = variant, Data = data, Local = local };
                CaptureBeltFrame(c, actor, captured, 0, true);
                if (data.Frames.Count == 0) { c.Data.Simplified = true; continue; }
                actor.Data.Belts.Add(data); actor.Belts.Add(captured);
            }
            Trace.Write($"replay belts {actor.Data.Unit}: {actor.Data.Belts.Sum(b => b.Count)} instanced segments{(local ? ", kept by their track" : "")}"
                + (shader != null ? $", shown lit (the game's shader '{shader}')" : ""));
            return true; // Editor segment renderers are inactive proxies when the instanced renderer owns the belt.
        }
        catch (Exception ex) { c.Data.Simplified = true; Trace.Write("replay instanced belt: " + ex.Message); return false; }
    }

    /// Whether a belt's segment matrices are relative to the renderer's parent rather than the world: its first segment
    /// is read both ways, and the one that lands by the tank wins.
    static bool BeltIsLocal(CapturedActor actor, TrackBeltInstancedRenderer renderer, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GraphicsBuffer> buffers)
    {
        if (renderer.parent == null || buffers.Length == 0 || buffers[0] is not { } buffer || buffer.stride < 64) return false;
        var bytes = ReplayBuffer(buffer);
        if (bytes.Length < 64) return false;
        var first = new Vector3(BitConverter.ToSingle(bytes, 48), BitConverter.ToSingle(bytes, 52), BitConverter.ToSingle(bytes, 56));
        var tank = actor.Tank.transform.position;
        return Vector3.Distance(renderer.parent.TransformPoint(first), tank) < Vector3.Distance(first, tank);
    }

    void CaptureBeltFrame(Capture c, CapturedActor actor, CapturedBelt belt, float at, bool alive)
    {
        if (belt.Stopped) return;
        try
        {
            var data = belt.Data;
            bool visible = alive && (belt.Belt == null || belt.Belt.segmentsVisible);
            byte[] packed;
            if (!visible && data.Frames.Count > 0) packed = data.Frames[^1].Data;
            else
            {
                var buffer = belt.Renderer._transformBuffers[belt.Variant];
                if (buffer == null || buffer.stride < 64 || buffer.count < data.Count) throw new InvalidDataException("Missing live belt transform buffer.");
                var bytes = ReplayBuffer(buffer);
                var m = actor.Tank.transform.worldToLocalMatrix;
                if (belt.Local && belt.Renderer.parent != null) m = m * belt.Renderer.parent.localToWorldMatrix;
                var toHull = new System.Numerics.Matrix4x4(m.m00, m.m10, m.m20, m.m30, m.m01, m.m11, m.m21, m.m31,
                    m.m02, m.m12, m.m22, m.m32, m.m03, m.m13, m.m23, m.m33);
                var floats = ReplayMedia.BeltPoses(bytes, buffer.stride, data.Count, toHull);
                var raw = new byte[floats.Length * 4]; Buffer.BlockCopy(floats, 0, raw, 0, raw.Length); packed = ReplayMedia.Pack(raw);
            }
            if (data.Frames.Count > 0 && data.Frames[^1].Visible == visible && data.Frames[^1].Data.SequenceEqual(packed)) return;
            var before = data.Frames.LastOrDefault(); float hold = Math.Max(0, at - .1f);
            bool addHold = before != null && hold > before.Time + .001f;
            if (c.BeltBytes + packed.Length + (addHold ? before!.Data.Length : 0) > ReplayMedia.MaxBeltBytes
                || c.BeltDecodedBytes + data.Count * 40L * (addHold ? 2 : 1) > 512L * 1024 * 1024)
            { c.Data.Simplified = true; return; }
            if (addHold)
            {
                data.Frames.Add(new ReplayBeltFrame { Time = hold, Visible = before!.Visible, Data = before.Data });
                c.BeltBytes += before.Data.Length; c.BeltDecodedBytes += data.Count * 40L;
            }
            var frame = new ReplayBeltFrame { Time = at, Visible = visible, Data = packed };
            if (data.Frames.Count > 0 && data.Frames[^1].Time == at)
            { c.BeltBytes -= data.Frames[^1].Data.Length; data.Frames[^1] = frame; }
            else data.Frames.Add(frame);
            c.BeltBytes += packed.Length;
            c.BeltDecodedBytes += data.Count * 40L;
        }
        catch (Exception ex)
        {
            belt.Stopped = true;
            c.Data.Simplified = true;
            if (belt.Data.Frames.Count > 0 && belt.Data.Frames[^1].Visible && at > belt.Data.Frames[^1].Time)
            {
                var previous = belt.Data.Frames[^1];
                if (c.BeltBytes + previous.Data.Length <= ReplayMedia.MaxBeltBytes && c.BeltDecodedBytes + belt.Data.Count * 40L <= 512L * 1024 * 1024)
                {
                    belt.Data.Frames.Add(new ReplayBeltFrame { Time = at, Visible = false, Data = previous.Data });
                    c.BeltBytes += previous.Data.Length; c.BeltDecodedBytes += belt.Data.Count * 40L;
                }
            }
            Trace.Write("replay belt frame: " + ex.Message);
        }
    }

    void HideInstancedBelts(GameObject root)
    {
        var tank = root.GetComponentInChildren<VehicleBehaviour>(true);
        var visualRoot = tank != null ? VehicleVisualGateway(tank)?.gameObject ?? root : root;
        foreach (var (renderer, _) in TankBeltRenderers(visualRoot))
            if (!hiddenBelts.Any(b => b.Renderer.Pointer == renderer.Pointer))
            { hiddenBelts.Add((renderer, renderer.visible)); renderer.visible = false; }
        // 0.2.57 draws a belt whatever its visible flag says (a replay showed its tracks twice): while hidden, the
        // track's controller draws through the game's empty belt renderer, and gets its own back on restore.
        foreach (var track in visualRoot.GetComponentsInChildren<Sprocket.Vehicles.Tracks.TrackAssembly>(true))
            if (track?.Controller?.TryCast<Sprocket.ContinuousTracks.TrackBehaviour>() is { } controller
                && controller.BeltRenderer is { } drawn && drawn.TryCast<TrackBeltInstancedRenderer>() != null)
            {
                silencedBelts.Add((controller, drawn));
                controller._BeltRenderer_k__BackingField = new Sprocket.ContinuousTracks.NullBeltRenderer().Cast<Sprocket.ContinuousTracks.ITrackBeltRenderer>();
            }
    }
    readonly List<(Sprocket.ContinuousTracks.TrackBehaviour Track, Sprocket.ContinuousTracks.ITrackBeltRenderer Drawn)> silencedBelts = new();

    /// A tank's instanced belt renderers, with the game's belt part where it still has one. On 0.2.57 the belts are
    /// neither under the tank nor among its parts: only its tracks' controllers know their renderers.
    static List<(TrackBeltInstancedRenderer Renderer, TrackBelt? Belt)> TankBeltRenderers(GameObject root)
    {
        var found = new List<(TrackBeltInstancedRenderer, TrackBelt?)>();
        var seen = new HashSet<IntPtr>();
        foreach (var belt in TankBelts(root))
            if (belt.beltRenderer?.TryCast<TrackBeltInstancedRenderer>() is { } renderer && seen.Add(renderer.Pointer)) found.Add((renderer, belt));
        foreach (var track in root.GetComponentsInChildren<Sprocket.Vehicles.Tracks.TrackAssembly>(true))
            if (track?.Controller?.BeltRenderer?.TryCast<TrackBeltInstancedRenderer>() is { } renderer && seen.Add(renderer.Pointer)) found.Add((renderer, null));
        return found;
    }

    /// A tank's track belts. On 0.2.57 they aren't in their parts' component lists (a recording found none), so they're
    /// also looked for under the tank and among all belts by the part they belong to.
    static List<TrackBelt> TankBelts(GameObject root)
    {
        var parts = new HashSet<IntPtr>();
        var found = new List<TrackBelt>();
        var seen = new HashSet<IntPtr>();
        void Add(TrackBelt? belt) { if (belt != null && seen.Add(belt.Pointer)) found.Add(belt); }
        foreach (var part in root.GetComponentsInChildren<VehicleObject>(true))
        {
            if (part == null) continue;
            parts.Add(part.Pointer);
            foreach (var component in ReplayEach(part.Components)) Add(component?.TryCast<TrackBelt>());
        }
        foreach (var belt in root.GetComponentsInChildren<TrackBelt>(true)) Add(belt);
        foreach (var belt in UnityEngine.Object.FindObjectsOfType<TrackBelt>())
            if (belt != null && belt.vehicleObject != null && parts.Contains(belt.vehicleObject.Pointer)) Add(belt);
        return found;
    }
    void RestoreInstancedBelts()
    {
        foreach (var (renderer, visible) in hiddenBelts) renderer.visible = visible;
        hiddenBelts.Clear();
        foreach (var (track, drawn) in silencedBelts) track._BeltRenderer_k__BackingField = drawn;
        silencedBelts.Clear();
    }
    void ReplayBeltMarkers(ReplayActor actor, GameObject root)
    {
        if (actor.Belts.Count == 0) return;
        var rolled = ReplayPoses.Rolled(actor.Keys, visualReplay?.Duration ?? 0);
        float Speed(float t) => System.Numerics.Vector3.Distance(ReplayPoses.At(actor.Keys, t + 0.05f).Position, ReplayPoses.At(actor.Keys, t - 0.05f).Position) / 0.1f;
        foreach (var belt in actor.Belts)
        {
            // A moving tank's belt was read a moment off its hull's pose: its middle is kept where it was with the tank
            // slowest (past the first two frames, which a late-drawn belt fills in from later on).
            var still = belt.Frames.Skip(belt.Frames.Count > 2 ? 2 : 0).MinBy(f => Speed(f.Time))!;
            var centre = ReplayMedia.BeltCentre(DecodeBelt(belt, still), belt.Count);
            var visual = new BeltVisual { Data = belt, Segments = new GameObject[belt.Count], Rolled = rolled, Centre = centre, Side = centre.X };
            for (int i = 0; i < belt.Count; i++)
            {
                var segment = new GameObject("Replay track segment"); segment.transform.SetParent(root.transform, false);
                segment.AddComponent<MeshFilter>().sharedMesh = replayMeshes[belt.Mesh];
                var renderer = segment.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = Enumerable.Repeat(replayMaterials[belt.Surface], replayMeshes[belt.Mesh].subMeshCount).ToArray();
                visual.Segments[i] = segment;
            }
            replayBelts.Add(visual);
        }
    }
    void ReplayBeltsAt(float time)
    {
        foreach (var visual in replayBelts)
        {
            var frames = visual.Data.Frames; int lo = 0, hi = frames.Count - 1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (frames[m].Time <= time) lo = m; else hi = m - 1; }
            var a = frames[lo];
            int count = visual.Data.Count;
            if (visual.Frame != lo)
            {
                visual.Before = DecodeBelt(visual.Data, a);
                var (x, z) = ReplayMedia.BeltCentre(visual.Before, count);
                for (int i = 0; i < count; i++) { visual.Before[i * 10] += visual.Centre.X - x; visual.Before[i * 10 + 2] += visual.Centre.Z - z; }
                if (visual.After.Length != visual.Before.Length) visual.After = new float[visual.Before.Length];
                visual.Frame = lo;
            }
            // Between recorded frames the segments run on along their loop as far as their side of the tank rolled
            // (as its wheels turn), not straight to where each was a tenth of a second later.
            float rolled = ReplayPoses.RolledAt(visual.Rolled, time, visual.Side) - ReplayPoses.RolledAt(visual.Rolled, a.Time, visual.Side);
            ReplayMedia.AlongBelt(visual.Before, count, rolled, visual.After);
            var p = visual.After;
            for (int i = 0; i < visual.Segments.Length; i++)
            {
                var segment = visual.Segments[i]; segment.SetActive(a.Visible); if (!a.Visible) continue;
                int o = i * 10;
                segment.transform.localPosition = new Vector3(p[o], p[o + 1], p[o + 2]);
                segment.transform.localRotation = new Quaternion(p[o + 3], p[o + 4], p[o + 5], p[o + 6]);
                segment.transform.localScale = new Vector3(p[o + 7], p[o + 8], p[o + 9]);
            }
        }
    }

    static float[] DecodeBelt(ReplayBelt belt, ReplayBeltFrame frame)
    {
        var bytes = ReplayMedia.Unpack(frame.Data, belt.Count * 40); var floats = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length); return floats;
    }
}
