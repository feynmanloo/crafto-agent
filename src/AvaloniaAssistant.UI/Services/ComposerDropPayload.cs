using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;

namespace AvaloniaAssistant.UI.Services;

public readonly record struct ComposerDropPayload(IReadOnlyList<string> Paths, bool HasBitmap)
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".ico", ".avif",
    };

    private static readonly string[] ImageFormats = ["image/png", "public.png", "image/jpeg", "public.jpeg", "image/bmp", "image/tiff", "public.tiff", "image/webp"];

    public bool Accepts => Paths.Count > 0 || HasBitmap;

    public static bool IsImagePath(string path)
        => !string.IsNullOrWhiteSpace(path) && ImageExtensions.Contains(Path.GetExtension(path));

    public static ComposerDropPayload Read(DataTransfer data)
    {
        var paths = data.Files.Select(item => item.Path)
            .Concat(data.Uris.Where(uri => uri.IsFile).Select(uri => uri.LocalPath))
            .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            .Cast<string>()
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        return new(paths, ImageFormats.Any(data.Custom.ContainsKey));
    }

    public static Bitmap? TryTakeBitmap(DataTransfer data)
    {
        foreach (var format in ImageFormats)
        {
            if (!data.Custom.TryGetValue(format, out var raw))
            {
                continue;
            }

            try
            {
                return ImageDecoder.Decode(raw);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or NotSupportedException)
            {
                // Some drag sources advertise image data they can't supply; try the remaining formats.
            }
        }

        return null;
    }
}
