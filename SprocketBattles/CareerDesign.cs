using System.Text.Json;

namespace SprocketBattles;

/// What a career reads from a saved design: its header's technology date, mass (kg) and cost, its occupied crew seats,
/// its cannons' calibres (mm) and whether it has a turret ring. No game types, so the tests run it.
public sealed record DesignFacts(DateTime Date, float Mass, int Cost, int Crew, int[] Calibres, bool Turret)
{
    public int MainGun => Calibres.Length == 0 ? 0 : Calibres.Max();

    static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// Null when the text isn't a dated blueprint: a design from before dates can't be checked against research.
    public static DesignFacts? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, Lenient);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("header", out var header)
                || header.ValueKind != JsonValueKind.Object || !header.TryGetProperty("creationDate", out var created)
                || created.ValueKind != JsonValueKind.String || Eras.Date(created.GetString()) is not { } date) return null;
            float mass = header.TryGetProperty("mass", out var m) && m.TryGetSingle(out float kg) ? kg : 0;
            int cost = header.TryGetProperty("cost", out var c) && c.TryGetDouble(out double price) ? (int)Math.Round(price) : 0;
            int crew = 0;
            var calibres = new List<int>();
            if (root.TryGetProperty("blueprints", out var parts) && parts.ValueKind == JsonValueKind.Array)
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("type", out var type)
                        || !part.TryGetProperty("blueprint", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                    if (type.ValueEquals("crewSeat") && !(data.TryGetProperty("occupied", out var seated) && seated.ValueKind == JsonValueKind.False)) crew++;
                    else if (type.ValueEquals("cannon") && data.TryGetProperty("caliber", out var bore) && bore.TryGetDouble(out double mm))
                        calibres.Add((int)Math.Round(mm));
                }
            bool turret = root.TryGetProperty("objects", out var objects) && objects.ValueKind == JsonValueKind.Array
                && objects.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.Object && o.TryGetProperty("turretRing", out _));
            return new DesignFacts(date, mass, cost, crew, calibres.ToArray(), turret);
        }
        catch (JsonException) { return null; }
    }
}
