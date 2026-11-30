using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Sprocket.Vehicles;
using Sprocket.Vehicles.AssetManagement;
using Sprocket.Vehicles.Tracks;
using Sprocket.Vehicles.Tracks.Belts;
using UnityEngine;
using UnityEngine.Rendering;
using System.Text.Json;

namespace SprocketBattles;

public sealed partial class BattleEditor
{
    static IEnumerable<T> ReplayEach<T>(Il2CppSystem.Collections.Generic.IReadOnlyList<T> list)
    {
        int count = list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<T>>().Count;
        for (int i = 0; i < count; i++) yield return list[i];
    }

    /// Version 4: the battle's own tank, posed again on playback. Every transform under it is watched by its place (the
    /// game turns turrets and guns, and moves wheels and suspension arms, by moving transforms; on 0.2.57 neither the
    /// parts' GUID transforms nor the renderer register carried a turret's turn), and its track belts' segments recorded.
    void CapturePoses(Capture c, CapturedActor actor, float at)
    {
        var tank = actor.Tank;
        var root = VehicleVisualGateway(tank)?.gameObject ?? tank.gameObject;
        // The wheels' spin is worked out on playback from how far the tank rolled.
        var wheels = new Dictionary<IntPtr, float>();
        foreach (var (wheel, size) in TankWheels(root)) wheels[wheel.Pointer] = size;
        actor.Exhaust = TankExhausts(root).Select(e => ((UnityEngine.VFX.VisualEffect, int, int)?)e).FirstOrDefault();
        foreach (var (t, place) in Places(root.transform))
        {
            if (t.Pointer == tank.transform.Pointer) continue;
            t.GetLocalPositionAndRotation(out var p, out var q);
            wheels.TryGetValue(t.Pointer, out float radius);
            actor.Joints.Add(new CapturedJoint { Transform = t, Key = place, Position = p, Rotation = q, Radius = radius, Checked = at,
                Hot = radius > 0 || t.GetComponent<Rigidbody>() != null || t.GetComponent<VehicleObject>() != null });
        }
        // A battle's first moments draw no tracks: a belt that hasn't drawn yet is tried again each sample.
        actor.PendingBelts.AddRange(TankBeltRenderers(root));
        if (actor.PendingBelts.Count == 0)
            Trace.Write("replay belts: none drawn instanced; its tracks' belt renderers: " + string.Join(", ", root.GetComponentsInChildren<TrackAssembly>(true)
                .Select(t => t?.Controller is not { } controller ? "no controller" : controller.BeltRenderer is not { } drawn ? "none"
                    : drawn.TryCast<Il2CppSystem.Object>()?.GetIl2CppType()?.Name ?? "?")));
        CaptureBelts(c, actor);
        Trace.Write($"replay parts {actor.Data.Unit}: {actor.Joints.Count} transforms watched ({actor.Joints.Count(j => j.Hot)} every sample), "
            + $"{wheels.Count} wheels, {actor.Belts.Count} belts ({actor.PendingBelts.Count} not drawn yet), "
            + $"exhaust smoke {(actor.Exhaust is { } e && e.Effect.HasFloat(e.Rate) ? "found" : "not found")}");
    }

    /// A belt segment's mesh, kept once for every belt using it.
    static int? BeltGeometry(Capture c, Mesh mesh)
    {
        if (mesh == null || mesh.vertexCount < 3 || mesh.vertexCount > 65535 || mesh.subMeshCount > 64) return null;
        if (c.Meshes.TryGetValue(mesh.Pointer, out int index)) return index;
        var geometry = ReadReplayMesh(mesh);
        if (geometry.Triangles.Length == 0) return null;
        string identity = ReplayGeometry.Identity(geometry);
        if (!c.Geometry.TryGetValue(identity, out index))
        {
            int count = geometry.Vertices.Length / 3;
            if (c.Vertices + count > ReplayData.MaxVertices) return null;
            index = c.Data.Meshes.Count;
            c.Data.Meshes.Add(geometry); c.Geometry.Add(identity, index); c.Vertices += count;
        }
        c.Meshes[mesh.Pointer] = index;
        return index;
    }

