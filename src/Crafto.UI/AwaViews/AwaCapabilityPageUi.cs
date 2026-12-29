using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.Threading;
using AwAUI.UI;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;

namespace Crafto.UI.AwaViews;

internal static class AwaCapabilityPageUi
{
    internal const string Muted = "var(--arc-text-muted)";
    internal const string Secondary = "var(--arc-text-secondary)";
    internal const string Mono = "font-family: monospace;";
    internal const string Fill = "flex: 1; min-width: 0;";

    internal const string Styles = """
        .capability-tile:hover {
            background: var(--arc-surface-muted);
            border-color: var(--arc-border-strong);
        }
        .capability-tab[aria-pressed=true] {
            background: var(--arc-surface);
            border-color: var(--arc-border);
            color: var(--arc-foreground);
            font-weight: 500;
        }
        .capability-preview {
            width: 760px;
            max-width: calc(100vw - 40px);
            max-height: min(680px, calc(100vh - 40px));
            padding: 18px 22px 16px;
            display: flex;
            flex-direction: column;
            gap: 10px;
        }
        """;

    internal static Div Page(Node header, Node body, Node? dialog = null) => new()
    {
        Style = "display: flex; flex-direction: column; flex: 1; width: 100%; height: 100%; min-height: 0; min-width: 0;",
        Children =
        [
            header,
            new Div
            {
                Style = "flex: 1; min-height: 0; overflow-y: auto; overflow-x: hidden;",
                Children = [new Div
                {
                    Style = "padding: 16px clamp(16px, 10%, 96px) 24px;",
                    Children = [body],
                }],
            },
            dialog,
        ],
    };

    internal static Div Header(string title, string subtitle, ICommand back, string hint, bool hasReturnTarget,
        params Node[] actions) => new()
    {
        Style = "display: flex; flex-shrink: 0; align-items: center; gap: 8px; padding: 10px 20px 10px 18px; " +
                "border-bottom: 1px solid var(--arc-border);",
        Children =
        [
            IconAction(hint, ArcIcons.ChevronLeft, back, size: 16),
            new Div
            {
                Style = "display: flex; flex-direction: column; align-items: flex-start; gap: 1px; " + Fill,
                Children =
                [
                    Txt(title, "font-size: 14px; font-weight: 500;"),
                    Caption(subtitle, "font-size: 10.5px;"),
                    hasReturnTarget
                        ? ActionButton(hint + " · 改完回来接着看", back, ButtonVariant.Ghost, hint, ArcIcons.ChevronLeft)
                        : null,
                ],
            },
            Row(6, actions),
        ],
    };

    internal static Div Row(int gap, params Node?[] children) => new()
    {
        Style = $"display: flex; align-items: center; gap: {gap}px; min-width: 0;",
        Children = [.. children],
    };

    internal static Div Column(int gap, params Node?[] children) => new()
    {
        Style = $"display: flex; flex-direction: column; gap: {gap}px; min-width: 0;",
        Children = [.. children],
    };

    internal static Div Grid(int columns, IEnumerable<Node> cards) => new()
    {
        Style = $"display: grid; grid-template-columns: repeat({columns}, minmax(0, 1fr)); gap: 12px;",
        Children = [.. cards],
    };

    internal static Div Tabs(params Node[] tabs) => new()
    {
        Style = "display: flex; align-self: flex-start; gap: 2px; padding: 3px; " +
                "background: var(--arc-surface-muted); border: 1px solid var(--arc-border); border-radius: 14px;",
        Children = [.. tabs],
    };

    internal static Node Tab(string text, bool active, string hint, ICommand command, int? count = null) =>
        Tip(hint, new ArcButton
        {
            Class = "capability-tab",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            OnClick = _ => Execute(command),
            Rest = new() { ["aria-pressed"] = active ? "true" : "false", ["aria-label"] = text, ["style"] = "height: 30px; min-height: 30px; padding: 0 14px;" },
            Children =
            [
                Txt(text, "font-size: 12.5px;"),
                count is { } value ? Caption(value.ToString(), $"color: {Secondary};") : null,
            ],
        });

    internal static Div Tile(params Node?[] content)
    {
        var tile = Column(8, content);
        tile.Class = "capability-tile";
        tile.Style = "display: flex; flex-direction: column; gap: 8px; min-width: 0; padding: 12px 13px; " +
                     "border: 1px solid var(--arc-border); border-radius: 12px; background: var(--arc-surface);";
        return tile;
    }

