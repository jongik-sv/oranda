using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oranda.App.Features.MyBatisWorkspace.Save;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// DDL 비교 창(ai-chat-1221 기능 7): 왼쪽(대화 접속) ↔ 오른쪽(다른 접속) 줄 diff 를 나란히 또는 한 줄로 보인다. 모달이 아니다.
/// diff 그리기는 매퍼 저장 창의 <see cref="MapperDiffView"/> 를 그대로 쓴다. 코드로 만든다.
/// </summary>
internal sealed class DdlCompareWindow : Window
{
    private readonly MapperDiffView _diff = new();
    private readonly IReadOnlyList<MapperDiffLine> _lines;

    public DdlCompareWindow(DdlSide left, DdlSide right, IReadOnlyList<MapperDiffLine> lines)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        _lines = lines ?? throw new ArgumentNullException(nameof(lines));
        Title = OpenWithText.L(OpenWithText.DdlCompareTitle) + $" · {left.Object.Owner}.{left.Object.Name}";
        Width = 1000;
        Height = 680;
        MinWidth = 600;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = true;

        var (added, removed) = MapperLineDiff.Count(lines);
        var summary = new TextBlock
        {
            Text = lines.Count == 0
                ? OpenWithText.L(OpenWithText.DdlSame)
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenWithText.L(OpenWithText.DdlDiffCount), added, removed),
            Margin = new Thickness(16, 10, 16, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        var sideBySide = new CheckBox { Content = OpenWithText.L(OpenWithText.SideBySide), IsChecked = true, Margin = new Thickness(16, 0) };
        sideBySide.IsCheckedChanged += (_, _) => Fill(sideBySide.IsChecked == true);

        var leftHead = new TextBlock { Text = $"{left.Connection} · {left.Object.Owner}.{left.Object.Name}", FontWeight = FontWeight.SemiBold };
        var rightHead = new TextBlock { Text = $"{right.Connection} · {right.Object.Owner}.{right.Object.Name}", FontWeight = FontWeight.SemiBold };
        Grid.SetColumn(rightHead, 1);
        var heads = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(46, 6, 0, 6), Children = { leftHead, rightHead } };

        var top = new StackPanel { Orientation = Orientation.Vertical, Children = { summary, sideBySide, heads } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(top);
        Grid.SetRow(_diff, 1);
        root.Children.Add(_diff);
        Content = root;
        Fill(sideBySide: true);
    }

    /// <summary>그린 행 수(시험).</summary>
    internal int RowCount => _diff.Rows.Count;

    private void Fill(bool sideBySide) => _diff.Rows = MapperDiffRow.Section(null, _lines, sideBySide);
}
