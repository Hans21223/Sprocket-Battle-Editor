namespace SprocketBattles;

/// The war's world map, made from a seed: a continent split into regions (a sector each), which regions border which,
/// and the two capitals at its far ends. A save keeps the sectors' places and borders; the picture is drawn again from
/// those and the map's seed. Nothing here touches Unity, so the tests run it.
public static class CareerMap
{
    public const int Width = 730, Height = 507;  // the picture's pixels (shown at twice that)
    public const byte Sea = 255, Island = 254;   // water, and land off the continent (no one's)

    public sealed record World(int Seed, (float X, float Y)[] Sites, List<int>[] Borders, bool[] Ours, int Home, int Capital);

    /// A map for a seed, tried again with the next seed until every region has room, the regions all join up and each
    /// side's are one piece (a few tries at most).
    public static World Make(int seed, int count)
    {
        for (int attempt = 0; attempt < 100; attempt++)
            if (Try(unchecked(seed + attempt * 7919), count) is { } world) return world;
        throw new InvalidOperationException("No world map could be made.");
    }

    static World? Try(int seed, int count)
    {
        var land = Land(seed);
        var cells = new List<int>();
        for (int p = 0; p < land.Length; p++) if (land[p] == 1) cells.Add(p);
        // Each region's place: of a few random spots on the land, the one furthest from the places so far.
        var rng = new Random(seed);
        var sites = new (float X, float Y)[count];
        for (int i = 0; i < count; i++)
        {
            float best = -1;
            for (int k = 0; k < 40; k++)
            {
                int p = cells[rng.Next(cells.Count)];
                float x = p % Width + 0.5f, y = p / Width + 0.5f, d = float.MaxValue;
                for (int j = 0; j < i; j++) d = Math.Min(d, Sq(sites[j].X * Width - x) + Sq(sites[j].Y * Height - y));
                if (d > best) { best = d; sites[i] = (x / Width, y / Height); }
            }
        }
        var regions = Regions(seed, sites, land);
        var area = new int[count];
        foreach (byte r in regions) if (r < count) area[r]++;
        if (area.Min() < cells.Count / count / 4) return null;
        var borders = Borders(regions, count);
        int home = 0, capital = 0;
        for (int i = 1; i < count; i++)
        {
            if (sites[i].X < sites[home].X) home = i;
            if (sites[i].X > sites[capital].X) capital = i;
        }
        var fromHome = Hops(borders, home, _ => true);
        var fromCapital = Hops(borders, capital, _ => true);
        if (fromHome.Any(h => h < 0)) return null;
        // Each region goes to the capital it's fewer borders from (a tie: the nearer one across).
        float middle = (sites[home].X + sites[capital].X) / 2;
        var ours = Enumerable.Range(0, count).Select(i => fromHome[i] < fromCapital[i] || fromHome[i] == fromCapital[i] && sites[i].X < middle).ToArray();
        int mine = ours.Count(o => o);
        if (mine < count / 3 || count - mine < count / 3) return null;
        if (Hops(borders, home, i => ours[i]).Count(h => h >= 0) != mine || Hops(borders, capital, i => !ours[i]).Count(h => h >= 0) != count - mine)
            return null;
        return new World(seed, sites, borders, ours, home, capital);
    }

