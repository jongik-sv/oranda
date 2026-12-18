using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Tests.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Extensibility;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Security;
using Oranda.Core.Shell;
using Oranda.Core.Text;

namespace Oranda.App.Tests.Features.SchemaBrowser;

/// <summary>TSK-07-02 스키마 브라우저 모델 시험(트리 지연 로딩·필터·즐겨찾기·삽입 텍스트·편집기 계약).</summary>
public class SchemaBrowserTests
{
    private static readonly DbObjectRef Emp = new("SCOTT", "EMP", "TABLE");

    [Fact]
    public void Panel_and_commands_are_registered()
    {
        Assert.Equal(DockLocation.Left, ShellTestHelpers.RequirePanel("oranda.panel.schemaBrowser").DefaultLocation);
        var reg = ShellTestHelpers.CreateCommandRegistry();
        foreach (var id in new[]
        {
            "oranda.schema.refresh", "oranda.schema.filter", "oranda.schema.toggleFavorite",
            "oranda.schema.insertName", "oranda.schema.insertSelect", "oranda.schema.insertColumns",
        })
        {
            Assert.NotNull(reg.Find(id));
        }
    }

    [Fact]
    public void Parameterless_view_model_is_an_empty_frame()
    {
        Assert.Empty(new SchemaBrowserViewModel().Roots);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("emp", "%EMP%")]
    [InlineData("emp*", "EMP%")]
    [InlineData("*_log", "%\\_LOG")]
    [InlineData("a%b", "A%B")]
    [InlineData("\"mixed\"", "%mixed%")]
    public void Filter_text_becomes_like_pattern(string? text, string? expected) =>
        Assert.Equal(expected, SchemaFilter.ToLikePattern(text));

    [Fact]
    public void Quote_only_when_needed()
    {
        Assert.Equal("EMP", SchemaSql.Quote("EMP"));
        Assert.Equal("\"Emp\"", SchemaSql.Quote("Emp"));
        Assert.Equal("\"A B\"", SchemaSql.Quote("A B"));
        Assert.Equal("E$1#", SchemaSql.Quote("E$1#"));
    }

