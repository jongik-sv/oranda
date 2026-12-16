using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oranda.App.Shell.Icons;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>규격의 아이콘 이름을 앱 아이콘이나 글자 기호로 바꾼다. 마땅한 것이 없으면 점 하나를 그리고 이름을 도움말로 보인다.</summary>
internal static class A2uiIcons
{
    private const double Size = 16;

    /// <summary>받는 경로 글의 길이.</summary>
    private const int MaxPath = 8_000;

    private static readonly Dictionary<string, string> Shell = new(StringComparer.Ordinal)
    {
        ["accountCircle"] = "schemaUser", ["person"] = "schemaUser", ["add"] = "add", ["check"] = "ok", ["close"] = "cancel", ["delete"] = "delete", ["download"] = "download",
        ["edit"] = "docEdit", ["error"] = "error", ["folder"] = "folder", ["help"] = "help", ["info"] = "info", ["lock"] = "lock", ["refresh"] = "refresh", ["search"] = "find",
        ["settings"] = "settings", ["star"] = "star", ["warning"] = "warn", ["play"] = "run", ["upload"] = "import", ["share"] = "export", ["event"] = "timer",
    };

    private static readonly Dictionary<string, string> Glyphs = new(StringComparer.Ordinal)
    {
        ["arrowBack"] = "←", ["arrowForward"] = "→", ["menu"] = "≡", ["moreHoriz"] = "⋯", ["moreVert"] = "⋮", ["starOff"] = "☆", ["starHalf"] = "☆", ["favorite"] = "♥", ["favoriteOff"] = "♡",
        ["stop"] = "■", ["home"] = "⌂", ["mail"] = "@", ["fastForward"] = "»", ["rewind"] = "«", ["skipNext"] = "›", ["skipPrevious"] = "‹",
    };

    public static Control Create(string name)
    {
        if (Shell.TryGetValue(name, out var key) && ShellIcons.Create(key, Size) is { } icon)
        {
            return icon;
        }

        var glyph = new TextBlock { Text = Glyphs.GetValueOrDefault(name, "•"), VerticalAlignment = VerticalAlignment.Center };
        if (name.Length > 0)
        {
            ToolTip.SetTip(glyph, name);
        }

        return glyph;
    }

    /// <summary>24×24 격자의 SVG 경로. 읽지 못하면 점 하나.</summary>
    public static Control FromPath(string data)
    {
        if (data.Length is 0 or > MaxPath)
        {
            return Create(string.Empty);
        }

        try
        {
            var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data) };
            path.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, path.GetResourceObservable("OrandaIconNeutralBrush"));
            return new Viewbox { Width = Size, Height = Size, Child = new Canvas { Width = 24, Height = 24, ClipToBounds = true, Children = { path } } };
        }
#pragma warning disable CA1031 // AI 가 쓴 경로 글이 어떻게 깨졌든 아이콘 하나만 빠진다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return Create(string.Empty);
        }
    }
}
