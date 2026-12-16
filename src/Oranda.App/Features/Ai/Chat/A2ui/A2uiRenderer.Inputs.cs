using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Oranda.Core.Ai.A2ui;

namespace Oranda.App.Features.Ai.Chat.A2ui;

// 입력 부품: 값은 컨트롤이 아니라 데이터 모델에 있다. 사용자가 바꾸면 모델에 쓰고, 모델이 바뀌면 컨트롤에 넣는다.
internal sealed partial class A2uiRenderer
{
    /// <summary>이 수를 넘는 하나 고르기는 펼쳐 놓지 않고 목록 상자로 보인다.</summary>
    private const int MaxOpenChoices = 7;

    private static JsonNode? Value(A2uiComponent c, A2uiScope scope) => scope.Evaluate(c["value"]);

    /// <summary>
    /// 묶인 자리가 비었으면 처음 값(AI 가 준 값, 없으면 <paramref name="fallback"/>)을 데이터 모델에 넣는다.
    /// 화면에 보이는 값과 누를 때 보내는 값이 같게: 넣지 않으면 만지지 않은 막대는 0 으로 보이는데 AI 는 빈 값을 받는다.
    /// </summary>
    private void Seed(A2uiComponent c, Place at, JsonNode? fallback = null)
    {
        if (at.Scope.BoundPath(c["value"]) is { } path && screen.Surface.Get(path) is null && (at.Scope.Evaluate(c.InitialValue) ?? fallback) is { } initial)
        {
            screen.Surface.Set(path, initial);
        }
    }

    /// <summary>사용자가 바꾼 값을 모델에 쓴다. 모델에서 온 값을 넣는 중이면 쓰지 않는다.</summary>
    private void Write(A2uiComponent c, Place at, JsonNode? value)
    {
        if (_applying || at.Scope.BoundPath(c["value"]) is not { } path)
        {
            return;
        }

        screen.Touched.Add(Key(c, at));
        screen.Surface.Set(path, value);
    }

    /// <summary>이름 줄 · 입력 · 검사에 걸린 까닭을 세로로 묶는다. 까닭은 사용자가 한 번 만진 뒤에만 보인다.</summary>
    private StackPanel Field(A2uiComponent c, Place at, Control input, Control? named = null, Func<A2uiCheckFailure?>? own = null)
    {
        var field = new StackPanel { Spacing = 4 };
        if (c["label"] is { } label && c.Type != "CheckBox")
        {
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
            Bind(() =>
            {
                title.Text = Shown(at.Scope, label);
                title.IsVisible = title.Text.Length > 0;
                AutomationProperties.SetName(named ?? input, title.Text);
            });
            field.Children.Add(title);
        }

        field.Children.Add(input);
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        problem.Bind(TextBlock.FontSizeProperty, problem.GetResourceObservable("OrandaFontSizeSmall"));
        problem.Bind(TextBlock.ForegroundProperty, problem.GetResourceObservable("OrandaDangerForegroundBrush"));
        Bind(() =>
        {
            var failure = !screen.Touched.Contains(Key(c, at)) ? null : at.Scope.FailedChecks(c) is [var first, ..] ? first : own?.Invoke();
            problem.Text = failure is null ? null : A2uiText.Check(failure);
            problem.IsVisible = failure is not null;
        });
        field.Children.Add(problem);
        return field;
    }

    private StackPanel TextField(A2uiComponent c, Place at)
    {
        Seed(c, at);
        var variant = c["variant"].AsText();
        var box = new TextBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 120, VerticalContentAlignment = VerticalAlignment.Center };
        if (variant == "longText")
        {
            box.AcceptsReturn = true;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 72;
            box.MaxHeight = 240;
        }

