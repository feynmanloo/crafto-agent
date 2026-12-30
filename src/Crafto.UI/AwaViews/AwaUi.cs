using System.Windows.Input;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;

namespace Crafto.UI.AwaViews;

internal static class AwaUi
{
    public const string TextColor = "#1d1d1b";
    public const string Muted = "#6f6f69";
    public const string Border = "#e8e8e4";
    public const string Paper = "#f4f4f2";
    public const string Row = "display:flex;flex-direction:row;align-items:center;min-width:0;";
    public const string Column = "display:flex;flex-direction:column;min-width:0;";
    public const string Ellipsis = "overflow:hidden;text-overflow:ellipsis;white-space:nowrap;min-width:0;";

    private static readonly Lazy<ImageSource> BrandSource = new(() =>
    {
        using var icon = typeof(AwaUi).Assembly.GetManifestResourceStream("Crafto.AppIcon.png")!;
        using var bytes = new MemoryStream();
        icon.CopyTo(bytes);
        return ImageSource.FromBytes(bytes.ToArray(), "image/png");
    });

    public static Image Brand(int size) => new()
    {
        Source = BrandSource.Value, Alt = "Crafto", Width = size, Height = size,
        Style = "flex:none;display:block;",
    };

    public static TextBlock Text(string? text, string style = "") => new(text ?? "") { Style = style };
    public static Icon Glyph(SvgDocument source, int size = 16) => new(source) { Size = $"{size}px" };

    public static ArcButton Action(string text, Action invoke, ButtonVariant variant = ButtonVariant.Secondary, bool disabled = false)
        => new() { Children = [new Text(text)], Variant = variant, Disabled = disabled, OnClick = _ => invoke() };

    public static ArcButton Action(string text, ICommand command, object? parameter = null, ButtonVariant variant = ButtonVariant.Secondary)
        => Action(text, () => { if (command.CanExecute(parameter)) command.Execute(parameter); }, variant, !command.CanExecute(parameter));

    public static AwAUI.UI.Button Flat(string label, Action invoke, SvgDocument? icon = null, string style = "", bool active = false, string? tip = null, bool disabled = false)
        => new()
        {
            Class = active ? "crafto-flat crafto-selected" : "crafto-flat",
            Style = style,
            AriaLabel = tip ?? label,
            Attributes = { ["title"] = tip ?? label },
            Disabled = disabled,
            OnClick = _ => { if (!disabled) invoke(); },
            Children = { icon is null ? null : Glyph(icon), label.Length == 0 ? null : Text(label, Ellipsis) },
        };

    public static void Run(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter)) command.Execute(parameter);
    }
}
