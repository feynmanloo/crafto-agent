using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;

namespace AvaloniaAssistant.UI.Services;

internal static class UiImages
{
    public static Bitmap Resize(Bitmap source, int width, int height)
    {
        var size = new PixelSize(width, height);
        var result = new Bitmap(size, PixelFormat.Bgra8888);
        if (source.Size == size && source.Format == result.Format)
        {
            source.CopyTo(result);
            return result;
        }

        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(size, 1);
        using var context = new DrawingContext();
        context.DrawImage(source, new Rect(0, 0, width, height), ImageSampling.Linear);
        var frame = context.Finish();
        target.Render(frame, new RenderOptions(Color.Transparent));
        var row = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            target.ReadPixels(new PixelRect(0, y, width, 1), row, result.Format);
            row.CopyTo(result.GetRow(y));
        }

        return result;
    }
}