        Bind(() =>
        {
            var text = Value(c, at.Scope).ToDisplay();
            if ((box.Text ?? string.Empty) != text)
            {
                box.Text = text;
            }

            box.PlaceholderText = c["placeholder"] is { } hint ? at.Scope.Text(hint) : null;
        });
        box.TextChanged += (_, _) =>
        {
            var text = box.Text ?? string.Empty;
            if (text != Value(c, at.Scope).ToDisplay()) // TextChanged 는 나중에 오므로 _applying 만으로는 모델에서 온 값인지 알 수 없다
            {
                Write(c, at, JsonValue.Create(text));
            }
        };
        return Field(c, at, box, own: variant != "number" ? null : () =>
            Value(c, at.Scope) is { } value && value.ToDisplay().Trim().Length > 0 && value.AsNumber() is null ? new A2uiCheckFailure("numeric", null) : null);
    }

    private StackPanel CheckBox(A2uiComponent c, Place at)
    {
        Seed(c, at, JsonValue.Create(false));
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var check = new CheckBox { Content = text };
        Bind(() =>
        {
            text.Text = Shown(at.Scope, c["label"]);
            check.IsChecked = Value(c, at.Scope).ToBoolean();
            AutomationProperties.SetName(check, text.Text);
        });
        check.IsCheckedChanged += (_, _) => Write(c, at, JsonValue.Create(check.IsChecked == true));
        return Field(c, at, check);
    }

    private StackPanel ChoicePicker(A2uiComponent c, Place at)
    {
        Seed(c, at);
        var many = c["variant"].AsText() == "multipleSelection";
        var chips = c["displayStyle"].AsText() == "chips";
        var filterable = c["filterable"].AsBoolean() == true;
        var options = ((JsonArray)c["options"]!).OfType<JsonObject>().Select(o => (Value: o["value"].ToDisplay(), Label: o["label"])).ToList();
        IReadOnlyList<string> Chosen() => Value(c, at.Scope).ToStrings();
        if (!many && !chips && (filterable || options.Count > MaxOpenChoices))
        {
            return Field(c, at, ChoiceList(c, at, options, Chosen));
        }

        var panel = chips ? (Panel)new WrapPanel { ItemSpacing = 6, LineSpacing = 6 } : new StackPanel { Spacing = 2 };
        var group = "a2ui-" + Key(c, at) + "-" + GetHashCode().ToString(CultureInfo.InvariantCulture);
        var items = new List<(ToggleButton Button, TextBlock Text)>();
        foreach (var (value, label) in options)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var button = chips ? new ToggleButton() : many ? new CheckBox() : new RadioButton { GroupName = group };
            button.Content = text;
            if (chips)
            {
                button.Classes.Add("a2uiChip");
            }

            Bind(() =>
            {
                text.Text = Shown(at.Scope, label);
                button.IsChecked = Chosen().Contains(value, StringComparer.Ordinal);
                AutomationProperties.SetName(button, text.Text);
            });
            button.IsCheckedChanged += (_, _) =>
            {
                if (_applying)
                {
                    return;
                }

                // 목록에 없는 값(AI 가 준 처음 값)은 여러 개 고르기에서 그대로 둔다. 하나 고르기는 켜질 때만 쓴다(꺼지는 쪽은 다른 것이 켜지며 바뀐다).
                var on = button.IsChecked == true;
                if (many)
                {
                    var next = Chosen().Where(v => v != value).ToList();
                    if (on)
                    {
                        next.Add(value);
                    }

                    Write(c, at, new JsonArray([.. options.Select(o => o.Value).Where(next.Contains).Concat(next.Where(v => options.All(o => o.Value != v))).Select(v => (JsonNode?)JsonValue.Create(v))]));
                }
                else if (on)
                {
                    Write(c, at, new JsonArray(JsonValue.Create(value)));
                }
                else if (chips)
                {
                    RefreshValues(); // 고른 칩을 다시 눌러도 꺼지지 않는다
                }
            };
            items.Add((button, text));
            panel.Children.Add(button);
        }

        if (!filterable)
        {
            return Field(c, at, panel);
        }

        var filter = new TextBox { PlaceholderText = A2uiText.L(A2uiText.Filter) };
        filter.TextChanged += (_, _) =>
        {
            var word = filter.Text?.Trim() ?? string.Empty;
            foreach (var (button, text) in items)
            {
                button.IsVisible = word.Length == 0 || text.Text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
            }
        };
        return Field(c, at, new StackPanel { Spacing = 6, Children = { filter, panel } }, named: panel);
    }

    /// <summary>하나 고르기가 길 때의 목록 상자. 글자를 치면 그 항목으로 간다.</summary>
    private ComboBox ChoiceList(A2uiComponent c, Place at, List<(string Value, JsonNode? Label)> options, Func<IReadOnlyList<string>> chosen)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = A2uiText.L(A2uiText.Pick), MinWidth = 120, IsTextSearchEnabled = true };
        var shown = new List<string>();
        Bind(() =>
        {
            var labels = options.Select(o => Shown(at.Scope, o.Label)).ToList();
            if (!labels.SequenceEqual(shown))
            {
                shown = labels;
                box.ItemsSource = labels;
            }

            var current = chosen();
            box.SelectedIndex = options.FindIndex(o => current.Contains(o.Value, StringComparer.Ordinal));
        });
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0)
            {
                Write(c, at, new JsonArray(JsonValue.Create(options[box.SelectedIndex].Value)));
            }
        };
        return box;
    }

    private StackPanel Slider(A2uiComponent c, Place at)
    {
        Seed(c, at, JsonValue.Create(at.Scope.Number(c["min"]) ?? 0));
        var slider = new Slider { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 120 };
        var number = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Right };
        number.Bind(TextBlock.FontFamilyProperty, number.GetResourceObservable("OrandaCodeFontFamily"));
        Bind(() =>
        {
            var min = at.Scope.Number(c["min"]) ?? 0;
            var max = Math.Max(min, at.Scope.Number(c["max"]) ?? 100);
            slider.Minimum = min;
            slider.Maximum = max;
            var step = c["steps"].AsNumber() is >= 1 and var steps && max > min ? (max - min) / steps : max - min > 10 ? 1 : 0;
            if (step > 0)
            {
                slider.TickFrequency = step;
                slider.IsSnapToTickEnabled = true;
                slider.SmallChange = step;
            }

            slider.Value = Math.Clamp(Value(c, at.Scope).AsNumber() ?? min, min, max);
            number.Text = slider.Value.ToString("0.##", CultureInfo.CurrentCulture);
        });
        slider.ValueChanged += (_, _) =>
        {
            number.Text = slider.Value.ToString("0.##", CultureInfo.CurrentCulture);
            Write(c, at, JsonValue.Create(Math.Round(slider.Value, 6)));
        };
        var row = new DockPanel { Children = { number, slider } };
        DockPanel.SetDock(number, Avalonia.Controls.Dock.Right);
        return Field(c, at, row, named: slider);
    }

    /// <summary>날짜·시각. 값은 ISO 8601 글이다: 날짜만 <c>yyyy-MM-dd</c>, 시각만 <c>HH:mm</c>, 둘 다면 <c>yyyy-MM-ddTHH:mm</c>.</summary>
    private StackPanel DateTimeInput(A2uiComponent c, Place at)
    {
        Seed(c, at);
        var hasTime = c["enableTime"].AsBoolean() == true;
        var hasDate = c["enableDate"].AsBoolean() == true || !hasTime;
        var date = new CalendarDatePicker { SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "yyyy-MM-dd", PlaceholderText = "yyyy-MM-dd", MinWidth = 130, IsVisible = hasDate };
        var time = new TimePicker { ClockIdentifier = "24HourClock", IsVisible = hasTime };
        time.Resources["TimePickerThemeMinWidth"] = 130.0; // 기본 242 는 좁은 대화 창에서 잘린다
        Bind(() =>
        {
            var (day, clock) = Parse(Value(c, at.Scope).ToDisplay());
            var (from, to) = (Parse(at.Scope.Text(c["min"])).Day, Parse(at.Scope.Text(c["max"])).Day);
            var fits = !(from > to) && !(day < from) && !(day > to); // 달력은 범위 밖의 날짜를 받지 않는다: 맞지 않으면 범위 없이 보인다
            date.DisplayDateStart = fits ? from : null;
            date.DisplayDateEnd = fits ? to : null;
            date.SelectedDate = day;
            time.SelectedTime = clock;
        });
        void SaveWhen(bool changed)
        {
            if (!changed || _applying)
            {
                return;
            }

            var day = date.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var clock = time.SelectedTime?.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            Write(c, at, JsonValue.Create(
                !hasTime ? day ?? string.Empty
                : !hasDate ? clock ?? string.Empty
                : day is null ? string.Empty
                : day + "T" + (clock ?? "00:00")));
        }

        // SelectedDateChanged 는 달력에서 고른 때만 온다: 글로 친 날짜도 받도록 속성을 본다.
        date.PropertyChanged += (_, e) => SaveWhen(e.Property == CalendarDatePicker.SelectedDateProperty);
        time.PropertyChanged += (_, e) => SaveWhen(e.Property == TimePicker.SelectedTimeProperty);
        return Field(c, at, new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { date, time } }, named: hasDate ? date : time);
    }

    /// <summary>ISO 8601 글을 적힌 그대로의 날짜와 시각으로 읽는다(시간대를 옮기지 않는다). 읽지 못하면 둘 다 null.</summary>
    private static (DateTime? Day, TimeSpan? Clock) Parse(string text)
    {
        text = text.Trim();
        if (TimeSpan.TryParseExact(text, [@"hh\:mm", @"hh\:mm\:ss"], CultureInfo.InvariantCulture, out var clock))
        {
            return (null, clock);
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var moment)
            ? (moment.DateTime.Date, text.Contains(':', StringComparison.Ordinal) ? moment.DateTime.TimeOfDay : null)
            : (null, null);
    }
}
