using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Chat.A2ui;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.A2ui;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 대화 답에 든 A2UI 화면(설계 2026-12-16 ai-chat-a2ui): 블록이 닫히면 앱 컨트롤로 그리고, 입력은 데이터 모델에 남고, 단추는 이어 말하기만 한다.
/// <c>ORANDA_RENDER_DIR</c> 가 있으면 라이트·다크 PNG(<c>a2ui-*.png</c>)를 그 폴더에 쓴다.
/// </summary>
public class AiChatA2uiTests
{
    private const string Form =
        """
        <a2ui-json>
        [{"version":"1.0","createSurface":{"surfaceId":"main","components":[
          {"id":"root","component":"Column","children":["title","dept","name","only","send"]},
          {"id":"title","component":"Text","text":"**조건**을 고르세요"},
          {"id":"dept","component":"ChoicePicker","label":"부서","options":[{"label":"영업","value":"30"},{"label":"연구","value":"20"}],"value":{"@path":"/dept"}},
          {"id":"name","component":"TextField","label":"이름","value":{"@path":"/name"},"@checks":[{"condition":{"@call":"required","args":{"value":{"@path":"/name"}}},"message":"이름을 넣으세요"}]},
          {"id":"only","component":"CheckBox","label":"재직자만","value":{"@path":"/only"}},
          {"id":"send","component":"Button","variant":"primary","child":"send_label","@checks":[{"condition":{"@call":"required","args":{"value":{"@path":"/name"}}},"message":"이름이 비었습니다"}],
           "action":{"event":{"name":"make_query","context":{"dept":{"@path":"/dept"},"name":{"@path":"/name"},"only":{"@path":"/only"}}}}},
          {"id":"send_label","component":"Text","text":"SQL 만들기"}],
          "dataModel":{"dept":["30"],"name":"","only":true}}}]
        </a2ui-json>
        """;

    private sealed class Rig : IDisposable
    {
        public Rig()
        {
            Chat = new AiChatViewModel();
            Chat.FollowUpRequested += (_, f) => Sent.Add(f);
            Chat.OpenUrl = url =>
            {
                Opened.Add(url);
                return true;
            };
            View = new AiChatView { DataContext = Chat };
            Window = new Window { Width = 560, Height = 900, Content = View };
            Window.Show();
        }

        public AiChatViewModel Chat { get; }

        public AiChatView View { get; }

        public Window Window { get; }

        public List<ChatFollowUp> Sent { get; } = [];

        public List<string> Opened { get; } = [];

        public IReadOnlyList<A2uiSurfaceView> Surfaces => [.. View.GetVisualDescendants().OfType<A2uiSurfaceView>()];

        public ChatAssistantEntry Answer => Chat.Entries.OfType<ChatAssistantEntry>().Last();

        public void Say(string answer, int piece = int.MaxValue, bool end = true)
        {
            if (!Chat.IsRunning)
            {
                Chat.BeginTurn("물음");
            }

            for (var i = 0; i < answer.Length; i += piece)
            {
                Chat.Apply(new AiTextDelta(answer.Substring(i, Math.Min(piece, answer.Length - i))));
                if (piece == int.MaxValue)
                {
                    break;
                }
            }

            if (end)
            {
                Chat.Apply(new AiFinal(null, null, "s1"));
            }

            Settle();
        }

        public void Settle() => HeadlessHost.Settle(Window);

        public T Find<T>(string name)
            where T : Control => View.GetVisualDescendants().OfType<T>().Last(c => c.Name == name);

        public T Inside<T>(string name)
            where T : Control => View.GetVisualDescendants().OfType<Control>().Last(c => c.Name == name).GetVisualDescendants().OfType<T>().First();

        public void Press(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled, "꺼진 단추를 눌렀다: " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.Command?.Execute(button.CommandParameter); // 사건을 올리는 것만으로는 명령이 돌지 않는다
            Settle();
        }

        public bool Shows(string text) => View.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && (t.Text == text || t.Inlines?.Text == text));

