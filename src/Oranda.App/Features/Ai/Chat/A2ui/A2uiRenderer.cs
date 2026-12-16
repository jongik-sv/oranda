using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Oranda.Core.Ai.A2ui;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>
/// 화면 하나의 부품 표를 앱의 컨트롤로 옮긴다. 부품마다 만드는 함수 하나가 있고, 데이터에 묶인 속성은 다시 읽는 일(<see cref="_values"/>)로 남겨
/// 데이터가 바뀔 때 값만 고친다. 목록 틀의 줄 수가 바뀐 때처럼 모양이 달라지면 다시 그려 달라고 한다.
/// 모르는 id·너무 깊은 자리는 그리지 않는다(부품 자체는 받을 때 검사했다).
/// </summary>
internal sealed partial class A2uiRenderer(ChatA2uiScreen screen, Action rebuild)
{
    /// <summary>그리는 자리.</summary>
    /// <param name="Scope">값을 읽는 범위.</param>
    /// <param name="Depth">뿌리부터의 깊이.</param>
    /// <param name="InButton">단추 안이다: 누름을 가로채는 글 선택·링크를 두지 않는다.</param>
    private readonly record struct Place(A2uiScope Scope, int Depth, bool InButton = false)
    {
        public Place Deeper() => this with { Depth = Depth + 1 };
    }

    private readonly List<Action> _values = [];
    private readonly List<Action> _buttons = [];
    private int _count;
    private bool _applying;

    /// <summary>화면을 그린다.</summary>
    public Control Build()
    {
        if (screen.Surface.Root is not { } root)
        {
            return Muted(A2uiText.Empty);
        }

        // 그리면서 입력의 처음 값을 데이터 모델에 넣는다(Seed): 다 그린 뒤 한 번에 읽는다.
        _applying = true;
        Control content;
        try
        {
            content = Render(root.Id, new Place(new A2uiScope(screen.Surface), 0)) ?? Muted(A2uiText.Empty);
        }
        finally
        {
            _applying = false;
        }

        RefreshValues();
        return content;
    }

    /// <summary>데이터가 바뀌었다: 묶인 값을 다시 읽는다.</summary>
    public void RefreshValues()
    {
        if (_applying)
        {
            return;
        }

        _applying = true;
        try
        {
            foreach (var refresh in _values)
            {
                refresh();
            }
        }
        finally
        {
            _applying = false;
        }

        RefreshButtons();
    }

    /// <summary>단추를 누를 수 있는지 다시 정한다(답하는 중인가, 검사에 걸렸는가).</summary>
    public void RefreshButtons()
    {
        foreach (var refresh in _buttons)
        {
            refresh();
        }
    }

    private Control? Render(string? id, Place at)
    {
        if (id is null || screen.Surface.Find(id) is not { } component || at.Depth > A2uiLimits.Depth)
        {
            return null;
        }

        if (++_count >= A2uiLimits.RenderedComponents)
        {
            return _count == A2uiLimits.RenderedComponents ? Muted(A2uiText.CutOff) : null;
        }

        var control = component.Type switch
        {
            "Text" => Text(component, at),
            "Row" => Row(component, at),
            "Column" => Column(component, at),
            "List" => List(component, at),
            "Card" => Card(component, at),
            "Tabs" => Tabs(component, at),
            "Modal" => Modal(component, at),
            "Divider" => Divider(component),
            "Icon" => Icon(component, at),
            "Image" => Image(component, at),
            "Video" => Link(component, at, A2uiText.Video),
            "AudioPlayer" => Link(component, at, A2uiText.Audio),
            "Button" => Button(component, at),
            "TextField" => TextField(component, at),
            "CheckBox" => CheckBox(component, at),
            "ChoicePicker" => ChoicePicker(component, at),
            "Slider" => Slider(component, at),
            "DateTimeInput" => DateTimeInput(component, at),
            _ => null,
        };
        if (control is null)
        {
            return null;
        }

        control.Name ??= component.Id;
        control.SetValue(A2uiRowPanel.WeightProperty, component["weight"].AsNumber() is > 0 and var weight ? weight : A2uiCatalog.IsInput(component.Type) && component.Type != "CheckBox" ? 1 : 0);
        control.SetValue(A2uiRowPanel.FlexibleProperty, component.Type is not ("Icon" or "Image" or "Button" or "DateTimeInput"));
        return control;
    }