    /// The tank's wheels by the game's tracks, with their radius.
    static IEnumerable<(Transform Wheel, float Radius)> TankWheels(GameObject root)
    {
        foreach (var track in root.GetComponentsInChildren<TrackAssembly>(true))
            if (track?.trackWheels is { } list)
                for (int i = 0; i < list.Count; i++)
                    if (list[i] is { } wheel && wheel.transform != null && wheel.radius > 0.01f) yield return (wheel.transform, wheel.radius);
    }

    /// The tank's exhaust smoke (under it, or the game's own following its body), with its rate and darkness ids.
    static IEnumerable<(UnityEngine.VFX.VisualEffect Effect, int Rate, int Richness)> TankExhausts(GameObject root)
    {
        var found = root.GetComponentsInChildren<Sprocket.Vehicles.Exhausts.ExhaustEffect>(true).ToList();
        if (found.Count == 0)
            found = FindObjectsOfType<Sprocket.Vehicles.Exhausts.ExhaustEffect>()
                .Where(e => e != null && e.body != null && e.body.transform.IsChildOf(root.transform)).ToList();
        foreach (var e in found)
            if (e?.visualEffect is { } vfx)
                yield return (vfx, Shader.PropertyToID(e.ratePropertyReference ?? "-"), Shader.PropertyToID(e.richnessPropertyReference ?? "-"));
    }

    /// Every transform under `root` with its place: sibling indexes down from it ("t:0/3/12"), the same for the same design.
    static IEnumerable<(Transform T, string Place)> Places(Transform root, string place = "t:")
    {
        for (int i = 0; i < root.childCount; i++)
        {
            var child = root.GetChild(i);
            if (child == null) continue;
            yield return (child, place + i);
            foreach (var below in Places(child, place + i + "/")) yield return below;
        }
    }

    static IVehicleGateway? VehicleVisualGateway(VehicleBehaviour tank)
    {
        if (tank.VehicleInfo?.TryCast<IVehicleGateway>() is { } gateway) return gateway;
        if (Battle.Mode?.vehicleSpawns is { } spawns)
            for (int i = 0; i < spawns.Count; i++)
                if (spawns[i]?.Vehicle?.TryCast<IVehicleGateway>() is { } candidate
                    && candidate.Behaviour?.TryCast<VehicleBehaviour>() is { } behaviour && behaviour.Pointer == tank.Pointer)
                    return candidate;
        return null;
    }

    static IEnumerable<Renderer> VehicleVisualRenderers(GameObject root)
    {
        var seen = new HashSet<IntPtr>();
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            if (renderer != null && seen.Add(renderer.Pointer)) yield return renderer;
        var tank = root.GetComponentInChildren<VehicleBehaviour>(true);
        if (tank != null && VehicleVisualGateway(tank)?.RendererRegister?.Groups is { } groups)
            foreach (var group in ReplayEach(groups))
            {
                if (group == null) continue;
                if (group.shadow?.Renderer is { } shadow && seen.Add(shadow.Pointer)) yield return shadow;
                if (group.lods is { } lods)
                    foreach (var lod in lods)
                        if (lod?.Renderer is { } renderer && seen.Add(renderer.Pointer)) yield return renderer;
            }
        foreach (var part in root.GetComponentsInChildren<VehicleObject>(true))
            foreach (var component in ReplayEach(part.Components))
                if (component?.TryCast<TrackBelt>() is { } belt && belt.segmentModels is { } segments)
                    foreach (var segment in segments)
                        if (segment?.renderer is { } renderer && seen.Add(renderer.Pointer)) yield return renderer;
    }