    internal static Div Notice(string? message, bool? error = null, Node? action = null)
    {
        var (background, foreground) = error switch
        {
            true => ("var(--arc-danger-subtle)", "var(--arc-danger)"),
            false => ("var(--arc-success-subtle)", "var(--arc-success)"),
            null => ("var(--arc-surface-muted)", "var(--arc-foreground)"),
        };
        return new Div
        {
            Style = $"display: flex; align-items: center; gap: 10px; background: {background}; border-radius: 8px; padding: 8px 12px;",
            Children = [Txt(message, $"{Fill} font-size: 11.5px; line-height: 17px; color: {foreground}; overflow-wrap: anywhere;"), action],
        };
    }

    internal static Div Confirmation(string message, bool warning, string? detail, params Node[] actions) => new()
    {
        Style = "display: flex; flex-direction: column; gap: 7px; border-radius: 9px; padding: 7px 9px; " +
                (warning ? "background: var(--arc-warning-subtle);" : "background: var(--arc-danger-subtle);"),
        Children =
        [
            Txt(message, $"font-size: 11px; line-height: 16px; color: var(--arc-{(warning ? "warning" : "danger")});"),
            detail is null ? null : Caption(detail),
            new Div { Style = "display: flex; justify-content: flex-end; gap: 8px;", Children = [.. actions] },
        ],
    };

    internal static Text Txt(string? text, string style = "") => new(text ?? string.Empty) { Style = style };
    internal static Text Caption(string? text, string style = "") => Txt(text,
        $"font-size: 10.5px; line-height: 16px; color: {Muted}; {style}");
    internal static Text Clipped(string? text, string style = "") => Txt(text,
        $"{Fill} overflow: hidden; white-space: nowrap; text-overflow: ellipsis; {style}");
    internal static Text Title(string? title) => Clipped(title, "font-size: 13px; font-weight: 500;");
    internal static Text Subheading(string? title) => Txt(title, "font-size: 12.5px; font-weight: 500;");
    internal static Text Description(string? text, int lines = 2, string style = "") => Caption(text,
        $"font-size: 11.5px; overflow: hidden; overflow-wrap: anywhere; line-clamp: {lines}; {style}");

    internal static Node Tag(string text, string style = "") => new Div
    {
        Style = $"min-width: 0; flex-shrink: 0; padding: 1px 5px; border-radius: 5px; background: var(--arc-surface-muted); {style}",
        Children = [Clipped(text, $"font-size: 9px; color: {Muted};")],
    };

    internal static Svg Icon(SvgDocument icon, int size, string color = "currentColor") => new(icon)
    {
        Width = size,
        Height = size,
        Style = $"flex-shrink: 0; color: {color};",
        Attributes = { ["aria-hidden"] = "true" },
    };

    internal static Div TileIcon(SvgDocument icon, bool skill = false, int size = 34) => new()
    {
        Style = $"display: flex; flex-shrink: 0; justify-content: center; align-items: center; height: {size}px; width: {size}px; " +
                "border-radius: 10px; " + (skill ? "background: #fce9f1;" : "background: var(--arc-surface-muted);"),
        Children = [Icon(icon, size / 2, skill ? "#c2417b" : Secondary)],
    };

    internal static Node Tip(string? hint, Node child) => string.IsNullOrWhiteSpace(hint) ? child : new Tooltip
    {
        Content = hint,
        Class = "capability-tip",
        Rest = new() { ["style"] = "min-width: 0; max-width: 100%;" },
        Children = [child],
    };

    internal static Node IconAction(string label, SvgDocument icon, ICommand command, object? parameter = null, int size = 13) =>
        ActionButton(label, command, ButtonVariant.Ghost, label, icon, parameter: parameter, iconOnly: true, iconSize: size);

    internal static Node ActionButton(string label, ICommand command, ButtonVariant variant = ButtonVariant.Secondary,
        string? hint = null, SvgDocument? icon = null, bool enabled = true, object? parameter = null,
        bool iconOnly = false, int iconSize = 12) => MakeButton(label, () => Execute(command, parameter),
        variant, hint, icon, enabled && command.CanExecute(parameter), iconOnly, iconSize);

