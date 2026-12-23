using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ThixInstall.Core.Infrastructure;

namespace ThixInstall;

/// <summary>
/// The icons of catalog apps: loaded once from the cloud (<c>/api/v1/packages/{id}/icon</c>) and kept in the app's data
/// folder; an app without one (or an SVG, which Avalonia does not draw from a stream) gets a coloured letter.
/// </summary>
internal static class PackageIcons
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Loading = new();
    private static readonly ConditionalWeakTable<Bitmap, TileInfo> Tiles = [];

    /// <summary>Dark enough for white letters in light and dark mode (4.5:1 or more).</summary>
    private static readonly Color[] Palette =
    [
        Color.Parse("#0F7B6C"), Color.Parse("#2563EB"), Color.Parse("#7C3AED"), Color.Parse("#C2410C"),
        Color.Parse("#BE185D"), Color.Parse("#15803D"), Color.Parse("#475569"), Color.Parse("#B45309"),
        Color.Parse("#0369A1"), Color.Parse("#9333EA"),
    ];

    /// <summary>
    /// How the pictures stand on their stage: the same apps as in the cloud's IconLibrary (FullTiles, WideSymbols), so an app looks
    /// the same on the start page and here. A tile of its own fills the stage, a wide or thin sign needs less room around it.
    /// </summary>
    private static readonly HashSet<string> FullTiles = new(StringComparer.Ordinal) { AgentKey, "vivaldi", "bitwarden", "rectangle", "thixfred", "thixclip", "thixnote" };

    private static readonly HashSet<string> WideSymbols = new(StringComparer.Ordinal)
    {
        "7zip", "sumatrapdf", "docker", "nextcloud", "notepadplusplus", "gimp", "acrobat-reader",
    };

    /// <summary>The key of ThixInstall itself, the last step of a bundle.</summary>
    public const string AgentKey = "thixinstall";

    static PackageIcons()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixInstall/{AppInfo.BuildNumber}");
    }

    public static IBrush LetterBrush(string key)
    {
        var hash = 0;
        foreach (var character in key)
        {
            hash = unchecked(hash * 31 + character);
        }

        return new SolidColorBrush(Palette[(int)((uint)hash % Palette.Length)]);
    }

    public static string Letter(string name) =>
        name.FirstOrDefault(char.IsLetterOrDigit) is var first and not '\0' ? char.ToUpperInvariant(first).ToString() : "?";

    /// <summary>The room around the picture of an app, as a part of the stage (start.css of the cloud: 62 or 74 percent for the picture).</summary>
    public static double MarginOf(string key) => WideSymbols.Contains(key) ? 0.13 : 0.19;

    /// <summary>The tile in the picture of an app whose icon is one; null for every other app: its picture stands on the white stage.</summary>
    public static IconTile? TileOf(string key, Bitmap picture) => FullTiles.Contains(key) ? TileOf(picture) : null;

    /// <summary>
    /// The tile in a picture, often with an empty margin around it (Vivaldi, Bitwarden, the Thix apps). Null for a sign on a transparent ground: a round one has empty corners, an outline
    /// (LibreOffice) is empty behind its line.
    /// </summary>
    public static IconTile? TileOf(Bitmap picture) => Tiles.GetValue(picture, static bitmap => new TileInfo(FindTile(bitmap))).Tile;

    private static IconTile? FindTile(Bitmap picture)
    {
        var (width, height) = (picture.PixelSize.Width, picture.PixelSize.Height);
        if (width < 16 || height < 16 || picture.Format is not { } format || (format != PixelFormat.Bgra8888 && format != PixelFormat.Rgba8888))
        {
            return null;
        }

        var pixels = new byte[width * height * 4];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            picture.CopyPixels(new PixelRect(0, 0, width, height), pinned.AddrOfPinnedObject(), pixels.Length, width * 4);
        }
        finally
        {
            pinned.Free();
        }

        var isOpaque = picture.AlphaFormat == AlphaFormat.Opaque;
        byte Alpha(int x, int y) => isOpaque ? (byte)255 : pixels[(y * width + x) * 4 + 3];

        var (left, top, right, bottom) = (width, height, -1, -1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (Alpha(x, y) >= 128)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        var box = new PixelRect(left, top, right - left + 1, bottom - top + 1);
        if (box.Width < width * 0.75 || box.Height < height * 0.75 || Math.Abs(box.Width - box.Height) > width / 16)
        {
            return null;
        }

        // a square a tenth of the way in: inside a tile with round corners, but its corners are outside a circle
        double[] along = [0.1, 0.26, 0.42, 0.58, 0.74, 0.9];
        (int X, int Y) At(double x, double y) => (box.X + (int)(x * (box.Width - 1)), box.Y + (int)(y * (box.Height - 1)));
        var ring = along.SelectMany(part => new[] { At(part, 0.1), At(part, 0.9), At(0.1, part), At(0.9, part) });
        if (ring.Any(point => Alpha(point.X, point.Y) < 250))
        {
            return null;
        }

        var corner = At(0.1, 0.1);
        var offset = (corner.Y * width + corner.X) * 4;
        var color = format == PixelFormat.Bgra8888
            ? Color.FromRgb(pixels[offset + 2], pixels[offset + 1], pixels[offset])
            : Color.FromRgb(pixels[offset], pixels[offset + 1], pixels[offset + 2]);
        return new IconTile(color, box);
    }

    private sealed record TileInfo(IconTile? Tile);

    /// <summary>The icon of a package, or null (no cloud, no icon, not decodable).</summary>
    public static Task<Bitmap?> LoadAsync(string? serverUrl, long packageId)
    {
        if (string.IsNullOrEmpty(serverUrl))
        {
            return Task.FromResult<Bitmap?>(null);
        }

        var key = $"{serverUrl}|{packageId}";
        return Loading.GetOrAdd(key, _ => Task.Run(() => FetchAsync(serverUrl, packageId)));
    }

    private static async Task<Bitmap?> FetchAsync(string serverUrl, long packageId)
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "icons");
        var file = Path.Combine(folder, $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(serverUrl)))[..12]}-{packageId}");
        try
        {
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(7))
            {
                using var response = await Http.GetAsync($"{serverUrl.TrimEnd('/')}{Shared.ApiContract.PackageIcon(packageId)}");
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                var type = response.Content.Headers.ContentType?.MediaType ?? "";
                if (type.Contains("svg", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(file, await response.Content.ReadAsByteArrayAsync());
            }

            await using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, 192, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException or ArgumentException or InvalidOperationException
                                              or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
        catch (Exception exception) when (exception.GetType().Name.Contains("Decoding", StringComparison.Ordinal))
        {
            return null;
        }
    }
}

/// <summary>A picture that is a tile: its colour (for the corners) and where it lies in the picture.</summary>
internal sealed record IconTile(Color Color, PixelRect Box);