    /// Borders crossed from a region to each other one, through regions `through` lets in (-1: not reached).
    public static int[] Hops(IReadOnlyList<List<int>> borders, int from, Func<int, bool> through)
    {
        var hops = Enumerable.Repeat(-1, borders.Count).ToArray();
        var queue = new Queue<int>();
        hops[from] = 0; queue.Enqueue(from);
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int next in borders[at])
                if (hops[next] < 0 && through(next)) { hops[next] = hops[at] + 1; queue.Enqueue(next); }
        }
        return hops;
    }

    /// Each pixel's land: 0 sea, 1 the continent (the land joined to the middle), 2 an island.
    static byte[] Land(int seed)
    {
        var land = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                float u = (x + 0.5f) / Width, v = (y + 0.5f) / Height, dx = (u - 0.5f) / 0.4f, dy = (v - 0.5f) / 0.38f;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                if (r < 1.15f && r + (Fbm(seed, u * 7, v * 5) - 0.47f) * 0.8f < 1) land[y * Width + x] = 2;
            }
        var stack = new Stack<int>();
        stack.Push(Height / 2 * Width + Width / 2); // the middle is always land
        while (stack.Count > 0)
        {
            int p = stack.Pop();
            if (land[p] != 2) continue;
            land[p] = 1;
            int x = p % Width;
            if (x > 0) stack.Push(p - 1);
            if (x < Width - 1) stack.Push(p + 1);
            if (p >= Width) stack.Push(p - Width);
            if (p < land.Length - Width) stack.Push(p + Width);
        }
        return land;
    }

    /// Each pixel's region (its nearest place, with wavy borders), or Sea or Island.
    public static byte[] Regions(int seed, IReadOnlyList<(float X, float Y)> sites, byte[]? land = null)
    {
        land ??= Land(seed);
        float wave = MathF.Sqrt(Width * Height * 0.45f / sites.Count) * 0.6f;
        var regions = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int p = y * Width + x;
                if (land[p] != 1) { regions[p] = land[p] == 0 ? Sea : Island; continue; }
                float u = (float)x / Width * 9, v = (float)y / Height * 9;
                float wx = x + (Fbm(seed + 101, u, v) - 0.47f) * wave, wy = y + (Fbm(seed + 202, u, v) - 0.47f) * wave, nearest = float.MaxValue;
                for (int i = 0; i < sites.Count; i++)
                {
                    float d = Sq(sites[i].X * Width - wx) + Sq(sites[i].Y * Height - wy);
                    if (d < nearest) { nearest = d; regions[p] = (byte)i; }
                }
            }
        return regions;
    }

    /// Regions border each other where they touch along a few pixels (a corner isn't a border).
    static List<int>[] Borders(byte[] regions, int count)
    {
        var shared = new int[count * count];
        for (int p = 0; p < regions.Length; p++)
        {
            int a = regions[p];
            if (a >= count) continue;
            if (p % Width < Width - 1 && regions[p + 1] is var b && b < count && b != a) { shared[a * count + b]++; shared[b * count + a]++; }
            if (p < regions.Length - Width && regions[p + Width] is var c && c < count && c != a) { shared[a * count + c]++; shared[c * count + a]++; }
        }
        return Enumerable.Range(0, count).Select(a => Enumerable.Range(0, count).Where(b => shared[a * count + b] >= 4).ToList()).ToArray();
    }

    /// The picture as RGBA bytes, bottom row first as textures are: sea with a faint grid, each region in its side's
    /// colour with darker borders, the front between the sides in amber, the picked region lighter and an attacked one
    /// striped red.
    public static byte[] Picture(int seed, byte[] regions, IReadOnlyList<bool> ours, (byte R, byte G, byte B) us, (byte R, byte G, byte B) them,
        int picked, int attacked)
    {
        var rgba = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int p = y * Width + x, r = regions[p];
                float red, green, blue;
                if (r == Sea)
                {
                    (red, green, blue) = x % 48 == 0 || y % 48 == 0 ? (26f, 40f, 58f) : (17f, 28f, 43f);
                }
                else
                {
                    float shade = 0.8f + 0.4f * Fbm(seed + 303, x / 24f, y / 24f);
                    var side = r == Island ? ((byte)70, (byte)72, (byte)64) : ours[r] ? us : them;
                    (red, green, blue) = (side.Item1 * 0.55f + 30, side.Item2 * 0.55f + 30, side.Item3 * 0.55f + 26);
                    if (r == picked) (red, green, blue) = (red * 1.3f + 30, green * 1.3f + 30, blue * 1.3f + 30);
                    if (r == attacked && (x + y) % 12 < 4) (red, green, blue) = (200, 50, 45);
                    (red, green, blue) = (red * shade, green * shade, blue * shade);
                    int right = x < Width - 1 ? regions[p + 1] : Sea, down = y < Height - 1 ? regions[p + Width] : Sea;
                    int left = x > 0 ? regions[p - 1] : Sea, up = y > 0 ? regions[p - Width] : Sea;
                    bool Front(int o) => r < Island && o < Island && ours[o] != ours[r];
                    if (Front(right) || Front(down) || Front(left) || Front(up)) (red, green, blue) = (245, 175, 55);
                    else if (right >= Island && right != r || down >= Island && down != r) (red, green, blue) = (205, 200, 185);
                    else if (right != r || down != r) (red, green, blue) = (red * 0.5f, green * 0.5f, blue * 0.5f);
                }
                int o4 = ((Height - 1 - y) * Width + x) * 4;
                rgba[o4] = (byte)Math.Clamp(red, 0, 255); rgba[o4 + 1] = (byte)Math.Clamp(green, 0, 255); rgba[o4 + 2] = (byte)Math.Clamp(blue, 0, 255);
                rgba[o4 + 3] = 255;
            }
        return rgba;
    }

    static readonly string[] Heads = { "Al", "Bran", "Kor", "Vel", "Ost", "Mar", "Tal", "Hel", "Dor", "Sar", "Lin", "Gra", "Wes", "Nor", "Ru", "Ka",
        "Ber", "Fal", "Ves", "Tor", "Mo", "Za", "Er", "Lu", "Pra", "Si" };
    static readonly string[] Middles = { "", "", "", "ven", "dra", "li", "ter", "na", "ro" };
    static readonly string[] Tails = { "ia", "mark", "burg", "grad", "heim", "ova", "land", "stad", "ora", "en", "ica", "dal", "mere", "holm", "ford",
        "ach", "ingen", "ec", "ara", "ov" };

    /// A made-up place name.
    public static string PlaceName(Random rng) => Heads[rng.Next(Heads.Length)] + Middles[rng.Next(Middles.Length)] + Tails[rng.Next(Tails.Length)];

    static float Sq(float v) => v * v;

    static float Hash(int seed, int x, int y)
    {
        unchecked
        {
            uint h = (uint)seed ^ (uint)x * 0x27d4eb2du ^ (uint)y * 0x165667b1u;
            h ^= h >> 15; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16;
            return (h & 0xffffff) / 16777216f;
        }
    }

    static float Noise(int seed, float x, float y)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        float a = Hash(seed, x0, y0), b = Hash(seed, x0 + 1, y0), c = Hash(seed, x0, y0 + 1), d = Hash(seed, x0 + 1, y0 + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    /// Rough noise, about 0 to 1 (0.47 on average): four octaves of value noise.
    static float Fbm(int seed, float x, float y)
    {
        float sum = 0, amp = 0.5f;
        for (int o = 0; o < 4; o++, x *= 2, y *= 2, amp /= 2) sum += amp * Noise(seed + o * 1013, x, y);
        return sum;
    }
}