    internal static Node MakeButton(string label, Action action, ButtonVariant variant = ButtonVariant.Secondary,
        string? hint = null, SvgDocument? icon = null, bool enabled = true, bool iconOnly = false, int iconSize = 12) =>
        Tip(hint, new ArcButton
        {
            Variant = variant,
            Size = ControlSize.Small,
            Disabled = !enabled,
            OnClick = _ => action(),
            Rest = new()
            {
                ["aria-label"] = label,
                ["style"] = iconOnly ? (iconSize >= 16 ? "width: 30px; height: 30px; min-height: 30px; padding: 0;" : "width: 22px; height: 22px; min-height: 22px; padding: 0;")
                    : "height: 28px; min-height: 28px; white-space: nowrap; border-radius: 999px; padding: 0 10px;",
            },
            Children = [icon is null ? null : Icon(icon, iconSize), iconOnly ? null : Txt(label, "font-size: 11px;")],
        });

    internal static Node Chip(string text, bool active, ICommand command, string? hint = null) =>
        ActionButton(text, command, active ? ButtonVariant.Primary : ButtonVariant.Secondary, hint);

    internal static SearchField Search(string text, string placeholder, int width, Action<string> update,
        Action<string>? submit = null, bool enabled = true) => new()
    {
        Value = text,
        ValueChanged = update,
        OnSubmit = submit,
        Placeholder = placeholder,
        Disabled = !enabled,
        Size = ControlSize.Small,
        Rest = new() { ["style"] = $"width: {width}px; max-width: 100%;" },
    };

    internal static ArcInput Field(string? value, string placeholder, Action<string> update, string label) => new()
    {
        Value = value ?? string.Empty,
        Placeholder = placeholder,
        ValueChanged = update,
        Size = ControlSize.Small,
        Rest = new() { ["style"] = "width: 100%; min-width: 0;", ["aria-label"] = label },
    };

    internal static void Execute(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    }
}

// Keep the notification bridge tied to the mounted page rather than to a props carrier or a card rebuild.
internal sealed class AwaCapabilityPageSubscriptions(IDispatcher? dispatcher, Action invalidate) : IDisposable
{
    private readonly List<Action> _unsubscribe = [];
    private volatile bool _disposed;

    internal void Watch(INotifyPropertyChanged item)
    {
        item.PropertyChanged += PropertyChanged;
        _unsubscribe.Add(() => item.PropertyChanged -= PropertyChanged);
    }

    internal void WatchCommand(ICommand command)
    {
        command.CanExecuteChanged += CanExecuteChanged;
        _unsubscribe.Add(() => command.CanExecuteChanged -= CanExecuteChanged);
    }

    internal void WatchCollection<T>(ObservableCollection<T> items, bool watchItems = true)
    {
        var subscribed = new HashSet<INotifyPropertyChanged>(ReferenceEqualityComparer.Instance);
        void AddItems(System.Collections.IList? added)
        {
            if (added is null)
                return;
            foreach (var item in added.OfType<INotifyPropertyChanged>())
                if (subscribed.Add(item))
                    item.PropertyChanged += PropertyChanged;
        }
        void ClearItems()
        {
            foreach (var item in subscribed)
                item.PropertyChanged -= PropertyChanged;
            subscribed.Clear();
        }
        void Changed(object? sender, NotifyCollectionChangedEventArgs e) => Dispatch(() =>
        {
            if (watchItems)
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    ClearItems();
                    AddItems(items);
                }
                else if (e.Action != NotifyCollectionChangedAction.Move)
                {
                    if (e.OldItems is { } removed)
                        foreach (var item in removed.OfType<INotifyPropertyChanged>())
                            if (subscribed.Remove(item))
                                item.PropertyChanged -= PropertyChanged;
                    AddItems(e.NewItems);
                }
            }
            invalidate();
        });

        if (watchItems)
            AddItems(items);
        items.CollectionChanged += Changed;
        _unsubscribe.Add(() =>
        {
            items.CollectionChanged -= Changed;
            ClearItems();
        });
    }

    internal void Dispatch(Action callback)
    {
        if (_disposed)
            return;
        if (dispatcher is null || dispatcher.CheckAccess())
            callback();
        else
            dispatcher.Post(() => { if (!_disposed) callback(); });
    }

    private void PropertyChanged(object? sender, PropertyChangedEventArgs e) => Dispatch(invalidate);
    private void CanExecuteChanged(object? sender, EventArgs e) => Dispatch(invalidate);

    public void Dispose()
    {
        _disposed = true;
        foreach (var unsubscribe in _unsubscribe)
            unsubscribe();
        _unsubscribe.Clear();
    }
}