    static ReplayMesh ReadReplayMesh(Mesh mesh)
    {
        Vector3[] vertices, normals;
        Vector2[] uv;
        if (mesh.isReadable)
        { vertices = mesh.vertices.ToArray(); normals = mesh.normals.ToArray(); uv = mesh.uv.ToArray(); }
        else
        {
            var streams = new Dictionary<int, byte[]>();
            Vector3[] Attribute(VertexAttribute attribute, bool required)
            {
                if (!mesh.HasVertexAttribute(attribute))
                {
                    if (required) throw new InvalidDataException("The mesh has no positions.");
                    return Array.Empty<Vector3>();
                }
                int stream = mesh.GetVertexAttributeStream(attribute), format = (int)mesh.GetVertexAttributeFormat(attribute);
                int stride = mesh.GetVertexBufferStride(stream), offset = mesh.GetVertexAttributeOffset(attribute), dimension = mesh.GetVertexAttributeDimension(attribute);
                if (!streams.TryGetValue(stream, out var bytes))
                {
                    var buffer = mesh.GetVertexBuffer(stream);
                    try { streams[stream] = bytes = ReplayBuffer(buffer); }
                    finally { buffer?.Dispose(); }
                }
                int width = ReplayGeometry.AttributeBytes(format);
                if (stride <= 0 || dimension < 1 || dimension > 4 || offset < 0 || offset + dimension * width > stride
                    || (long)mesh.vertexCount * stride > bytes.Length) throw new InvalidDataException("Invalid GPU vertex layout.");
                var values = new Vector3[mesh.vertexCount];
                for (int i = 0; i < values.Length; i++)
                {
                    int start = checked(i * stride + offset);
                    values[i] = new Vector3(ReplayGeometry.Attribute(bytes, start, format),
                        dimension > 1 ? ReplayGeometry.Attribute(bytes, start + width, format) : 0,
                        dimension > 2 ? ReplayGeometry.Attribute(bytes, start + 2 * width, format) : 0);
                }
                return values;
            }
            vertices = Attribute(VertexAttribute.Position, true); normals = Attribute(VertexAttribute.Normal, false);
            uv = Attribute(VertexAttribute.TexCoord0, false).Select(v => new Vector2(v.x, v.y)).ToArray();
        }
        if (vertices.Any(v => !SpawnGround.Finite(v)) || normals.Any(v => !SpawnGround.Finite(v))
            || uv.Any(v => !float.IsFinite(v.x) || !float.IsFinite(v.y))) throw new InvalidDataException("Invalid mesh attributes.");
        var result = new ReplayMesh { Vertices = vertices.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray(),
            Normals = normals.Length == vertices.Length ? normals.SelectMany(v => new[] { v.x, v.y, v.z }).ToArray() : Array.Empty<float>(),
            Uv = uv.Length == vertices.Length ? uv.SelectMany(v => new[] { v.x, v.y }).ToArray() : Array.Empty<float>() };
        byte[]? indicesBytes = null;
        if (!mesh.isReadable)
        {
            var buffer = mesh.GetIndexBuffer();
            try { indicesBytes = ReplayBuffer(buffer); }
            finally { buffer?.Dispose(); }
        }
        long total = 0;
        for (int sub = 0; sub < mesh.subMeshCount; sub++)
        {
            var topology = mesh.GetTopology(sub);
            if (topology is not (MeshTopology.Triangles or MeshTopology.Quads))
            { result.Submeshes.Add(Array.Empty<int>()); continue; }
            int[] indices;
            if (mesh.isReadable) indices = mesh.GetIndices(sub, true).ToArray();
            else
            {
                var desc = mesh.GetSubMesh(sub);
                int width = mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2;
                if (desc.indexStart < 0 || desc.indexCount < 0 || ((long)desc.indexStart + desc.indexCount) * width > indicesBytes!.Length)
                    throw new InvalidDataException("Invalid GPU index range.");
                indices = new int[desc.indexCount];
                for (int i = 0; i < indices.Length; i++)
                {
                    int start = checked((desc.indexStart + i) * width);
                    indices[i] = checked((width == 4 ? (int)BitConverter.ToUInt32(indicesBytes, start) : BitConverter.ToUInt16(indicesBytes, start)) + desc.baseVertex);
                }
            }
            if (indices.Any(i => i < 0 || i >= vertices.Length)) throw new InvalidDataException("Out-of-range replay triangle.");
            int step = topology == MeshTopology.Quads ? 4 : 3;
            if (indices.Length % step != 0) throw new InvalidDataException("Incomplete mesh polygons.");
            if (step == 4)
            {
                var triangles = new int[checked(indices.Length / 4 * 6)];
                for (int i = 0, j = 0; i < indices.Length; i += 4, j += 6)
                { triangles[j] = indices[i]; triangles[j+1] = indices[i+1]; triangles[j+2] = indices[i+2];
                    triangles[j+3] = indices[i]; triangles[j+4] = indices[i+2]; triangles[j+5] = indices[i+3]; }
                indices = triangles;
            }
            total += indices.Length;
            if (total > vertices.Length * 12L) throw new InvalidDataException("Oversized replay triangle storage.");
            result.Submeshes.Add(indices);
        }
        result.Triangles = result.Submeshes.SelectMany(s => s).ToArray();
        return result;
    }

