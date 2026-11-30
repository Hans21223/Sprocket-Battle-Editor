namespace SprocketBattles;

/// A battle's fog, by the game's own Custom Battle preset names and their attenuation distances. None is a clear view:
/// the game's own None still fogs at 1 km, which shows as mist across a city map.
public static class BattleFog
{
    public static IReadOnlyList<string> Names { get; } = new[] { "None", "Light", "Medium", "Heavy", "Very Heavy" };

    /// How far the fog lets one see, in metres.
    public static float Distance(string? name) => name switch
    {
        "Light" => 500, "Medium" => 250, "Heavy" => 100, "Very Heavy" => 20, _ => 1e6f,
    };
}
