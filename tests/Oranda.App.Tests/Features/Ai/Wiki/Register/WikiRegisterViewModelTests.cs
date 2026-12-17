using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Localization;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>등록 창 모델: 칸·값 점검·AI 채우기 표시·미리 보기. 파일은 임시 폴더, DB·AI 는 부르지 않는다.</summary>
public sealed class WikiRegisterViewModelTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-regvm-" + Guid.NewGuid().ToString("N"));

    public WikiRegisterViewModelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static SqlWikiConfig Config(params string[] modules) =>
        new(1, "karpathy", "반품", modules.Length == 0 ? ["m26", "m27"] : modules, "oracle", null, AiWikiSettings.DefaultTimeoutSeconds);

    private SqlWikiArea ReadyArea(string name, params string[] modules)
    {
        var home = Path.Combine(_root, name);
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        Directory.CreateDirectory(Path.Combine(sql, SqlWikiLayout.QueriesFolder));
        File.WriteAllText(Path.Combine(sql, SqlWikiLayout.ConfigFile), SqlWikiConfig.Write(Config(modules) with { Area = name }));
        return new SqlWikiArea(Guid.NewGuid(), name, home);
    }

    private WikiRegisterViewModel Make(string sql, bool production = false, string? wikiQuestion = null)
    {
        var area = ReadyArea("반품");
        var source = new WikiRegisterSource(sql, Guid.NewGuid(), "DEV", "oracle", production, wikiQuestion);
        return new WikiRegisterViewModel(source, area, [area], Config(), "tester", Today);
    }

    private static SqlFillResult Fill(string? question = "공장별 반품 건수", string? description = "확정 건만", string? module = "m26") =>
        new(question, description, module, ["반품"], []);

    [Fact]
    public void Preview_updates_with_fields()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");

        vm.Question = "지난달 공장별 반품 건수";

        Assert.StartsWith("---\nquestion: 지난달 공장별 반품 건수\n", vm.Preview, StringComparison.Ordinal);
        Assert.Contains("# 지난달 공장별 반품 건수", vm.Preview, StringComparison.Ordinal);
        Assert.Equal("queries/m26/지난달-공장별-반품-건수.md", vm.PreviewPath);

        vm.Question = "다른 질문";
        Assert.StartsWith("---\nquestion: 다른 질문\n", vm.Preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Unchecking_value_keeps_literal_in_preview()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");
        vm.Question = "공장 반품";
        var row = Assert.Single(vm.Values);
        Assert.Equal("'P100'", row.Literal);
        Assert.True(row.IsChecked);
        Assert.Equal("PLANT_CD", row.Name);
        Assert.Contains("WHERE PLANT_CD = :PLANT_CD", vm.Preview, StringComparison.Ordinal);
        Assert.Contains("  - { name: PLANT_CD, type: VARCHAR2 }", vm.Preview, StringComparison.Ordinal);

        row.IsChecked = false;

        Assert.Contains("WHERE PLANT_CD = 'P100'", vm.Preview, StringComparison.Ordinal);
        Assert.Contains("binds: []", vm.Preview, StringComparison.Ordinal);

        row.IsChecked = true;
        Assert.Contains(":PLANT_CD", vm.Preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Production_source_checks_all_values()
    {
        const string Sql = "SELECT * FROM TB_RTN_HDR WHERE USE_YN = 'Y' AND QTY > 5 AND PLANT_CD = 'P100'";

        var dev = Make(Sql);
        Assert.Equal([false, false, true], dev.Values.Select(v => v.IsChecked));

        var prod = Make(Sql, production: true);
        Assert.All(prod.Values, v => Assert.True(v.IsChecked));
    }

    [Fact]
    public void Ai_badge_clears_when_user_edits()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");

        vm.ApplyFill(Fill(question: "a"));

        Assert.Equal("a", vm.Question);
        Assert.Contains(WikiRegisterViewModel.QuestionField, vm.FilledByAi);
        Assert.True(vm.IsQuestionAi);
        Assert.Contains(WikiRegisterViewModel.DescriptionField, vm.FilledByAi);

        vm.Question = "b";

        Assert.DoesNotContain(WikiRegisterViewModel.QuestionField, vm.FilledByAi);
        Assert.False(vm.IsQuestionAi);
        Assert.Contains(WikiRegisterViewModel.DescriptionField, vm.FilledByAi); // 다른 칸은 그대로
    }

    [Fact]
    public void Fill_does_not_override_user_text()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");
        vm.Question = "내가 쓴 질문";
        vm.Module = "m27";

        vm.ApplyFill(Fill(question: "AI 질문", module: "m26"));

        Assert.Equal("내가 쓴 질문", vm.Question);
        Assert.Equal("m27", vm.Module);
        Assert.DoesNotContain(WikiRegisterViewModel.QuestionField, vm.FilledByAi);
        Assert.Equal("확정 건만", vm.Description); // 사용자가 손대지 않은 칸은 채운다
    }

    [Fact]
    public void Second_fill_replaces_what_ai_wrote_but_not_what_the_user_wrote()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");
        vm.ApplyFill(Fill());
        vm.Description = "사람이 고친 설명";

        vm.ApplyFill(new SqlFillResult("공장별 반품 건수(최근)", "다른 설명", "m26", ["출하"], []));

        Assert.Equal(("공장별 반품 건수(최근)", "사람이 고친 설명"), (vm.Question, vm.Description));
        Assert.Equal(["출하"], vm.Concepts.Select(c => c.Name));

        vm.ApplyFill(new SqlFillResult("", null, null, [], [])); // 새 값이 없으면 있던 것을 둔다
        Assert.Equal("공장별 반품 건수(최근)", vm.Question);
        Assert.Equal(["출하"], vm.Concepts.Select(c => c.Name));
        Assert.DoesNotContain(WikiRegisterViewModel.QuestionField, vm.NeedsCheck);
    }

    [Fact]
    public async Task Regenerate_button_needs_a_filler_and_a_valid_model()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");
        Assert.False(vm.CanChooseModel);
        Assert.False(vm.RefillCommand.CanExecute(null));
        var calls = 0;
        vm.Refill = () =>
        {
            calls++;
            return Task.CompletedTask;
        };

        Assert.True(vm.CanChooseModel);
        vm.BeginFill();
        Assert.False(vm.RefillCommand.CanExecute(null)); // 채우는 중
        vm.ApplyFill(Fill());
        vm.Model.Text = "두 낱말";
        Assert.False(vm.RefillCommand.CanExecute(null));
        vm.Model.Text = "claude-opus-5-5";
        await vm.RefillCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Fill_maps_module_case_insensitively_and_marks_missing_fields()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");

        vm.ApplyFill(new SqlFillResult("q", null, "M27", ["반품"], ["출하 지시"]));

        Assert.Equal("m27", vm.Module); // 모델이 쓴 대소문자가 아니라 목록의 이름
        Assert.Contains(WikiRegisterViewModel.DescriptionField, vm.NeedsCheck);
        Assert.Equal(["반품", "출하 지시"], vm.Concepts.Select(c => c.Name));
        Assert.Equal([false, true], vm.Concepts.Select(c => c.IsNew));
        Assert.False(vm.IsFilling);

        vm.Description = "사람이 채움";
        Assert.DoesNotContain(WikiRegisterViewModel.DescriptionField, vm.NeedsCheck);
    }

    [Fact]
    public void Failed_fill_leaves_fields_empty_with_banner()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR");
        vm.BeginFill();
        Assert.True(vm.IsFilling);

        vm.ApplyFill(null);

        Assert.False(vm.IsFilling);
        Assert.Equal("", vm.Question);
        Assert.Equal(WikiText.L(RegisterText.FillFailed), vm.FillStatus);
        Assert.Empty(vm.FilledByAi);
    }

    [Fact]
    public void Missing_area_disables_register()
    {
        var area = ReadyArea("반품");
        var gone = new SqlWikiArea(Guid.NewGuid(), "없는 업무", Path.Combine(_root, "nowhere"));
        var vm = new WikiRegisterViewModel(new WikiRegisterSource("SELECT 1 FROM DUAL", null, null, "oracle", false, null), area, [area, gone], Config(), "tester", Today);
        vm.Question = "질문";
        Assert.False(vm.AreaMissing);
        Assert.True(vm.CanRegister);

        vm.Area = gone;

        Assert.True(vm.AreaMissing);
        Assert.False(vm.CanRegister);

        vm.Area = area;
        Assert.True(vm.CanRegister);
    }

    [Fact]
    public void Empty_question_or_bad_bind_name_disables_register()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR WHERE PLANT_CD = 'P100'");
        Assert.False(vm.CanRegister); // 질문이 비었다
        vm.Question = "질문";
        Assert.True(vm.CanRegister);

        var row = Assert.Single(vm.Values);
        row.Name = "1BAD";

        Assert.True(row.HasError);
        Assert.Equal(WikiText.L(RegisterText.BadBindName), row.Error);
        Assert.False(vm.CanRegister);

        row.IsChecked = false; // 바꾸지 않을 값의 이름은 상관없다
        Assert.True(vm.CanRegister);

        row.IsChecked = true;
        row.Name = "PLANT_CD2";
        Assert.False(row.HasError);
        Assert.True(vm.CanRegister);
    }

    [Fact]
    public void Document_never_contains_bind_values()
    {
        var editor = new SqlEditorViewModel(Guid.NewGuid(), "SELECT * FROM EMP WHERE ENAME = :NAME AND DEPTNO = 10");
        editor.Binds.Add("NAME").Text = "SECRET123";
        var source = WikiRegisterFlow.ReadEditor(editor, out _)!;
        var area = ReadyArea("인사");
        var vm = new WikiRegisterViewModel(source, area, [area], Config(), "tester", Today) { Question = "부서 사원" };

        var doc = vm.BuildDocument();
        var text = QueryDocumentFormat.Write(doc);

        Assert.DoesNotContain("SECRET123", text, StringComparison.Ordinal);
        Assert.Contains("  - { name: NAME, type: VARCHAR2 }", text, StringComparison.Ordinal);
        Assert.Equal(QueryStatus.Personal, doc.Status);
        Assert.Equal("editor", doc.Source);
        Assert.Equal(["EMP"], doc.Tables);
        Assert.Equal("tester", doc.Author);
        Assert.Equal(Today, doc.Created);
    }

    [Fact]
    public void Wiki_question_prefills_question_and_marks_source()
    {
        var vm = Make("SELECT * FROM TB_RTN_HDR", wikiQuestion: "지난달 반품");

        Assert.Equal("지난달 반품", vm.Question);
        Assert.Equal("wiki", vm.BuildDocument().Source);
    }

    [Fact]
    public void Comment_values_are_listed()
    {
        var vm = Make("SELECT /* 공장 100 만 */ * FROM TB_RTN_HDR");

        Assert.True(vm.HasCommentNotes);
        Assert.Contains("/* 공장 100 만 */", vm.CommentNotes);
    }

    [Fact]
    public void Interval_row_is_listed_but_cannot_be_checked_or_bound()
    {
        var vm = Make("SELECT * FROM EMP WHERE HIRE_DT > SYSDATE - INTERVAL '5' DAY AND HIRE_TS < TIMESTAMP '2026-12-01 00:00:00'", production: true);

        var interval = vm.Values.Single(v => v.Literal.StartsWith("INTERVAL", StringComparison.Ordinal));
        Assert.False(interval.Bindable);
        Assert.False(interval.IsChecked); // 운영이어도 기본 해제
        interval.IsChecked = true;
        Assert.False(interval.IsChecked); // 체크할 수 없다
        Assert.False(interval.HasError); // 바꾸지 않는 값이라 이름 오류도 없다

        var doc = vm.BuildDocument();
        Assert.Contains("INTERVAL '5' DAY", doc.Sql, StringComparison.Ordinal);
        Assert.Contains(":HIRE_TS", doc.Sql, StringComparison.Ordinal);
        Assert.Equal([new QueryBind("HIRE_TS", "TIMESTAMP")], doc.Binds);
    }

    [Fact]
    public void Default_for_connection_starts_unchecked_and_travels_in_result()
    {
        var vm = Make("SELECT * FROM EMP");
        Assert.False(vm.MakeDefaultForConnection);

        vm.Question = "사원 목록";
        vm.MakeDefaultForConnection = true;
        vm.RegisterCommand.Execute(null);

        Assert.True(vm.Result!.MakeDefaultForConnection);
    }

    [Fact]
    public void Every_register_text_has_an_english_entry()
    {
        var korean = typeof(RegisterText).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(s => s.Any(c => c is >= '가' and <= '힣'))
            .ToList();

        Assert.True(korean.Count > 10);
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
    }
}