    /// <summary>묶인 값을 지금 한 번, 그리고 데이터가 바뀔 때마다 읽어 넣는다.</summary>
    private void Bind(Action refresh) => _values.Add(refresh);

    /// <summary>읽기 전용으로 보일 글: 이 대화의 사전이 낸 자리표시만 원래 값으로 되돌린다. 입력 칸에는 쓰지 않는다(되돌린 값이 다시 AI 에게 나간다).</summary>
    private string Shown(A2uiScope scope, JsonNode? value)
    {
        var text = scope.Text(value);
        return screen.Vault?.RestoreForDisplay(text) ?? text;
    }

    private static string Key(A2uiComponent component, Place at) => component.Id + "@" + at.Scope.Path;

    private Control Text(A2uiComponent c, Place at)
    {
        var caption = c["variant"].AsText() == "caption";
        if (at.InButton)
        {
            var plain = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Bind(() => plain.Text = Plain(Shown(at.Scope, c["text"])));
            return plain;
        }

        var view = new MarkdownView { SqlActions = screen.SqlActions };
        if (caption)
        {
            view.Bind(TextElementFontSize, view.GetResourceObservable("OrandaFontSizeSmall"));
            view.Opacity = 0.72;
        }

        Bind(() => view.Markdown = Shown(at.Scope, c["text"]));
        return view;
    }

    private static readonly AttachedProperty<double> TextElementFontSize = Avalonia.Controls.Documents.TextElement.FontSizeProperty;

    /// <summary>단추 글에서 Markdown 표시를 뗀다(굵게 쓴 단추 이름의 별표가 보이지 않게).</summary>
    private static string Plain(string markdown)
    {
        var blocks = MarkdownParser.Parse(markdown);
        return blocks.All(b => b is MarkdownParagraph or MarkdownHeading)
            ? string.Join('\n', blocks.Select(b => string.Concat((b is MarkdownHeading h ? h.Spans : ((MarkdownParagraph)b).Spans).Select(s => s.Text))))
            : markdown;
    }

    private A2uiRowPanel Row(A2uiComponent c, Place at)
    {
        var children = Children(c, at).ToList();
        var types = ChildTypes(c);
        var align = c["align"].AsText() is "start" or "center" or "end" or "stretch"
            ? c["align"].AsText()!
            : types.Any(t => t is "Card" or "Column") ? "stretch"
            : types.Any(t => A2uiCatalog.IsInput(t) && t != "CheckBox") ? "end" // 이름이 위에 붙는 입력 칸 옆의 단추는 칸과 나란히
            : "center";
        var row = new A2uiRowPanel { Justify = c["justify"].AsText() ?? "start", Align = align };
        row.Children.AddRange(children);
        return row;
    }

    private List<string> ChildTypes(A2uiComponent c)
    {
        IEnumerable<string?> ids = c["children"] is JsonArray list ? list.Select(i => i.AsText()) : [(c["children"] as JsonObject)?["componentId"].AsText()];
        return [.. ids.Select(id => id is null ? null : screen.Surface.Find(id)?.Type).OfType<string>()];
    }

    private StackPanel Column(A2uiComponent c, Place at)
    {
        var column = new StackPanel { Spacing = 8 };
        foreach (var child in Children(c, at))
        {
            switch (c["align"].AsText())
            {
                case "start":
                    child.HorizontalAlignment = HorizontalAlignment.Left;
                    break;
                case "center":
                    child.HorizontalAlignment = HorizontalAlignment.Center;
                    break;
                case "end":
                    child.HorizontalAlignment = HorizontalAlignment.Right;
                    break;
            }

            column.Children.Add(child);
        }

        return column;
    }