/// A country or a company as the player made it: a name, a flag (a company's badge) of three colours in one of the
/// patterns, and its colour (a country's on the world map). Colours are places in the palette.
public sealed class CareerBanner
{
    public string Name { get; set; } = "";
    public int Flag { get; set; }
    public int[] Colours { get; set; } = { 0, 1, 2 };
    public int MapColour { get; set; }

    public static readonly string[] FlagPatterns = { "Bands", "Stripes", "Cross", "Triangle", "Canton", "Disc" };
    public static readonly (byte R, byte G, byte B)[] Palette =
    {
        (240, 240, 234), (24, 24, 24), (200, 32, 40), (128, 22, 32), (235, 120, 30), (250, 205, 40), (42, 140, 62), (26, 82, 46),
        (110, 170, 230), (36, 82, 180), (20, 36, 92), (112, 52, 142), (122, 82, 46), (128, 128, 128), (22, 132, 132), (112, 116, 52),
    };

    public (byte R, byte G, byte B) Colour() => Palette[MapColour];

    public bool Valid => !string.IsNullOrWhiteSpace(Name) && Name.Length <= 40 && Flag >= 0 && Flag < FlagPatterns.Length
        && Colours is { Length: 3 } && Colours.All(c => c >= 0 && c < Palette.Length) && MapColour >= 0 && MapColour < Palette.Length;

    static readonly string[] Firms = { "Works", "Motor Works", "Arsenal", "Machine Works", "Ironworks", "Engineering", "Tractor Works" };

    /// A new country (or company) with a made-up name, a random flag and the given colour.
    public static CareerBanner Random(Random rng, int mapColour, bool company = false)
    {
        var colours = Enumerable.Range(0, Palette.Length).OrderBy(_ => rng.Next()).Take(3).ToArray();
        string name = CareerMap.PlaceName(rng) + (company ? " " + Firms[rng.Next(Firms.Length)] : "");
        return new CareerBanner { Name = name, Flag = rng.Next(FlagPatterns.Length), Colours = colours, MapColour = mapColour };
    }

    /// The flag's colour at a point (u across from the hoist, v down, both 0 to 1, on a 3:2 flag): one of its three.
    public int ColourAt(float u, float v)
    {
        float x = u * 1.5f, disc = (x - 0.75f) * (x - 0.75f) + (v - 0.5f) * (v - 0.5f); // x: across in heights
        int slot = Flag switch
        {
            0 => v < 1 / 3f ? 0 : v < 2 / 3f ? 1 : 2,
            1 => u < 1 / 3f ? 0 : u < 2 / 3f ? 1 : 2,
            2 => Math.Abs(x - 0.55f) < 0.065f || Math.Abs(v - 0.5f) < 0.065f ? 2 : Math.Abs(x - 0.55f) < 0.15f || Math.Abs(v - 0.5f) < 0.15f ? 1 : 0,
            3 => x < 0.7f * (1 - Math.Abs(2 * v - 1)) ? 2 : v < 0.5f ? 0 : 1,
            4 => u < 0.4f && v < 0.5f ? 2 : v < 0.5f ? 0 : 1,
            _ => disc < 0.16f * 0.16f ? 2 : disc < 0.3f * 0.3f ? 1 : 0,
        };
        return Colours[slot];
    }

    /// The flag as RGBA bytes, bottom row first as textures are.
    public byte[] FlagPicture(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var c = Palette[ColourAt((x + 0.5f) / width, (y + 0.5f) / height)];
                int o = ((height - 1 - y) * width + x) * 4;
                rgba[o] = c.R; rgba[o + 1] = c.G; rgba[o + 2] = c.B; rgba[o + 3] = 255;
            }
        return rgba;
    }
}
