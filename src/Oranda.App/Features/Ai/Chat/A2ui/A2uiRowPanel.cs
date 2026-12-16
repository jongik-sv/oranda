using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>
/// 가로줄(Row). 들어가면 한 줄에 두고 남는 폭을 <see cref="WeightProperty"/> 대로 나눈다. 모자라면 글·입력·상자처럼 줄어도 되는 것(<see cref="FlexibleProperty"/>)을 줄이고,
/// 그래도 좁으면 다음 줄로 넘긴다: 대화 창은 폭이 좁아 가로로 넘치면 단추가 잘린다.
/// </summary>
internal sealed class A2uiRowPanel : Panel
{
    /// <summary>남는 폭을 나눌 몫(0 이면 자기 폭만).</summary>
    public static readonly AttachedProperty<double> WeightProperty = AvaloniaProperty.RegisterAttached<A2uiRowPanel, Control, double>("Weight");

    /// <summary>자기 폭보다 좁아도 되는가.</summary>
    public static readonly AttachedProperty<bool> FlexibleProperty = AvaloniaProperty.RegisterAttached<A2uiRowPanel, Control, bool>("Flexible");

    private const double Gap = 8;

    /// <summary>줄여도 이보다 좁게 두지 않는다.</summary>
    private const double MinShare = 110;

    private readonly Dictionary<Control, double> _natural = [];
    private List<Line> _lines = [];
    private double _laidOut = double.NaN;

    /// <summary>규격의 <c>justify</c>.</summary>
    public string Justify { get; init; } = "start";

    /// <summary>규격의 <c>align</c>: start · center · end · stretch.</summary>
    public string Align { get; init; } = "center";

    private sealed record Line(List<(Control Child, double Width)> Items)
    {
        public double Height { get; set; }

        public double Width => Items.Sum(i => i.Width) + (Gap * Math.Max(0, Items.Count - 1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _natural.Clear();
        foreach (var child in Children.Where(c => c.IsVisible))
        {
            child.Measure(Size.Infinity);
            _natural[child] = child.DesiredSize.Width;
        }

        LayOut(availableSize.Width);
        return new Size(_lines.Count == 0 ? 0 : _lines.Max(l => l.Width), _lines.Sum(l => l.Height) + (Gap * Math.Max(0, _lines.Count - 1)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (double.IsInfinity(_laidOut) ? finalSize.Width + 0.5 < (_lines.Count == 0 ? 0 : _lines.Max(l => l.Width)) : Math.Abs(finalSize.Width - _laidOut) > 0.5)
        {
            LayOut(finalSize.Width);
        }

        var y = 0.0;
        foreach (var line in _lines)
        {
            var free = Math.Max(0, finalSize.Width - line.Width);
            var count = line.Items.Count;
            var (x, between) = Justify switch
            {
                "center" => (free / 2, 0.0),
                "end" => (free, 0.0),
                "spaceBetween" when count > 1 => (0.0, free / (count - 1)),
                "spaceAround" => (free / count / 2, free / count),
                "spaceEvenly" => (free / (count + 1), free / (count + 1)),
                _ => (0.0, 0.0),
            };
            foreach (var (child, width) in line.Items)
            {
                var height = Align == "stretch" ? line.Height : Math.Min(line.Height, child.DesiredSize.Height);
                var top = Align switch { "center" => (line.Height - height) / 2, "end" => line.Height - height, _ => 0 };
                child.Arrange(new Rect(x, y + top, width, height));
                x += width + Gap + between;
            }

            y += line.Height + Gap;
        }

        return finalSize;
    }

    /// <summary>줄과 폭을 정하고 그 폭으로 다시 재어 줄 높이를 정한다.</summary>
    private void LayOut(double available)
    {
        _laidOut = available;
        _lines = [];
        var children = Children.Where(_natural.ContainsKey).ToList();
        if (children.Count == 0)
        {
            return;
        }

        if (OneLine(children, available) is { } widths)
        {
            _lines.Add(new Line([.. children.Select((c, i) => (c, widths[i]))]));
        }
        else
        {
            Wrap(children, available);
        }

        foreach (var line in _lines)
        {
            foreach (var (child, width) in line.Items)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
            }

            line.Height = line.Items.Max(i => i.Child.DesiredSize.Height);
        }
    }

    /// <summary>한 줄에 둘 때의 폭들. 줄여도 들어가지 않으면 null.</summary>
    private double[]? OneLine(List<Control> children, double available)
    {
        var widths = children.Select(c => _natural[c]).ToArray();
        if (double.IsInfinity(available))
        {
            return widths;
        }

        var room = available - (Gap * (children.Count - 1));
        var weights = children.Select(c => Math.Max(0, c.GetValue(WeightProperty))).ToArray();
        var total = weights.Sum();
        if (total > 0)
        {
            // 몫이 있는 것은 자기 폭이 아니라 몫대로 나눈다(같은 몫의 상자 두 개가 글 길이 때문에 달라 보이지 않게).
            var share = room - widths.Where((_, i) => weights[i] == 0).Sum();
            if (children.Select((_, i) => i).Where(i => weights[i] > 0).All(i => share * weights[i] / total >= (children[i].GetValue(FlexibleProperty) ? Math.Min(MinShare, widths[i]) : widths[i])))
            {
                return [.. widths.Select((w, i) => weights[i] > 0 ? share * weights[i] / total : w)];
            }
        }

        if (widths.Sum() <= room)
        {
            return widths;
        }

        var flexible = Enumerable.Range(0, children.Count).Where(i => children[i].GetValue(FlexibleProperty)).OrderBy(i => widths[i]).ToList();
        var left = room - widths.Where((_, i) => !children[i].GetValue(FlexibleProperty)).Sum();
        for (var n = 0; n < flexible.Count; n++)
        {
            var fair = left / (flexible.Count - n);
            var index = flexible[n];
            if (widths[index] > fair)
            {
                if (fair < MinShare)
                {
                    return null;
                }

                widths[index] = fair;
            }

            left -= widths[index];
        }

        return flexible.Count > 0 && left >= -0.5 ? widths : null;
    }

    private void Wrap(List<Control> children, double available)
    {
        Line? line = null;
        foreach (var child in children)
        {
            var width = Math.Min(_natural[child], available);
            if (line is null || line.Width + Gap + width > available)
            {
                line = new Line([]);
                _lines.Add(line);
            }

            line.Items.Add((child, width));
        }

        // 한 줄에 혼자 남은 입력 칸은 줄을 채운다.
        foreach (var alone in _lines.Where(l => l.Items.Count == 1 && l.Items[0].Child.GetValue(WeightProperty) > 0))
        {
            alone.Items[0] = (alone.Items[0].Child, available);
        }
    }
}