    private Control List(A2uiComponent c, Place at)
    {
        if (c["direction"].AsText() != "horizontal")
        {
            return Column(c, at);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(Children(c, at));
        return new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>자식들: 적힌 id 들이거나, 배열의 항목마다 되풀이한 틀.</summary>
    private IEnumerable<Control> Children(A2uiComponent c, Place at)
    {
        switch (c["children"])
        {
            case JsonArray ids:
                return [.. ids.Select(id => Render(id.AsText(), at.Deeper())).OfType<Control>()];
            case JsonObject template when template["path"].AsText() is { } path:
                var count = Count(at.Scope, path);
                Bind(() =>
                {
                    if (Count(at.Scope, path) != count)
                    {
                        rebuild();
                    }
                });
                return [.. Enumerable.Range(0, count).Select(i => Render(template["componentId"].AsText(), at.Deeper() with { Scope = at.Scope.Item(path, i) })).OfType<Control>()];
            default:
                return [];
        }
    }

    private static int Count(A2uiScope scope, string path) => scope.Read(path) is JsonArray items ? Math.Min(items.Count, A2uiLimits.ListItems) : 0;

    private Border Card(A2uiComponent c, Place at)
    {
        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), Child = Render(c["child"].AsText(), at.Deeper()),
        };
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("OrandaSeparatorBrush"));
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("OrandaCodeBackgroundBrush"));
        return card;
    }

    private StackPanel Tabs(A2uiComponent c, Place at)
    {
        var key = Key(c, at);
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var pages = new Panel();
        var tabs = ((JsonArray)c["tabs"]!).OfType<JsonObject>().ToList();
        var heads = new List<ToggleButton>();
        void Choose(int chosen)
        {
            screen.Tabs[key] = chosen;
            for (var i = 0; i < heads.Count; i++)
            {
                heads[i].IsChecked = i == chosen;
                pages.Children[i].IsVisible = i == chosen;
            }
        }

        for (var i = 0; i < tabs.Count; i++)
        {
            var index = i;
            var title = tabs[i]["title"];
            var head = new ToggleButton();
            head.Classes.Add("a2uiTab");
            Bind(() => head.Content = Shown(at.Scope, title));
            head.Click += (_, _) => Choose(index); // 고른 탭을 다시 눌러도 꺼지지 않는다
            heads.Add(head);
            strip.Children.Add(head);
            pages.Children.Add(new Decorator { Child = Render(tabs[i]["child"].AsText(), at.Deeper()) });
        }

        Choose(Math.Clamp(screen.Tabs.GetValueOrDefault(key), 0, tabs.Count - 1));
        var top = new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        return new StackPanel { Spacing = 8, Children = { new StackPanel { Children = { top, Divider() } }, pages } };
    }

    /// <summary>
    /// 상자(Modal): 누르는 부품 바로 아래에 펴고 접는다. 창을 띄우면 앱의 확인 창처럼 보이고, 대화 창은 좁아 겹쳐 띄울 자리도 없다.
    /// 누르는 부품이 단추면 그 단추의 동작은 보내지 않고 펴기만 한다.
    /// </summary>
    private StackPanel Modal(A2uiComponent c, Place at)
    {
        var key = Key(c, at);
        var close = new Button { Content = A2uiText.L(A2uiText.CloseModal), HorizontalAlignment = HorizontalAlignment.Right };
        var content = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), IsVisible = screen.Opened.Contains(key),
            Child = new StackPanel { Spacing = 8 },
        };
        content.Bind(Border.BorderBrushProperty, content.GetResourceObservable("OrandaButtonAccentBrush"));
        if (Render(c["content"].AsText(), at.Deeper()) is { } inner)
        {
            ((StackPanel)content.Child!).Children.Add(inner);
        }

        ((StackPanel)content.Child!).Children.Add(close);
        void Open(bool open)
        {
            content.IsVisible = open;
            _ = open ? screen.Opened.Add(key) : screen.Opened.Remove(key);
        }

        close.Click += (_, _) => Open(false);
        var id = c["trigger"].AsText();
        Control trigger;
        if (id is not null && screen.Surface.Find(id) is { Type: "Button" } button)
        {
            var opener = Pressable(button, at.Deeper());
            opener.Name = button.Id;
            opener.Click += (_, _) => Open(!content.IsVisible);
            trigger = opener;
        }
        else
        {
            var opener = new Button { Content = Render(id, at.Deeper() with { InButton = true }) };
            opener.Click += (_, _) => Open(!content.IsVisible);
            trigger = opener;
        }

        return new StackPanel { Spacing = 8, Children = { trigger, content } };
    }

    private static Border Divider(A2uiComponent? c = null)
    {
        var line = c?["axis"].AsText() == "vertical"
            ? new Border { Width = 1, MinHeight = 16, VerticalAlignment = VerticalAlignment.Stretch }
            : new Border { Height = 1, MinWidth = 16 };
        line.Bind(Border.BackgroundProperty, line.GetResourceObservable("OrandaSeparatorBrush"));
        return line;
    }

    private ContentControl Icon(A2uiComponent c, Place at)
    {
        var holder = new ContentControl { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        var value = c["name"];
        string? drawn = null;
        Bind(() =>
        {
            var path = value is JsonObject o && o["svgPath"] is { } svg ? at.Scope.Text(svg) : null;
            var name = path ?? at.Scope.Text(value);
            if (name != drawn)
            {
                drawn = name;
                holder.Content = path is null ? A2uiIcons.Create(name) : A2uiIcons.FromPath(path);
            }
        });
        return holder;
    }

    private ContentControl Image(A2uiComponent c, Place at)
    {
        const string DataScheme = "data:";
        var holder = new ContentControl { HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left };
        var (width, height) = c["variant"].AsText() switch
        {
            "icon" => (24.0, 24.0),
            "avatar" => (36.0, 36.0),
            "smallFeature" => (120.0, 120.0),
            "largeFeature" => (420.0, 420.0),
            "header" => (double.PositiveInfinity, 220.0),
            _ => (260.0, 260.0),
        };
        var stretch = c["fit"].AsText() switch { "cover" => Stretch.UniformToFill, "none" => Stretch.None, _ => Stretch.Uniform };
        string? drawn = null;
        Bind(() =>
        {
            var url = at.Scope.Text(c["url"]);
            var description = Shown(at.Scope, c["description"]);
            if (url != drawn)
            {
                drawn = url;
                holder.Content = !url.StartsWith(DataScheme, StringComparison.OrdinalIgnoreCase)
                    ? LinkButton(url, A2uiText.L(A2uiText.Image))
                    : Decode(url) is { } bitmap
                        ? new Avalonia.Controls.Image { Source = bitmap, MaxWidth = width, MaxHeight = height, Stretch = stretch, StretchDirection = StretchDirection.DownOnly }
                        : Muted(A2uiText.BadImage);
            }

            if (description.Length > 0)
            {
                AutomationProperties.SetName(holder, description);
                ToolTip.SetTip(holder, description);
            }
        });
        return holder;
    }

    /// <summary>글에 든 그림만 푼다. 크기·픽셀 한도와 형식 검사는 대화에 붙이는 이미지와 같다(<see cref="AiImageNormalizer"/>).</summary>
    private static Bitmap? Decode(string url)
    {
        var comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0 || !url.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return AiImageNormalizer.Normalize(Convert.FromBase64String(url[(comma + 1)..].Trim())) is { Image.Attachment.Data: { } data }
                ? new Bitmap(new MemoryStream([.. data], writable: false))
                : null;
        }
#pragma warning disable CA1031 // AI 가 쓴 그림 글이 어떻게 깨졌든 그 자리만 「읽지 못했습니다」 로 둔다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private ContentControl Link(A2uiComponent c, Place at, string fallback)
    {
        var holder = new ContentControl();
        string? drawn = null;
        Bind(() =>
        {
            var url = at.Scope.Text(c["url"]);
            var description = Shown(at.Scope, c["description"]);
            if (url + "\n" + description != drawn)
            {
                drawn = url + "\n" + description;
                holder.Content = LinkButton(url, description.Length > 0 ? description : A2uiText.L(fallback));
            }
        });
        return holder;
    }

    /// <summary>주소를 브라우저로 여는 단추. 어디로 가는지 눌러 보기 전에 알 수 있게 도움말에 주소를 적는다.</summary>
    private Button LinkButton(string url, string text)
    {
        var button = new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, HorizontalAlignment = HorizontalAlignment.Left };
        button.Classes.AddRange(["toolbar", "toolbar-text"]);
        button.Bind(TemplatedControl.ForegroundProperty, button.GetResourceObservable("OrandaIconBlueBrush"));
        ToolTip.SetTip(button, A2uiText.F(A2uiText.LinkTip, url));
        button.Click += (_, _) => OpenLink(button, url);
        return button;
    }

    private void OpenLink(Button button, string url)
    {
        if (!screen.Host.OpenUrl(url))
        {
            ToolTip.SetTip(button, A2uiText.F(A2uiText.LinkRefused, url));
            ToolTip.SetIsOpen(button, true);
        }
    }

    /// <summary>모양만 있는 단추(누르면 할 일은 부르는 쪽이 건다).</summary>
    private Button Pressable(A2uiComponent c, Place at)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 28,
            Content = Render(c["child"].AsText(), at.Deeper() with { InButton = true }),
        };
        switch (c["variant"].AsText())
        {
            case "primary":
                button.Classes.Add("accent");
                break;
            case "borderless":
                button.Classes.AddRange(["toolbar", "toolbar-text"]);
                button.Bind(TemplatedControl.ForegroundProperty, button.GetResourceObservable("OrandaIconBlueBrush"));
                break;
        }

        Bind(() => AutomationProperties.SetName(button, Label(c, at.Scope)));
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    /// <summary>단추 안 글(자리표시를 되돌리지 않은). 아이콘만 있으면 빈 글.</summary>
    private string Label(A2uiComponent c, A2uiScope scope, int depth = 0)
    {
        if (depth > A2uiLimits.Depth || c["child"].AsText() is not { } id || screen.Surface.Find(id) is not { } child)
        {
            return string.Empty;
        }

        return child.Type switch
        {
            "Text" => Plain(scope.Text(child["text"])),
            "Row" or "Column" when child["children"] is JsonArray ids =>
                string.Join(' ', ids.Select(i => i.AsText() is { } key ? screen.Surface.Find(key) : null).Where(t => t?.Type == "Text").Select(t => Plain(scope.Text(t!["text"])))),
            "Card" => Label(child, scope, depth + 1),
            _ => string.Empty,
        };
    }

    private Button Button(A2uiComponent c, Place at)
    {
        var button = Pressable(c, at);
        var call = (c["action"] as JsonObject)?["functionCall"] as JsonObject;
        string Url() => at.Scope.Text((call?["args"] as JsonObject)?["url"]);
        _buttons.Add(() =>
        {
            var failure = at.Scope.FailedChecks(c).FirstOrDefault(f => f.IsError);
            button.IsEnabled = failure is null && (call is not null || screen.Host.CanSend);
            ToolTip.SetTip(button, failure is not null ? A2uiText.Check(failure)
                : call is not null ? A2uiText.F(A2uiText.LinkTip, Url())
                : A2uiText.L(screen.Host.CanSend ? A2uiText.SendTip : A2uiText.BusyTip));
        });
        button.Click += (_, _) =>
        {
            if (call is not null)
            {
                OpenLink(button, Url());
            }
            else if (screen.Host.CanSend && A2uiOutbound.Action(c, at.Scope, Label(c, at.Scope), TimeProvider.System.GetUtcNow()) is { } message)
            {
                screen.Host.Send(message);
            }
        };
        return button;
    }

    private static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = A2uiText.L(text), TextWrapping = TextWrapping.Wrap, Opacity = 0.72 };
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("OrandaFontSizeSmall"));
        return block;
    }
}