    [Fact]
    public async Task Tree_loads_lazily_and_groups_by_type()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);

        Assert.Equal(["즐겨찾기", "SCOTT", "HR"], h.Vm.Roots.Select(r => r.Title)); // 내 스키마가 맨 위
        Assert.Equal(2, h.Meta.ListObjectsCalls); // 내 스키마(SCOTT)만 자동 펼침(INVALID 목록 + 전체 목록)
        Assert.True(h.Vm.Roots[1].IsExpanded);
        var scott = h.Vm.Roots[1];
        Assert.Equal(["테이블 (2)", "뷰 (1)", "프로시저 (1)"], scott.Children.Select(c => c.Title));

        var hr = h.Vm.Roots[2];
        Assert.Equal(SchemaNodeKind.Placeholder, hr.Children.Single().Kind);
        await h.Vm.ExpandAsync(hr);
        Assert.Equal(4, h.Meta.ListObjectsCalls);
        Assert.Single(hr.Children);
        Assert.Equal("테이블 (1)", hr.Children[0].Title);
    }

    [Fact]
    public async Task Expanding_a_table_shows_columns()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var tables = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(tables);
        var emp = tables.Children.First(c => c.Title == "EMP");
        await h.Vm.ExpandAsync(emp);
        var columns = emp.Children[0];
        await h.Vm.ExpandAsync(columns);

        Assert.Equal(["EMPNO", "ENAME", "HIDDEN"], columns.Children.Select(c => c.Title));
        Assert.Equal("NUMBER(4) NOT NULL", columns.Children[0].Detail);
        Assert.Equal("VARCHAR2(10)", columns.Children[1].Detail);
    }

    [Fact]
    public async Task Table_and_view_rows_show_their_comment_after_the_name()
    {
        var h = new Harness();
        h.Meta.Comments[("SCOTT", "EMP")] = "사원";
        h.Meta.Comments[("SCOTT", "V_EMP")] = "사원 보기";
        h.Meta.Comments[("SCOTT", "PROC1")] = "테이블이 아니다"; // 표·뷰가 아니면 붙이지 않는다
        await h.Vm.SetSessionAsync(h.Session);
        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        foreach (var cat in scott.Children.ToList())
        {
            await h.Vm.ExpandAsync(cat);
        }

        Assert.True(h.Vm.ShowTableComments); // 기본 켬
        var items = scott.Children.SelectMany(c => c.Children).ToDictionary(n => n.Title, n => n.Comment);
        Assert.Equal("사원", items["EMP"]);
        Assert.Null(items["DEPT"]); // 주석 없음 = 이름만
        Assert.Equal("사원 보기", items["V_EMP"]);
        Assert.Null(items["PROC1"]);
        Assert.Equal(1, h.Meta.CommentCalls); // 스키마를 펼칠 때 한 번에
    }

    [Fact]
    public async Task Comments_are_reused_while_typing_a_filter_and_read_again_on_refresh()
    {
        var h = new Harness();
        h.Vm.DebounceMilliseconds = 0;
        h.Meta.Comments[("SCOTT", "EMP")] = "사원";
        await h.Vm.SetSessionAsync(h.Session);
        Assert.Equal(1, h.Meta.CommentCalls);

        h.Vm.FilterText = "emp";
        await Shell.Headless.HeadlessHost.WaitUntil(() => !h.Vm.IsLoading);
        Assert.Equal(1, h.Meta.CommentCalls); // 이름 거르기만 바뀌면 다시 읽지 않는다

        h.Meta.Comments[("SCOTT", "EMP")] = "직원";
        await h.Vm.LoadAsync();
        Assert.Equal(2, h.Meta.CommentCalls);
        var tables = h.Vm.Roots.Single(r => r.Title == "SCOTT").Children[0];
        await h.Vm.ExpandAsync(tables);
        Assert.Equal("직원", tables.Children.Single(c => c.Title == "EMP").Comment);
    }

    [Fact]
    public async Task Unchecking_table_names_stops_reading_comments_and_checking_reads_them_again()
    {
        var h = new Harness();
        h.Meta.Comments[("SCOTT", "EMP")] = "사원";
        await h.Vm.SetSessionAsync(h.Session);
        Assert.Equal(1, h.Meta.CommentCalls);

        h.Vm.ShowTableComments = false;
        await WaitForAsync(() => h.Settings.Current.SchemaBrowser.HideTableComments); // 설정에 남는다
        await h.Vm.LoadAsync();
        Assert.Equal(1, h.Meta.CommentCalls); // 끄면 서버를 부르지 않는다
        var tables = h.Vm.Roots.Single(r => r.Title == "SCOTT").Children[0];
        await h.Vm.ExpandAsync(tables);
        Assert.Null(tables.Children.Single(c => c.Title == "EMP").Comment);

        h.Vm.ShowTableComments = true; // 켜면 펼쳐 둔 스키마를 다시 읽어 주석을 붙인다
        await WaitForAsync(() => h.Meta.CommentCalls == 2 && !h.Vm.IsLoading);
        tables = h.Vm.Roots.Single(r => r.Title == "SCOTT").Children[0];
        await h.Vm.ExpandAsync(tables);
        await WaitForAsync(() => tables.Children.Any(c => c.Title == "EMP" && c.Comment == "사원"));
    }

    [Fact]
    public async Task Table_names_choice_comes_from_settings()
    {
        var h = new Harness();
        Assert.True(h.Vm.ShowTableComments);
        await h.Settings.UpdateAsync(s => s with { SchemaBrowser = s.SchemaBrowser with { HideTableComments = true } });
        Assert.False(new SchemaBrowserViewModel(new Services(h)).ShowTableComments);
    }

    [Fact]
    public async Task Tree_still_loads_when_comments_cannot_be_read()
    {
        var h = new Harness();
        h.Meta.FailComments = true;
        await h.Vm.SetSessionAsync(h.Session);
        var tables = h.Vm.Roots.Single(r => r.Title == "SCOTT").Children[0];
        await h.Vm.ExpandAsync(tables);

        Assert.Equal(["DEPT", "EMP"], tables.Children.Select(c => c.Title).Order(StringComparer.Ordinal));
        Assert.All(tables.Children, c => Assert.Null(c.Comment));
    }

    [Fact]
    public async Task A_server_stall_shows_the_no_response_notice_in_the_tree_and_the_status_line()
    {
        var h = new Harness();
        h.Meta.ObjectsFailure = new ServerStallException(TimeSpan.FromSeconds(30));
        await h.Vm.SetSessionAsync(h.Session);
        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        await h.Vm.ExpandAsync(scott);

        var message = Assert.Single(scott.Children);
        Assert.Equal(SchemaNodeKind.Message, message.Kind);
        Assert.Equal(SchemaBrowserViewModel.StallText, message.Title);
        Assert.Equal(SchemaBrowserViewModel.StallText, h.Vm.StatusText);
        Assert.True(Oranda.App.Features.Localization.LiteralTranslator.Table.ContainsKey(SchemaBrowserViewModel.StallText)); // 영어 화면의 짝

        // 다른 실패는 예전처럼 「읽지 못했다: 」 + 예외 글.
        Assert.Equal("읽지 못했다: x", SchemaBrowserViewModel.LoadFailureText("읽지 못했다: ", new InvalidOperationException("x")));

        // 새로 고침으로 다시 읽는다(다시 접속한 뒤).
        h.Meta.ObjectsFailure = null;
        await h.Vm.LoadAsync();
        await h.Vm.ExpandAsync(h.Vm.Roots.Single(r => r.Title == "SCOTT"));
        Assert.DoesNotContain(h.Vm.Roots.Single(r => r.Title == "SCOTT").Children, c => c.Kind == SchemaNodeKind.Message);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("사원", "사원")]
    [InlineData(" 주문\r\n  상세 ", "주문 상세")]
    public void Comment_label_is_one_short_line(string? comment, string? expected) =>
        Assert.Equal(expected, SchemaBrowserViewModel.CommentLabel(comment));

    [Fact]
    public void Long_comment_is_cut_with_an_ellipsis()
    {
        var label = SchemaBrowserViewModel.CommentLabel(new string('가', 100))!;
        Assert.Equal(SchemaBrowserViewModel.CommentMaxLength + 1, label.Length);
        Assert.EndsWith("…", label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ten_thousand_objects_are_shown_in_pages()
    {
        var h = new Harness();
        for (var i = 0; i < 10_000; i++)
        {
            h.Meta.Objects.Add(new DbObjectRef("BIG", $"T{i:D5}", "TABLE"));
        }

        h.Meta.Schemas.Add("BIG");
        await h.Vm.SetSessionAsync(h.Session);
        var big = h.Vm.Roots.Single(r => r.Title == "BIG");
        await h.Vm.ExpandAsync(big);
        var cat = big.Children.Single();
        Assert.Equal("테이블 (10000)", cat.Title);

        await h.Vm.ExpandAsync(cat);
        Assert.Equal(SchemaBrowserViewModel.PageSize + 1, cat.Children.Count);
        var more = cat.Children[^1];
        Assert.Equal(SchemaNodeKind.More, more.Kind);

        h.Vm.ShowMore(more);
        Assert.Equal((2 * SchemaBrowserViewModel.PageSize) + 1, cat.Children.Count);

        for (var i = 0; i < 30; i++)
        {
            if (cat.Children[^1].Kind == SchemaNodeKind.More)
            {
                h.Vm.ShowMore(cat.Children[^1]);
            }
        }

        Assert.Equal(10_000, cat.Children.Count);
        Assert.DoesNotContain(cat.Children, c => c.Kind == SchemaNodeKind.More);
    }

    [Fact]
    public async Task Filter_is_pushed_to_the_server_query()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        h.Vm.SearchTableComments = false; // 찾을 곳 = 이름만: 서버 이름 조건으로 거른다(주석·컬럼까지 찾으면 앱에서 거른다)
        h.Vm.FilterText = "emp";
        h.Vm.Types.SelectOnly(["TABLE"]);
        h.Vm.InvalidOnly = true;
        await h.Vm.ApplyFilterAsync();

        var q = h.Meta.LastQuery!;
        Assert.Equal("SCOTT", q.Owner);
        Assert.Equal("%EMP%", q.NamePattern);
        Assert.Equal(["TABLE"], q.ObjectTypes);
        Assert.True(q.InvalidOnly);
        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        Assert.Equal(["테이블 (1)"], scott.Children.Select(c => c.Title));
    }

    [Fact]
    public async Task Typing_a_name_filter_reuses_the_invalid_list_but_toggling_invalid_reads_it_again()
    {
        var h = new Harness();
        h.Vm.DebounceMilliseconds = 0;
        await h.Vm.SetSessionAsync(h.Session);
        var calls = h.Meta.ListObjectsCalls; // 내 스키마: INVALID 목록 + 전체 목록

        h.Vm.FilterText = "emp";
        await Shell.Headless.HeadlessHost.WaitUntil(() => !h.Vm.IsLoading);
        Assert.Equal(calls + 1, h.Meta.ListObjectsCalls); // 이름만 바뀌면 전체 목록만 다시 읽는다

        h.Vm.InvalidOnly = true;
        await Shell.Headless.HeadlessHost.WaitUntil(() => !h.Vm.IsLoading);
        Assert.Equal(calls + 2, h.Meta.ListObjectsCalls); // 켜면 한 번(INVALID 목록 = 결과)
        Assert.True(h.Meta.LastQuery!.InvalidOnly);

        h.Vm.InvalidOnly = false;
        await Shell.Headless.HeadlessHost.WaitUntil(() => !h.Vm.IsLoading);
        Assert.Equal(calls + 4, h.Meta.ListObjectsCalls); // 끄면 INVALID 목록을 서버에서 새로 읽는다(옛 목록을 쓰지 않는다)
    }

    [Fact]
    public async Task Rapid_typing_and_toggling_read_the_server_once()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        h.Vm.SearchTableComments = false; // 찾을 곳 = 이름만: 이름 조건이 서버 질의에 실린다
        var calls = h.Meta.ListObjectsCalls;
        h.Vm.DebounceMilliseconds = 80;

        foreach (var text in new[] { "e", "em", "emp", "emp*", "emp_" })
        {
            h.Vm.FilterText = text; // 입력마다 앞 대기를 취소하고 다시 센다
        }

        h.Vm.InvalidOnly = true; // 토글도 같은 대기에 합쳐진다
        await Shell.Headless.HeadlessHost.WaitUntil(() => h.Meta.ListObjectsCalls > calls);
        await Task.Delay(300);
        Assert.Equal(calls + 1, h.Meta.ListObjectsCalls); // 마지막 값(INVALID 만 + emp_) 한 번만 읽는다
        Assert.True(h.Meta.LastQuery!.InvalidOnly);
        Assert.Contains("EMP", h.Meta.LastQuery!.NamePattern, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Old_tree_stays_while_the_filter_is_read_and_is_swapped_in_one_piece()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var scott = h.Vm.Roots[1];
        Assert.Equal(["테이블 (2)", "뷰 (1)", "프로시저 (1)"], scott.Children.Select(c => c.Title));

        h.Meta.ObjectsGate = new TaskCompletionSource();
        h.Vm.Types.SelectOnly(["TABLE"]);
        var applying = h.Vm.ApplyFilterAsync();
        Assert.Equal(["테이블 (2)", "뷰 (1)", "프로시저 (1)"], scott.Children.Select(c => c.Title)); // 읽는 동안 「…」 로 비우지 않는다
        Assert.True(scott.IsExpanded);

        var changes = 0;
        scott.Children.CollectionChanged += (_, _) => changes++;
        h.Meta.ObjectsGate.SetResult();
        await applying;
        Assert.Equal(["테이블 (2)"], scott.Children.Select(c => c.Title));
        Assert.True(scott.IsExpanded);
        Assert.True(changes <= 3, $"트리 변경 알림이 너무 많다: {changes}"); // 비우기 + 범주 몇 개
    }

    [Fact]
    public async Task Favorites_are_kept_per_connection_and_listed_first()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var tables = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(tables);
        var emp = tables.Children.First(c => c.Title == "EMP");

        await h.Vm.ToggleFavoriteAsync(emp);
        Assert.True(emp.IsFavorite);
        var fav = h.Vm.Roots[0];
        await h.Vm.ExpandAsync(fav);
        Assert.Equal(["EMP"], fav.Children.Select(c => c.Title));

        // 다른 접속에는 보이지 않는다.
        var other = await h.Favorites.LoadAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.Empty(other);

        await h.Vm.ToggleFavoriteAsync(emp);
        Assert.False(emp.IsFavorite);
    }

    [Fact]
    public async Task Favorites_only_filter_hides_the_rest()
    {
        var h = new Harness();
        await h.Favorites.SetAsync(h.Session.Profile.Id, SchemaSql.FavoriteKey(Emp), true, CancellationToken.None);
        await h.Vm.SetSessionAsync(h.Session);
        h.Vm.FavoritesOnly = true;
        await h.Vm.ApplyFilterAsync();

        var scott = h.Vm.Roots.Single(r => r.Title == "SCOTT");
        Assert.Equal(["테이블 (1)"], scott.Children.Select(c => c.Title));
    }

    [Fact]
    public async Task Select_text_lists_columns_and_skips_invisible()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var node = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(node);
        var emp = node.Children.First(c => c.Title == "EMP");

        Assert.Equal("SCOTT.EMP", await h.Vm.BuildTextAsync(emp, SchemaInsertMode.Name));
        Assert.Equal("EMPNO, ENAME", await h.Vm.BuildTextAsync(emp, SchemaInsertMode.Columns));
        Assert.Equal("SELECT EMPNO,\n       ENAME\nFROM   SCOTT.EMP", await h.Vm.BuildTextAsync(emp, SchemaInsertMode.Select));
        Assert.Equal("SELECT EMPNO,\n       ENAME\nFROM   SCOTT.EMP", await h.Vm.PrepareDragTextAsync(emp, false, false));
        Assert.Equal("SCOTT.EMP", await h.Vm.PrepareDragTextAsync(emp, true, false));
    }

    [Fact]
    public async Task Drag_text_without_metadata_starts_without_waiting()
    {
        // TSK-07-05: Windows OLE 끌기는 누름 이벤트 안에서 기다림 없이 시작해야 한다. 열 정보가 없을 때 쓰는 텍스트.
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var node = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(node);
        var emp = node.Children.First(c => c.Title == "EMP");

        Assert.Equal("SELECT *\nFROM   SCOTT.EMP", SchemaBrowserViewModel.DragTextWithoutMetadata(emp, false, false));
        Assert.Equal("SCOTT.EMP", SchemaBrowserViewModel.DragTextWithoutMetadata(emp, true, false));
        Assert.Equal("SCOTT.EMP", SchemaBrowserViewModel.DragTextWithoutMetadata(emp, false, true));
        Assert.Null(SchemaBrowserViewModel.DragTextWithoutMetadata(node, false, false));
    }

    [Fact]
    public void Sequence_and_procedure_text()
    {
        Assert.Equal("SELECT HR.SEQ1.NEXTVAL FROM DUAL", SchemaSql.Select(new DbObjectRef("HR", "SEQ1", "SEQUENCE"), null));
        Assert.Equal("SCOTT.PROC1", SchemaSql.Select(new DbObjectRef("SCOTT", "PROC1", "PROCEDURE"), null));
    }

    [Fact]
    public async Task Insert_goes_through_editor_context_at_selection()
    {
        var h = new Harness();
        h.Editor.Doc = new EditorSnapshot(Guid.NewGuid(), "abcdef", new TextRange(2, 3), 5);
        await h.Vm.SetSessionAsync(h.Session);
        var node = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(node);
        var emp = node.Children.First(c => c.Title == "EMP");

        Assert.True(await h.Vm.InsertAsync(emp, SchemaInsertMode.Select));
        var edit = Assert.Single(h.Editor.Edits);
        Assert.Equal(new TextRange(2, 3), edit.Range);
        Assert.StartsWith("SELECT EMPNO", edit.NewText, StringComparison.Ordinal);

        h.Editor.Doc = new EditorSnapshot(Guid.NewGuid(), "abcdef", new TextRange(4, 0), 4);
        Assert.True(await h.Vm.InsertAsync(emp, SchemaInsertMode.Name));
        Assert.Equal(new TextRange(4, 0), h.Editor.Edits[1].Range);
    }

    [Fact]
    public async Task Insert_without_editor_document_does_nothing()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        Assert.False(await h.Vm.InsertAsync(h.Vm.Roots[1], SchemaInsertMode.Name));
        Assert.Empty(h.Editor.Edits);
    }

    [Fact]
    public async Task Command_handler_runs_insert_with_node_parameter()
    {
        var h = new Harness();
        h.Editor.Doc = new EditorSnapshot(Guid.NewGuid(), "", new TextRange(0, 0), 0);
        await h.Vm.SetSessionAsync(h.Session);
        var tables = h.Vm.Roots[1].Children[0];
        await h.Vm.ExpandAsync(tables);
        var emp = tables.Children.First(c => c.Title == "EMP");

        var handler = new SchemaBrowserCommandHandler(h.Vm);
        await handler.ExecuteAsync(new CommandContext("oranda.schema.insertName", FakeContextKeys.AllTrue, emp), CancellationToken.None);
        Assert.Equal("SCOTT.EMP", Assert.Single(h.Editor.Edits).NewText);

        var filterRequested = false;
        h.Vm.FilterFocusRequested += (_, _) => filterRequested = true;
        await handler.ExecuteAsync(new CommandContext("oranda.schema.filter", FakeContextKeys.AllTrue), CancellationToken.None);
        Assert.True(filterRequested);
    }

    [Fact]
    public async Task Session_events_rebuild_tree()
    {
        var h = new Harness();
        h.Manager.Sessions.Add(h.Session);
        h.Bus.Publish(new SessionOpened(h.Session.Id, h.Session.Profile, Server(), SessionPurpose.Work));
        await WaitForAsync(() => h.Vm.Roots.Count > 0);
        Assert.True(h.Vm.HasSession);
        Assert.Equal("SCOTT", h.Vm.Roots[1].Title);

        h.Manager.Sessions.Clear();
        h.Bus.Publish(new SessionClosed(h.Session.Id));
        await WaitForAsync(() => h.Vm.Roots.Count == 0);
        Assert.False(h.Vm.HasSession);
    }

    [Fact]
    public async Task Panel_created_after_connecting_shows_the_current_connection()
    {
        // 스크립트 창 뒤에 있어 접속한 뒤에야 만들어진 패널: SessionOpened 를 놓쳤어도 지금 접속을 보여 준다.
        var h = new Harness(connectedBefore: true);
        await WaitForAsync(() => h.Vm.Roots.Count > 0);
        Assert.Same(h.Session, h.Vm.CurrentSession);
        Assert.Equal("SCOTT", h.Vm.Roots[1].Title);
    }

    [Fact]
    public async Task Monitor_sessions_are_ignored()
    {
        var h = new Harness();
        h.Manager.Sessions.Add(h.Session);
        h.Bus.Publish(new SessionOpened(h.Session.Id, h.Session.Profile, Server(), SessionPurpose.Monitor));
        await Task.Delay(50);
        Assert.Empty(h.Vm.Roots);
    }

    [Fact]
    public async Task Metadata_invalidation_reloads_expanded_schema()
    {
        var h = new Harness();
        await h.Vm.SetSessionAsync(h.Session);
        var calls = h.Meta.ListObjectsCalls;
        h.Bus.Publish(new MetadataInvalidated(h.Session.DbKey, []));
        await WaitForAsync(() => h.Meta.ListObjectsCalls > calls);
        h.Bus.Publish(new MetadataInvalidated("OTHER/DB/USER", []));
        var after = h.Meta.ListObjectsCalls;
        await Task.Delay(50);
        Assert.Equal(after, h.Meta.ListObjectsCalls);
    }

    private static ServerInfo Server() =>
        new("23.26.0.0.0", "FREE", "localhost", "FREEPDB1", "FREE", "FREEPDB1", true, 1,
            new ServerCapabilities(false, true, true, false, false), DbUniqueName: "FREE", SessionUser: "SCOTT");

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    internal sealed class Harness
    {
        /// <param name="connectedBefore">패널을 만들기 전에 이미 접속해 둔다(지금 접속 = <see cref="Session"/>).</param>
        public Harness(bool connectedBefore = false)
        {
            Session = new TestSession();
            Connections = connectedBefore ? new Oranda.App.Tests.Features.PlsqlWorkspace.PlsqlWorkspaceMarkdownTests.OpenConnections(Session) : null;
            Meta.Schemas.AddRange(["HR", "SCOTT"]);
            Meta.Objects.AddRange(
            [
                Emp,
                new DbObjectRef("SCOTT", "DEPT", "TABLE"),
                new DbObjectRef("SCOTT", "V_EMP", "VIEW"),
                new DbObjectRef("SCOTT", "PROC1", "PROCEDURE"),
                new DbObjectRef("HR", "JOBS", "TABLE"),
            ]);
            Meta.Tables[Emp] = new TableInfo(Emp,
            [
                new ColumnInfo("ENAME", 2, "VARCHAR2") { Length = 10 },
                new ColumnInfo("EMPNO", 1, "NUMBER") { Precision = 4, IsNullable = false },
                new ColumnInfo("HIDDEN", 3, "NUMBER") { IsInvisible = true },
            ]);
            Vm = new SchemaBrowserViewModel(new Services(this)) { PostToUi = a => a() };
            Vm.DebounceMilliseconds = 3_600_000; // 자동 적용은 시험에서 끈다(명시 호출만)
        }

        public TestSession Session { get; }

        public Oranda.App.Features.ConnectionManager.IConnectionService? Connections { get; }

        public EventBus Bus { get; } = new();

        public TestManager Manager { get; } = new();

        public TestMeta Meta { get; } = new();

        public ISchemaTreeProvider? Tree { get; set; }

        public ISchemaAdminProvider? Admin { get; set; }

        /// <summary>열 노드의 통계 요약용(없으면 「접속하면…」 안내).</summary>
        public Oranda.Core.Tuning.ITuningService? Tuning { get; set; }

        public TestEditor Editor { get; } = new();

        public InMemorySchemaFavoriteStore Favorites { get; } = new();

        /// <summary>저장 필터 등 스키마 브라우저 설정(메모리에만 저장).</summary>
        public Oranda.App.Shell.Settings.SettingsService Settings { get; } = new(new Oranda.App.Tests.Features.Update.MemorySettingsStore());

        public SchemaBrowserViewModel Vm { get; }

        /// <summary>트리 선택이 정하는 문맥 키(오른쪽 클릭 메뉴의 활성 조건).</summary>
        public Oranda.App.Shell.ContextKeyService Keys { get; } = new();
    }

    internal sealed class Services(Harness h) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IMetadataProvider) ? h.Meta
            : serviceType == typeof(IEventBus) ? h.Bus
            : serviceType == typeof(ISessionManager) ? h.Manager
            : serviceType == typeof(IEditorContext) ? h.Editor
            : serviceType == typeof(ISchemaFavoriteStore) ? h.Favorites
            : serviceType == typeof(ISchemaTreeProvider) ? h.Tree
            : serviceType == typeof(ISchemaAdminProvider) ? h.Admin
            : serviceType == typeof(Oranda.Core.Tuning.ITuningService) ? h.Tuning
            : serviceType == typeof(Oranda.App.Shell.Settings.SettingsService) ? h.Settings
            : serviceType == typeof(Oranda.App.Features.ConnectionManager.IConnectionService) ? h.Connections
            : serviceType == typeof(Oranda.App.Shell.ContextKeyService) ? h.Keys
            : null;
    }

    internal sealed class TestSession : ISession
    {
        public Guid Id { get; } = Guid.NewGuid();

        public ConnectionProfile Profile { get; } = new("t", "SCOTT", "localhost/FREEPDB1", Id: Guid.NewGuid());

        public ServerInfo Server { get; } = new("23.26.0.0.0", null, null, null, null, null, false, 1, new ServerCapabilities(false, false, false, false, false));

        public SessionPurpose Purpose => SessionPurpose.Work;

        public string DbKey => "FREE/FREEPDB1/SCOTT";

        public SessionState State => SessionState.Idle;

        public bool HasPendingTransaction => false;

        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class TestManager : ISessionManager
    {
        public List<ISession> Sessions { get; } = [];

        IReadOnlyList<ISession> ISessionManager.Sessions => Sessions;

        public Task<ISession> OpenAsync(ConnectionProfile profile, SecureCredential credential, SessionPurpose purpose, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    internal sealed class TestEditor : IEditorContext
    {
        public EditorSnapshot? Doc { get; set; }

        public List<TextEdit> Edits { get; } = [];

        public EditorSnapshot? GetActiveDocument() => Doc;

        public Oranda.Core.Execution.SqlStatement? GetCurrentStatement() => null;

        public Task<bool> ProposeEditAsync(TextEdit edit, CancellationToken ct)
        {
            Edits.Add(edit);
            return Task.FromResult(true);
        }
    }

    internal sealed class TestMeta : IMetadataProvider
    {
        public List<string> Schemas { get; } = [];

        public List<DbObjectRef> Objects { get; } = [];

        public Dictionary<DbObjectRef, TableInfo> Tables { get; } = [];

        /// <summary>Java 저장 객체(스키마를 펼칠 때 따로 묻는다, TSK-14-22).</summary>
        public List<JavaObjectInfo> Java { get; } = [];

        public ObjectQuery? LastJavaQuery { get; private set; }

        public Task<IReadOnlyList<JavaObjectInfo>> ListJavaObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct)
        {
            LastJavaQuery = q;
            return Task.FromResult<IReadOnlyList<JavaObjectInfo>>([.. Java
                .Where(j => j.Ref.Owner == q.Owner)
                .Where(j => q.ObjectTypes.Count == 0 || q.ObjectTypes.Contains(j.Ref.ObjectType))
                .Where(j => !q.InvalidOnly || j.Status != "VALID")
                .Take(q.Limit ?? int.MaxValue)]);
        }

        public int ListObjectsCalls { get; private set; }

        /// <summary>서버에만 있고 캐시(<see cref="Objects"/>)에는 아직 없는 객체. 유형 새로 고침·캐시 초기화가 <see cref="Objects"/> 로 옮긴다.</summary>
        public List<DbObjectRef> ServerOnly { get; } = [];

        /// <summary>유형 새로 고침 요청(소유자, 유형) 순서대로.</summary>
        public List<(string Owner, string Type)> TypeRefreshes { get; } = [];

        public int ResetCalls { get; private set; }

        /// <summary>객체 목록 캐시의 기준 시각(UTC). null = 모름.</summary>
        public DateTimeOffset? RefreshedAt { get; set; }

        /// <summary>캐시 초기화가 끝나면 <see cref="RefreshedAt"/> 이 되는 시각.</summary>
        public DateTimeOffset ResetTime { get; set; } = new(2026, 11, 10, 4, 30, 0, TimeSpan.Zero);

        public Task<DateTimeOffset?> GetObjectListRefreshedAtAsync(ISession s, CancellationToken ct) => Task.FromResult(RefreshedAt);

        /// <summary>유형 새로 고침이 서버를 읽는 동안 부른다(긴 F5 동안 사용자가 하는 일).</summary>
        public Action? DuringTypeRefresh { get; set; }

        public Task<ObjectListChange> RefreshObjectTypeAsync(ISession s, string owner, string objectType, CancellationToken ct)
        {
            TypeRefreshes.Add((owner, objectType));
            DuringTypeRefresh?.Invoke();
            var fresh = ServerOnly.Where(o => o.Owner == owner && o.ObjectType == objectType).ToList();
            foreach (var o in fresh)
            {
                ServerOnly.Remove(o);
                Objects.Add(o);
            }

            return Task.FromResult(new ObjectListChange(fresh.Count, 0, 0));
        }

        public Task<ObjectListChange> ResetObjectListCacheAsync(ISession s, CancellationToken ct)
        {
            ResetCalls++;
            Objects.AddRange(ServerOnly);
            ServerOnly.Clear();
            RefreshedAt = ResetTime;
            return Task.FromResult(new ObjectListChange(Objects.Count, 0, 0));
        }

        /// <summary>세부 종류·상태 표식(캐시에 있는 것). 소유자를 펼칠 때 묻는다.</summary>
        public Dictionary<DbObjectRef, ObjectMark> Marks { get; } = [];

        /// <summary>표식을 물은 소유자 순서대로.</summary>
        public List<string> MarkCalls { get; } = [];

        /// <summary>참이면 표식 조회가 실패한다.</summary>
        public bool FailMarks { get; set; }

        public Task<IReadOnlyDictionary<DbObjectRef, ObjectMark>> ListObjectMarksAsync(ISession s, string owner, CancellationToken ct)
        {
            MarkCalls.Add(owner);
            if (FailMarks)
            {
                throw new InvalidOperationException("ORA-00942");
            }

            return Task.FromResult<IReadOnlyDictionary<DbObjectRef, ObjectMark>>(Marks.Where(m => m.Key.Owner == owner).ToDictionary(m => m.Key, m => m.Value));
        }

        /// <summary>테이블·뷰 주석(소유자, 이름) → 주석. 트리 줄의 「테이블 명」.</summary>
        public Dictionary<(string Owner, string Name), string> Comments { get; } = [];

        public int CommentCalls { get; private set; }

        /// <summary>참이면 주석 조회가 실패한다(권한 없음 등).</summary>
        public bool FailComments { get; set; }

        public Task<IReadOnlyDictionary<string, string>> ListTableCommentsAsync(ISession s, string owner, CancellationToken ct)
        {
            CommentCalls++;
            if (FailComments)
            {
                throw new InvalidOperationException("ORA-00942");
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                Comments.Where(c => c.Key.Owner == owner).ToDictionary(c => c.Key.Name, c => c.Value, StringComparer.Ordinal));
        }

        /// <summary>컬럼 이름·주석(소유자별). 필터 「컬럼명」·「컬럼 comment」 범위가 읽는다.</summary>
        public List<(string Owner, ColumnText Text)> ColumnTextRows { get; } = [];

        public int ColumnTextCalls { get; private set; }

        /// <summary>참이면 컬럼 글 조회가 실패한다.</summary>
        public bool FailColumnTexts { get; set; }

        public Task<IReadOnlyList<ColumnText>> ListColumnTextsAsync(ISession s, string owner, CancellationToken ct)
        {
            ColumnTextCalls++;
            if (FailColumnTexts)
            {
                throw new InvalidOperationException("ORA-00942");
            }

            return Task.FromResult<IReadOnlyList<ColumnText>>([.. ColumnTextRows.Where(c => c.Owner == owner).Select(c => c.Text)]);
        }

        public int TableCalls { get; private set; }

        public ObjectQuery? LastQuery { get; private set; }

        /// <summary>닫아 두면 스키마 목록 조회가 열릴 때까지 끝나지 않는다(취소도 듣지 않는다 — 늦게 끝나는 실제 조회처럼).</summary>
        public TaskCompletionSource? SchemasGate { get; set; }

        /// <summary>정하면 객체 목록 조회가 이 예외로 실패한다.</summary>
        public Exception? ObjectsFailure { get; set; }

        /// <summary>닫아 두면 객체 목록 조회가 열릴 때까지 끝나지 않는다.</summary>
        public TaskCompletionSource? ObjectsGate { get; set; }

        /// <summary>INVALID 객체. 정하면 「INVALID 만」 조회가 이것만 돌려준다(null = 예전처럼 모두).</summary>
        public HashSet<DbObjectRef>? Invalid { get; set; }

        public async Task<IReadOnlyList<string>> ListSchemasAsync(ISession s, CancellationToken ct)
        {
            if (SchemasGate is { } gate)
            {
                await gate.Task;
            }

            return Schemas;
        }

        public async Task<IReadOnlyList<DbObjectRef>> ListObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct)
        {
            ListObjectsCalls++;
            LastQuery = q;
            if (ObjectsGate is { } gate)
            {
                await gate.Task;
            }

            if (ObjectsFailure is { } failure)
            {
                throw failure;
            }

            var like = q.NamePattern is null ? null : LikeToRegex(q.NamePattern);
            return [.. Objects
                .Where(o => !q.InvalidOnly || Invalid is null || Invalid.Contains(o))
                .Where(o => q.Owner is null || o.Owner == q.Owner)
                .Where(o => q.ObjectTypes.Count == 0 || q.ObjectTypes.Contains(o.ObjectType))
                .Where(o => like is null || like.IsMatch(o.Name))];
        }

        /// <summary>서버·캐시와 같은 LIKE(<c>%</c>·<c>_</c>, 이스케이프 <c>\</c>, 대소문자 구분). OracleMetadataProvider.LikeToRegex 와 같다.</summary>
        private static System.Text.RegularExpressions.Regex LikeToRegex(string like)
        {
            var sb = new System.Text.StringBuilder("^");
            for (var i = 0; i < like.Length; i++)
            {
                var ch = like[i];
                sb.Append(ch switch
                {
                    '\\' when i + 1 < like.Length => System.Text.RegularExpressions.Regex.Escape(like[++i].ToString()),
                    '%' => "(?s:.*)",
                    '_' => "(?s:.)",
                    _ => System.Text.RegularExpressions.Regex.Escape(ch.ToString()),
                });
            }

            return new System.Text.RegularExpressions.Regex(sb.Append('$').ToString(), System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        public Task<TableInfo> GetTableAsync(ISession s, DbObjectRef table, CancellationToken ct)
        {
            TableCalls++;
            return Task.FromResult(Tables[table]);
        }

        public Task<IReadOnlyList<ProcedureInfo>> GetProceduresAsync(ISession s, DbObjectRef obj, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetDdlAsync(ISession s, DbObjectRef obj, DdlOptions o, CancellationToken ct) => throw new NotSupportedException();

        public Task<Oranda.Core.Metadata.ObjectDetail> GetObjectDetailAsync(ISession s, DbObjectRef obj, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetSourceAsync(ISession s, DbObjectRef obj, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<CompileError>> GetCompileErrorsAsync(ISession s, DbObjectRef obj, CancellationToken ct) => throw new NotSupportedException();
    }
}