        public void Dispose() => Window.Close();
    }

    private static string Block(string components, string data = "{}", string id = "main") =>
        "<a2ui-json>[{\"version\":\"1.0\",\"createSurface\":{\"surfaceId\":\"" + id + "\",\"components\":" + components + ",\"dataModel\":" + data + "}}]</a2ui-json>";

    private static JsonObject Action(ChatFollowUp followUp)
    {
        var body = followUp.Text.Split(A2uiOutbound.OpenTag)[1].Split(A2uiOutbound.CloseTag)[0].Trim();
        return (JsonObject)JsonNode.Parse(body.Split('\n')[0])!["action"]!;
    }

    [Fact]
    public Task A_form_is_drawn_when_its_block_closes_and_the_button_sends_the_chosen_values() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var half = Form.Length / 2;
        rig.Say("부서를 골라 주세요.\n" + Form[..half], piece: 7, end: false);
        Assert.Empty(rig.Surfaces);
        Assert.True(rig.Shows("화면을 만드는 중…"));
        Assert.True(rig.Shows("부서를 골라 주세요."));
        Assert.DoesNotContain(rig.View.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && (t.Text ?? t.Inlines?.Text ?? string.Empty).Contains("a2ui", StringComparison.Ordinal));
        var entry = rig.Answer;

        rig.Say(Form[half..] + "\n고르면 만들겠습니다.", piece: 7, end: false);
        Assert.Same(entry, rig.Answer); // 줄을 새로 만들지 않는다: 그린 화면이 남는다
        var surface = Assert.Single(rig.Surfaces);
        Assert.False(rig.Shows("화면을 만드는 중…"));
        Assert.True(rig.Shows("AI가 만든 화면"));
        Assert.True(rig.Shows("고르면 만들겠습니다."));
        Assert.False(rig.Find<Button>("send").IsEnabled); // 답하는 중

        rig.Chat.Apply(new AiFinal(null, null, "s1"));
        rig.Settle();
        Assert.Same(surface, Assert.Single(rig.Surfaces));
        var send = rig.Find<Button>("send");
        Assert.False(send.IsEnabled); // 이름이 비었다
        Assert.Equal("이름이 비었습니다", ToolTip.GetTip(send));
        Assert.False(rig.Shows("이름을 넣으세요")); // 만지기 전에는 나무라지 않는다

        var name = rig.Inside<TextBox>("name");
        name.Text = "K";
        rig.Settle();
        name.Text = string.Empty;
        rig.Settle();
        Assert.True(rig.Shows("이름을 넣으세요"));
        name.Text = "KING";
        rig.Settle();
        Assert.False(rig.Shows("이름을 넣으세요"));
        Assert.Same(name, rig.Inside<TextBox>("name")); // 값이 바뀌어도 쓰던 칸은 그대로다

        var choices = rig.View.GetVisualDescendants().OfType<RadioButton>().ToList();
        Assert.True(choices[0].IsChecked);
        choices[1].IsChecked = true;
        rig.Settle();
        Assert.False(choices[0].IsChecked);

        rig.Press(send);
        var sent = Assert.Single(rig.Sent);
        Assert.Equal("SQL 만들기\ndept: 20\nname: KING\nonly: true", sent.DisplayText);
        var action = Action(sent);
        Assert.Equal("make_query", action["name"]!.GetValue<string>());
        Assert.Equal("""{"dept":["20"],"name":"KING","only":true}""", action["context"]!.ToJsonString());
        Render(rig, "form");
    });

    [Fact]
    public Task A_button_press_that_was_not_sent_stays_in_the_panel_and_not_in_the_message_box() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Chat.Draft = "쓰던 글";
        rig.Chat.RestoreFollowUp(new ChatFollowUp("보내기\n\n<a2ui-event>{}</a2ui-event>", []) { Shown = "보내기" });
        Assert.Equal("쓰던 글", rig.Chat.Draft);
        rig.Chat.RestoreFollowUp(new ChatFollowUp("친 글", []));
        Assert.Contains("친 글", rig.Chat.Draft, StringComparison.Ordinal);
    });

    [Fact]
    public Task Buttons_are_off_while_an_answer_runs_but_links_are_not() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Block(
            """
            [{"id":"root","component":"Row","children":["ask","web","bad"]},
             {"id":"ask","component":"Button","child":"ask_t","action":{"event":{"name":"more"}}},{"id":"ask_t","component":"Text","text":"더 보기"},
             {"id":"web","component":"Button","child":"web_t","action":{"functionCall":{"@call":"openUrl","args":{"url":"https://example.com/docs"}}}},{"id":"web_t","component":"Text","text":"문서"},
             {"id":"bad","component":"Button","child":"bad_t","action":{"functionCall":{"@call":"openUrl","args":{"url":"file:///etc/passwd"}}}},{"id":"bad_t","component":"Text","text":"파일"}]
            """));
        var (ask, web) = (rig.Find<Button>("ask"), rig.Find<Button>("web"));
        Assert.True(ask.IsEnabled);
        Assert.Equal("브라우저로 엽니다: https://example.com/docs", ToolTip.GetTip(web));

        rig.Chat.BeginTurn("다른 물음");
        Assert.False(ask.IsEnabled);
        Assert.Equal("AI가 답하는 중에는 누를 수 없습니다", ToolTip.GetTip(ask));
        rig.Press(web);
        rig.Press(rig.Find<Button>("bad"));
        Assert.Equal(["https://example.com/docs"], rig.Opened); // http·https 만
        Assert.Empty(rig.Sent);

        rig.Chat.EndTurn();
        rig.Chat.IsBusy = true;
        Assert.False(ask.IsEnabled); // 보내기를 준비하는 중
        rig.Chat.IsBusy = false;
        Assert.True(ask.IsEnabled);
    });

    [Fact]
    public Task A_later_answer_changes_the_panel_in_place_and_a_new_one_with_the_same_id_retires_it() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Block(
            """
            [{"id":"root","component":"Column","children":["tabs","rows","ok"]},
             {"id":"tabs","component":"Tabs","tabs":[{"title":"하나","child":"one"},{"title":"둘","child":"two"}]},
             {"id":"one","component":"Text","text":"첫째 쪽"},{"id":"two","component":"Text","text":{"@path":"/note"}},
             {"id":"rows","component":"List","children":{"componentId":"row","path":"/rows"}},
             {"id":"row","component":"Row","children":["row_name","row_go"]},
             {"id":"row_name","component":"Text","text":{"@path":"name"}},
             {"id":"row_go","component":"Button","child":"row_go_t","action":{"event":{"name":"open","context":{"name":{"@path":"name"},"n":{"@call":"@index"}}}}},{"id":"row_go_t","component":"Text","text":"열기"},
             {"id":"ok","component":"Button","child":"ok_t","action":{"event":{"name":"ok"}}},{"id":"ok_t","component":"Text","text":"확인"}]
            """, """{"note":"둘째 쪽","rows":[{"name":"EMP"}]}"""));
        var view = Assert.Single(rig.Surfaces);
        var second = rig.View.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Content as string == "둘");
        Assert.True(rig.Shows("첫째 쪽"));
        rig.Press(second);
        Assert.True(rig.Shows("둘째 쪽"));
        Assert.False(rig.Shows("첫째 쪽"));

        rig.Say("행을 더했습니다.\n<a2ui-json>[{\"version\":\"1.0\",\"updateDataModel\":{\"surfaceId\":\"main\",\"path\":\"/rows/1\",\"value\":{\"name\":\"DEPT\"}}}]</a2ui-json>");
        rig.Settle();
        Assert.Same(view, Assert.Single(rig.Surfaces)); // 새 화면이 아니라 앞의 화면이 바뀐다
        Assert.True(rig.Shows("DEPT"));
        Assert.True(rig.Shows("둘째 쪽")); // 다시 그려도 고른 탭은 남는다
        Assert.True(rig.Shows("앞의 화면을 바꿨습니다"));
        A2uiSurface? revealed = null;
        rig.Chat.SurfaceHost.RevealRequested += shown => revealed = shown;
        rig.Press(rig.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SurfaceRevealButton" && b.IsEffectivelyVisible));
        Assert.Same(view.Screen!.Surface, revealed);

        rig.Press(rig.View.GetVisualDescendants().OfType<Button>().Last(b => b.Name == "row_go"));
        Assert.Equal("""{"name":"DEPT","n":1}""", Action(Assert.Single(rig.Sent))["context"]!.ToJsonString());

        rig.Say(Block("""[{"id":"root","component":"Text","text":"새 화면"}]"""));
        Assert.Equal(2, rig.Surfaces.Count);
        Assert.True(rig.Shows("AI가 만든 화면 (지난 화면이라 더 쓸 수 없음)"));
        Assert.False(rig.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ok").IsEffectivelyEnabled);
    });

    [Fact]
    public Task A_panel_that_cannot_be_drawn_says_why_and_can_be_sent_back() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say("앞 글\n" + Block("""[{"id":"root","component":"TextField","label":"암호","variant":"obscured"}]""") + "\n뒤 글");
        Assert.Empty(rig.Surfaces);
        Assert.True(rig.Shows("앞 글"));
        Assert.True(rig.Shows("뒤 글"));
        Assert.True(rig.Shows("AI가 보낸 화면을 그리지 못했습니다"));
        Assert.DoesNotContain(rig.View.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Name == "SurfaceRawText" && t.IsEffectivelyVisible);
        rig.Press(rig.Find<Button>("SurfaceRawButton"));
        Assert.True(rig.Find<SelectableTextBlock>("SurfaceRawText").IsEffectivelyVisible);
        Assert.Contains("obscured", rig.Find<SelectableTextBlock>("SurfaceRawText").Text, StringComparison.Ordinal);

        rig.Press(rig.Find<Button>("SurfaceFixButton"));
        var sent = Assert.Single(rig.Sent);
        Assert.Equal("화면을 그리지 못했습니다. 고쳐서 다시 보내 주세요.", sent.DisplayText);
        Assert.Contains("\"code\":\"VALIDATION_FAILED\"", sent.Text, StringComparison.Ordinal);
        Render(rig, "error");
    });

    [Fact]
    public Task A_block_cut_off_by_stop_says_so_and_one_without_its_close_tag_is_still_drawn() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Form[..200], end: false);
        rig.Chat.EndTurn();
        rig.Settle();
        Assert.True(rig.Shows("답이 중간에 끊겨 화면을 그리지 못했습니다"));
        Assert.False(rig.Shows("화면을 만드는 중…"));

        rig.Say(Form[..Form.LastIndexOf("</a2ui-json>", StringComparison.Ordinal)]);
        Assert.Single(rig.Surfaces);
    });

    [Fact]
    public Task A_new_conversation_forgets_the_panels() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Form);
        var surface = rig.Surfaces[0].Screen!.Surface;
        rig.Chat.NewConversationCommand.Execute(null);
        rig.Settle();
        Assert.True(surface.IsClosed);
        Assert.Empty(rig.Surfaces);

        rig.Say("<a2ui-json>[{\"version\":\"1.0\",\"updateDataModel\":{\"surfaceId\":\"main\",\"path\":\"/name\",\"value\":\"X\"}}]</a2ui-json>");
        Assert.Equal(string.Empty, surface.Get("/name").ToDisplay());
    });

    [Fact]
    public Task Sql_next_to_a_panel_keeps_its_buttons() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var sql = new SqlButtons();
        rig.Chat.SqlActions = sql;
        rig.Say("이 문장입니다.\n```sql\nselect ename from emp\n```\n" + Form + "\n다른 방법:\n```sql\nselect 1 from dual\n```\n", piece: 9);
        Assert.Single(rig.Surfaces);
        var open = rig.View.GetVisualDescendants().OfType<Button>().Where(b => b.Content as string == MarkdownView.OpenInNewTabText).ToList();
        Assert.Equal(2, open.Count);
        Assert.Equal(2, rig.View.GetVisualDescendants().OfType<Button>().Count(b => b.Content as string == MarkdownView.ApplyToEditorText));
        rig.Press(open[0]);
        rig.Press(open[1]);
        Assert.Equal(["select ename from emp", "select 1 from dual"], sql.Opened);
    });

    private sealed class SqlButtons : IChatSqlActions
    {
        public List<string> Opened { get; } = [];

        public bool CanApplyToEditor => true;

        public Task<bool> ApplyToEditorAsync(string sql, CancellationToken ct) => Task.FromResult(true);

        public void OpenInNewTab(string sql) => Opened.Add(sql.Trim());
    }

    [Fact]
    public Task Masked_values_come_back_in_read_only_text_only() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        var vault = new LiteralVault();
        vault.Add("'CLERK'");
        rig.Chat.DisplayVault = vault;
        rig.Say(Block(
            """
            [{"id":"root","component":"Column","children":["t","f","b"]},{"id":"t","component":"Text","text":"JOB = :v1"},
             {"id":"f","component":"TextField","label":"직무 :v1","value":{"@path":"/job"}},
             {"id":"b","component":"Button","child":"bt","action":{"event":{"name":"go","context":{"job":{"@path":"/job"}}}}},{"id":"bt","component":"Text","text":":v1 로 찾기"}]
            """, """{"job":":v1"}"""));
        Assert.True(rig.Shows("JOB = 'CLERK'"));
        Assert.True(rig.Shows("'CLERK' 로 찾기"));
        Assert.Equal(":v1", rig.Inside<TextBox>("f").Text); // 되돌린 값이 입력에 있으면 다시 AI 에게 나간다
        rig.Press(rig.Find<Button>("b"));
        Assert.DoesNotContain("CLERK", Assert.Single(rig.Sent).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLERK", rig.Answer.PlainText, StringComparison.Ordinal);
        Assert.Contains("JOB = 'CLERK'", rig.Answer.DisplayText, StringComparison.Ordinal);
    });

    [Fact]
    public Task Remote_pictures_are_links_and_embedded_ones_are_drawn() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Block(
            """
            [{"id":"root","component":"Column","children":["far","near","broken","film"]},
             {"id":"far","component":"Image","url":"https://example.com/a.png"},
             {"id":"near","component":"Image","url":{"@path":"/png"},"description":"점"},
             {"id":"broken","component":"Image","url":"data:image/png;base64,AAAA"},
             {"id":"film","component":"Video","url":"https://example.com/a.mp4"}]
            """,
            """{"png":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="}"""));
        Assert.True(rig.Shows("그림 주소 열기"));
        Assert.True(rig.Shows("동영상 주소 열기"));
        Assert.True(rig.Shows("그림을 읽지 못했습니다"));
        Assert.Single(rig.Surfaces[0].GetVisualDescendants().OfType<Image>());
        Assert.Empty(rig.Opened); // 누르기 전에는 어디에도 나가지 않는다
        rig.Press(rig.Inside<Button>("far"));
        Assert.Equal(["https://example.com/a.png"], rig.Opened);
    });

    [Fact]
    public Task Every_component_is_drawn_and_untouched_inputs_send_what_they_show() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say("아래에서 조건을 정하면 조회 SQL 을 만들겠습니다.\n" + Gallery);
        Assert.Single(rig.Surfaces);
        foreach (var name in A2uiCatalog.ComponentNames)
        {
            Assert.Contains("\"" + name + "\"", Gallery, StringComparison.Ordinal);
        }

        Assert.Equal(0, rig.Inside<Slider>("rows").Minimum);
        Assert.Equal(new DateTime(2026, 1, 1), rig.Inside<CalendarDatePicker>("from").SelectedDate);
        Assert.Equal(new TimeSpan(9, 30, 0), rig.Inside<TimePicker>("at").SelectedTime);
        Assert.Equal(2, rig.Inside<ComboBox>("city").SelectedIndex);

        var detail = rig.View.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "detail_text");
        Assert.False(detail.IsEffectivelyVisible);
        rig.Press(rig.Find<Button>("detail_open"));
        Assert.True(detail.IsEffectivelyVisible);
        Assert.Empty(rig.Sent); // 상자를 여는 단추는 보내지 않는다

        rig.Inside<Slider>("rows").Value = 40;
        rig.Inside<CalendarDatePicker>("from").SelectedDate = new DateTime(2026, 2, 3);
        rig.Inside<TimePicker>("at").SelectedTime = new TimeSpan(18, 5, 0);
        rig.Inside<ComboBox>("city").SelectedIndex = 0;
        var chips = ((Control)rig.Find<StackPanel>("jobs")).GetVisualDescendants().OfType<ToggleButton>().ToList();
        chips[0].IsChecked = false;
        chips[2].IsChecked = true;
        rig.Settle();
        Render(rig, "gallery");
        rig.Press(rig.Find<Button>("go"));
        var model = JsonNode.Parse(rig.Sent[0].Text.Split(A2uiOutbound.OpenTag)[1].Split(A2uiOutbound.CloseTag)[0].Trim().Split('\n')[1])!["surfaces"]!["main"]!;
        Assert.Equal("""["ANALYST"]""", model["jobs"]!.ToJsonString());
        Assert.Equal("2026-02-03", model["from"].ToDisplay());
        Assert.Equal("18:05", model["at"].ToDisplay());
        Assert.Equal("40", model["rows"].ToDisplay());
        Assert.Equal("""["c1"]""", model["city"]!.ToJsonString());
        Assert.Equal("false", model["sure"].ToDisplay()); // AI 가 묶지도 값을 주지도 않은 확인란: 보이는 대로(끔) 나간다
    });

    private static readonly string Gallery = Block(
        """
        [{"id":"root","component":"Column","children":["head","card","tabs","pick","line","modal","img","video","audio","end"]},
         {"id":"head","component":"Row","children":["ico","head_text"],"align":"center"},
         {"id":"ico","component":"Icon","name":"search"},{"id":"head_text","component":"Text","text":"### 조회 조건\n고른 값으로 `EMP` 를 조회하는 SQL 을 만듭니다. 폭이 좁으면 글은 아이콘 옆에서 줄을 바꿉니다."},
         {"id":"card","component":"Card","child":"card_col"},{"id":"card_col","component":"Column","children":["names","dates","memo"]},
         {"id":"names","component":"Row","children":["first","last","find"]},
         {"id":"first","component":"TextField","label":"이름","value":{"@path":"/first"},"placeholder":"예: KING"},
         {"id":"last","component":"TextField","label":"급여 이상","variant":"number","value":{"@path":"/sal"}},
         {"id":"find","component":"Button","child":"find_t","action":{"event":{"name":"find"}}},{"id":"find_t","component":"Text","text":"**찾기**"},
         {"id":"dates","component":"Row","children":["from","at"]},
         {"id":"from","component":"DateTimeInput","label":"입사일부터","enableDate":true,"value":{"@path":"/from"}},
         {"id":"at","component":"DateTimeInput","label":"시각","enableTime":true,"value":{"@path":"/at"}},
         {"id":"memo","component":"TextField","label":"메모","variant":"longText","value":{"@path":"/memo"}},
         {"id":"tabs","component":"Tabs","tabs":[{"title":"직무","child":"jobs"},{"title":"행 수","child":"rows"},{"title":"목록","child":"list"}]},
         {"id":"jobs","component":"ChoicePicker","label":"직무","variant":"multipleSelection","displayStyle":"chips","options":[{"label":"사무","value":"CLERK"},{"label":"관리","value":"MANAGER"},{"label":"분석","value":"ANALYST"}],"value":{"@path":"/jobs"}},
         {"id":"rows","component":"Slider","label":"행 수","min":0,"max":100,"value":{"@path":"/rows"}},
         {"id":"list","component":"List","direction":"horizontal","children":{"componentId":"cell","path":"/cells"}},{"id":"cell","component":"Text","text":{"@path":"n"}},
         {"id":"pick","component":"ChoicePicker","label":"정렬","options":[{"label":"이름","value":"n"},{"label":"급여가 높은 차례","value":"s"}],"value":["s"]},
         {"id":"line","component":"Divider"},
         {"id":"modal","component":"Modal","trigger":"detail_open","content":"detail_col"},
         {"id":"detail_open","component":"Button","variant":"borderless","child":"detail_t","action":{"event":{"name":"unused"}}},{"id":"detail_t","component":"Text","text":"자세한 조건"},
         {"id":"detail_col","component":"Column","children":["detail_text","city"]},{"id":"detail_text","component":"Text","variant":"caption","text":"안 정해도 됩니다."},
         {"id":"city","component":"ChoicePicker","label":"근무지","filterable":true,"options":[{"label":"부산","value":"c1"},{"label":"대구","value":"c2"},{"label":"서울","value":"c3"}],"value":{"@path":"/city"}},
         {"id":"img","component":"Image","url":"https://example.com/p.png","description":"조직도"},
         {"id":"video","component":"Video","url":"https://example.com/p.mp4"},{"id":"audio","component":"AudioPlayer","url":"https://example.com/p.mp3","description":"안내 음성"},
         {"id":"end","component":"Row","justify":"end","children":["sure","go"]},{"id":"sure","component":"CheckBox","label":"재직자만"},
         {"id":"go","component":"Button","variant":"primary","child":"go_t","action":{"event":{"name":"go"}}},{"id":"go_t","component":"Text","text":"SQL 만들기"}]
        """,
        """{"first":"","sal":"1000","from":"2026-01-01","at":"09:30","memo":"","jobs":["CLERK"],"city":["c3"],"cells":[{"n":"A"},{"n":"B"}]}""");

    [Fact]
    public Task Odd_values_never_break_the_chat() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Block(
            """
            [{"id":"root","component":"Column","children":["i1","i2","s","d1","d2","c","m","loop","none","n"]},
             {"id":"i1","component":"Icon","name":{"svgPath":"M0 0 L"}},{"id":"i2","component":"Icon","name":"noSuchIcon"},
             {"id":"s","component":"Slider","min":50,"max":10,"value":{"@path":"/text"}},
             {"id":"d1","component":"DateTimeInput","enableDate":true,"value":{"@path":"/day"},"min":"2030-01-01","max":"2020-01-01"},
             {"id":"d2","component":"DateTimeInput","enableDate":true,"enableTime":true,"value":{"@path":"/text"},"max":"2020-01-01"},
             {"id":"c","component":"ChoicePicker","options":[{"label":"a","value":"a"},{"label":"a","value":"a"}],"value":{"@path":"/day"}},
             {"id":"m","component":"Modal","trigger":"gone","content":"gone"},
             {"id":"loop","component":"Column","children":["loop2"]},{"id":"loop2","component":"Text","text":{"@path":"/deep/er/no"}},
             {"id":"none","component":"List","children":{"componentId":"n","path":"/text"}},
             {"id":"n","component":"TextField","label":{"@path":"/day"},"variant":"number","value":{"@path":"/text"}}]
            """, """{"text":"글","day":"2026-05-05T10:00:00Z"}"""));
        Assert.False(rig.Shows("AI가 보낸 화면을 그리지 못했습니다"));
        Assert.Equal(new DateTime(2026, 5, 5), rig.Inside<CalendarDatePicker>("d1").SelectedDate);
    });

    [Fact]
    public Task A_narrow_row_shrinks_then_wraps_instead_of_running_out_of_the_panel() => HeadlessHost.Run(() =>
    {
        using var rig = new Rig();
        rig.Say(Gallery);
        foreach (var width in new[] { 560.0, 380, 300 })
        {
            rig.Window.Width = width;
            rig.Settle();
            var surface = rig.Surfaces[0];
            foreach (var row in surface.GetVisualDescendants().OfType<A2uiRowPanel>().Where(r => r.IsEffectivelyVisible))
            {
                foreach (var child in row.Children)
                {
                    Assert.True(child.Bounds.Right <= row.Bounds.Width + 1, $"{child.Name} 이 {width} 폭에서 줄 밖으로 나갔다: {child.Bounds} / {row.Bounds.Width}");
                }
            }

            Render(rig, "narrow" + width.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    });

    [Fact]
    public void Plain_text_for_reports_tells_the_panel_instead_of_its_json()
    {
        var chat = new AiChatViewModel();
        chat.BeginTurn("물음");
        chat.Apply(new AiFinal("앞 글\n" + Form, null, null));
        var answer = chat.Entries.OfType<ChatAssistantEntry>().Single();
        Assert.Contains("(•) 영업", answer.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain("surfaceId", answer.PlainText, StringComparison.Ordinal);
        Assert.Contains("surfaceId", answer.Text, StringComparison.Ordinal); // 받은 글은 그대로 남는다
        Assert.Null(answer.Markdown);
    }

    [Fact]
    public async Task A_custom_cli_is_told_too()
    {
        var rig = new AiCustomCliRig();
        await rig.Flow.FollowUpAsync(new ChatFollowUp("부서를 고르게 해줘", []), CancellationToken.None);
        Assert.Contains(A2uiPrompt.Rules, Assert.Single(rig.Driver.Requests).Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_app_text_has_an_english_one()
    {
        Assert.All(A2uiText.All, text => Assert.True(LiteralTranslator.Table.ContainsKey(text), text));
        Assert.True(LiteralTranslator.Table.ContainsKey("AI가 화면을 그리게 하기 (대화 답에 입력 칸·고르기·단추를 넣음)"));
    }

    private static void Render(Rig rig, string name)
    {
        var dir = Environment.GetEnvironmentVariable("ORANDA_RENDER_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        rig.View.FindControl<ScrollViewer>("ConversationScroll")!.Offset = default;
        var height = rig.Window.Height;
        rig.Window.Height = 1300;
        try
        {
            foreach (var (variant, tone) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
            {
                Application.Current!.RequestedThemeVariant = variant;
                rig.Settle();
                using var bmp = new RenderTargetBitmap(new PixelSize((int)rig.Window.Bounds.Width, (int)rig.Window.Bounds.Height));
                bmp.Render(rig.Window);
#pragma warning disable CS0618 // 렌더 확인용: 새 오버로드가 없는 헤드리스 비트맵
                bmp.Save(Path.Combine(dir, $"a2ui-{name}-{tone}.png"));
#pragma warning restore CS0618
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
            rig.Window.Height = height;
            rig.Settle();
        }
    }
}
