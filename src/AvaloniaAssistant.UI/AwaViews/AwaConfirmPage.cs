using AwA.Arc;
using AwAUI.UI;
using static AvaloniaAssistant.UI.AwaViews.AwaUi;

namespace AvaloniaAssistant.UI.AwaViews;

internal sealed class AwaConfirmPage(Window window, string title, string message, string accept, bool dangerous) : Component
{
    protected override Node Build() => new Div
    {
        Style = Column + "height:100%;justify-content:space-between;gap:16px;padding:22px;background:white;color:#1d1d1b;font:13px var(--arc-font-body);",
        OnKeyDown = key =>
        {
            if (key.Key != "Escape") return;
            key.PreventDefault();
            window.Close(false);
        },
        Children =
        {
            new Div
            {
                Style = Column + "gap:8px;",
                Children = { Text(title, "font-size:18px;font-weight:650;"), Text(message, "font-size:13px;color:#6f6f69;line-height:19px;white-space:normal;") },
            },
            new Div
            {
                Style = Row + "justify-content:flex-end;gap:8px;",
                Children = { Action("取消", () => window.Close(false)), Action(accept, () => window.Close(true), dangerous ? ButtonVariant.Danger : ButtonVariant.Primary) },
            },
        },
    };
}
