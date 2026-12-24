using AwA.Arc;
using AwAUI.UI;
using AvaloniaAssistant.UI.ViewModels;
using static AvaloniaAssistant.UI.AwaViews.AwaUi;

namespace AvaloniaAssistant.UI.AwaViews;

public sealed class AwaHomePage(HomeViewModel vm, MainWindowViewModel main) : Component
{
    internal AwaComposer Composer { get; } = new(vm.Composer, main);

    protected override void OnMount()
    {
        vm.PropertyChanged += Changed;
        vm.Cards.CollectionChanged += CollectionChanged;
        vm.Categories.CollectionChanged += CollectionChanged;
        vm.QuickPrompts.CollectionChanged += CollectionChanged;
    }

    protected override void OnUnmount()
    {
        vm.PropertyChanged -= Changed;
        vm.Cards.CollectionChanged -= CollectionChanged;
        vm.Categories.CollectionChanged -= CollectionChanged;
        vm.QuickPrompts.CollectionChanged -= CollectionChanged;
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Invalidate();
    private void CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Invalidate();

    protected override Node Build()
    {
        var quick = new Div { Style = Row + "gap:6px;flex-wrap:wrap;" };
        foreach (var prompt in vm.QuickPrompts)
        {
            quick.Children.Add(Flat(prompt.Label, () => Run(vm.UseQuickPromptCommand, prompt), style: "border:1px solid #e8e8e4;border-radius:20px;font-size:12px;"));
        }

        var categories = new Div { Style = Row + "gap:4px;flex-wrap:wrap;" };
        foreach (var category in vm.Categories)
        {
            categories.Children.Add(Flat(category.Label, () => Run(vm.SelectCategoryCommand, category), style: "border-radius:16px;padding:5px 12px;font-size:12px;" + (category.IsSelected ? "background:#1d1d1b;color:white;" : "")));
        }

        var cards = new Div { Class = "crafto-suggestions" };
        foreach (var card in vm.Cards)
        {
            cards.Children.Add(new Div
            {
                Style = Row + "gap:6px;border:1px solid #e8e8e4;border-radius:12px;padding:2px 7px 2px 2px;",
                OnPointerEnter = _ => vm.PreviewCard(card),
                OnPointerLeave = _ => vm.ClearPreview(),
                Children =
                {
                    new AwAUI.UI.Button
                    {
                        Class = "crafto-flat", Style = Row + "gap:10px;flex:1 1 0;justify-content:flex-start;text-align:left;padding:11px;",
                        OnClick = _ => Run(vm.FillCardCommand, card),
                        Children =
                        {
                            new Div { Style = "flex:none;padding:8px;background:#f1f1ef;border-radius:8px;", Children = { Glyph(card.Icon, 18) } },
                            new Div { Style = Column + "gap:4px;", Children = { Text(card.Title, "font-size:13px;font-weight:600;"), Text(card.Subtitle, "font-size:12px;color:#6f6f69;white-space:normal;") } },
                        },
                    },
                    Flat("", () => Run(vm.RunCardCommand, card), ArcIcons.ArrowUpRight, "flex:none;padding:6px;", tip: "运行模板"),
                },
            });
        }

        return new Div
        {
            Style = Column + "height:100%;min-height:0;background:white;",
            OnDragOver = Composer.OnDragOver,
            OnDragLeave = Composer.OnDragLeave,
            OnDrop = Composer.OnDrop,
            Children =
            {
                new Div
                {
                    Style = Row + "justify-content:space-between;flex:none;padding:14px 26px 0;",
                    Children = { Text(vm.Greeting, "color:#6f6f69;font-size:13px;"), Flat("", () => Run(vm.OpenSettingsCommand), ArcIcons.Settings, tip: "设置") },
                },
                new Div
                {
                    Style = "flex:1 1 0;min-height:0;overflow:auto;padding:8px 28px 14px;",
                    Children =
                    {
                        new Div
                        {
                            Style = Column + "width:100%;max-width:840px;margin:auto;gap:8px;",
                            Children =
                            {
                                new Div
                                {
                                    Style = Column + "align-items:center;text-align:center;gap:7px;padding:6px 0 4px;",
                                    Children =
                                    {
                                        Brand(52),
                                        Text(vm.Headline, "font-size:32px;font-weight:700;"),
                                        Text(vm.Subtitle, "color:#6f6f69;font-size:14px;"),
                                        new Div
                                        {
                                            Style = Row + "gap:5px;flex-wrap:wrap;justify-content:center;padding-top:5px;",
                                            Children =
                                            {
                                                Mode("日常办公", "office", vm.IsOffice),
                                                Mode("代码开发", "development", vm.IsDevelopment),
                                                Mode("设计创意", "design", vm.IsDesign),
                                            },
                                        },
                                        Text(vm.ModeHint, "color:#6f6f69;font-size:12px;"),
                                    },
                                },
                                vm.ShowSetupBanner ? SetupBanner() : null,
                                Composer,
                                quick.Children.Count > 0 ? quick : null,
                                Text("或者，从这些开始", "font-size:13px;font-weight:600;margin-top:5px;"),
                                categories,
                                vm.HasCategoryHint ? Text(vm.CategoryHint, "font-size:12px;color:#6f6f69;") : null,
                                cards,
                                Text("内容由 AI 生成，请核对重要信息。", "text-align:center;color:#77776f;font-size:11px;"),
                            },
                        },
                    },
                },
            },
        };
    }

    private Node Mode(string text, string key, bool active) => Flat(text, () => Run(vm.SetModeCommand, key), style: "border:1px solid #e8e8e4;border-radius:18px;padding:5px 12px;" + (active ? "background:#1d1d1b;color:white;border-color:#1d1d1b;" : ""));

    private Node SetupBanner() => new Div
    {
        Style = Row + "gap:10px;padding:9px 12px;background:#fdf3e2;border:1px solid #efd9b8;border-radius:12px;",
        Children =
        {
            new Div { Style = "color:#a15c07;", Children = { Glyph(ArcIcons.Key) } },
            new Div
            {
                Style = Column + "flex:1 1 0;gap:3px;",
                Children = { Text("还没有配置模型服务", "font-weight:600;font-size:13px;"), Text("填入 API Key 后就能开始；密钥只保存在本机。", "color:#6f6f69;font-size:12px;") },
            },
            Action("去设置", vm.OpenSettingsCommand),
        },
    };
}