    static byte[] ReplayBuffer(GraphicsBuffer? buffer)
    {
        if (buffer == null || !buffer.IsValid()) throw new InvalidDataException("The mesh graphics buffer is unavailable.");
        long length = (long)buffer.count * buffer.stride;
        if (length <= 0 || length > 128 * 1024 * 1024) throw new InvalidDataException("Oversized mesh graphics buffer.");
        var bytes = new Il2CppStructArray<byte>(length);
        buffer.InternalGetData(bytes.Cast<Il2CppSystem.Array>(), 0, 0, checked((int)length), 1);
        return bytes.ToArray();
    }

    static int CaptureSurface(Capture c, Material? material, Renderer? renderer = null, int submesh = 0)
    {
        var pointer = material?.Pointer ?? IntPtr.Zero;
        if (renderer == null && c.Materials.TryGetValue(pointer, out int cached)) return cached;
        var surface = new ReplaySurface();
        if (material != null)
        {
            CaptureShader(c, surface, material, renderer, submesh);
            surface.Colour = new[] { 1f, 1f, 1f, 1f };
            foreach (string name in new[] { "_BaseColor", "_Color", "_BaseColour" })
                if (material.HasColor(name))
                { var colour = material.GetColor(name); surface.Colour = new[] { colour.r, colour.g, colour.b, colour.a }; break; }
            foreach (string name in new[] { VehicleMaterial.BaseColourTextureReference, "_BaseColorMap", "_MainTex", "_BaseColourTexture", "_BaseColorTexture" })
                if (material.HasTexture(name) && material.GetTexture(name) is { } texture)
                {
                    var scale = material.GetTextureScale(name); var offset = material.GetTextureOffset(name);
                    surface.Tiling = new[] { scale.x, scale.y }; surface.Offset = new[] { offset.x, offset.y };
                    if (!c.Textures.TryGetValue(texture.Pointer, out int image))
                    {
                        image = -1;
                        try
                        {
                            if (c.TextureBytes < ReplayData.MaxTextureBytes && c.Data.Textures.Count < 256)
                            {
                                var png = ReplayTexture(texture);
                                long bytes = (png.Length + 2L) / 3 * 4;
                                if (ReplayGeometry.Png(png) && c.TextureBytes + png.Length <= ReplayData.MaxTextureBytes
                                    && c.VisualBytes + bytes <= 64 * 1024 * 1024)
                                { image = c.Data.Textures.Count; c.Data.Textures.Add(png); c.TextureBytes += png.Length; c.VisualBytes += bytes; }
                            }
                        }
                        catch (Exception ex) { Trace.Write("replay texture: " + ex.Message); }
                        c.Textures[texture.Pointer] = image;
                    }
                    surface.Texture = image;
                    if (image < 0) c.Data.Simplified = true;
                    break;
                }
            if (material.HasFloat("_Metallic")) surface.Metallic = Math.Clamp(material.GetFloat("_Metallic"), 0, 1);
            if (material.HasFloat("_Smoothness")) surface.Smoothness = Math.Clamp(material.GetFloat("_Smoothness"), 0, 1);
        }
        string identity = JsonSerializer.Serialize(surface);
        if (c.SurfaceIdentities.TryGetValue(identity, out int index)) return index;
        index = c.Data.Surfaces.Count; c.Data.Surfaces.Add(surface); c.SurfaceIdentities[identity] = index;
        if (renderer == null) c.Materials[pointer] = index;
        return index;
    }

    static byte[] ReplayTexture(Texture texture)
    {
        if (texture.width <= 0 || texture.height <= 0) throw new InvalidDataException("Empty material texture.");
        float factor = Math.Min(1, 2048f / Math.Max(texture.width, texture.height));
        int width = Math.Max(1, (int)(texture.width * factor)), height = Math.Max(1, (int)(texture.height * factor));
        RenderTexture? target = null; Texture2D? copy = null;
        var previous = RenderTexture.active;
        try
        {
            target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(texture, target); RenderTexture.active = target;
            copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0); copy.Apply();
            return ImageConversion.EncodeToPNG(copy).ToArray();
        }
        finally
        {
            RenderTexture.active = previous;
            if (target != null) RenderTexture.ReleaseTemporary(target);
            if (copy != null) Destroy(copy);
        }
    }
}
