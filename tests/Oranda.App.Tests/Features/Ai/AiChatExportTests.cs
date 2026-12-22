using System.Runtime.CompilerServices;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Transfer;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// AI 대화의 결과 저장 요청(「엑셀로 저장해줘」·「결과 전부 저장」·「insert 문으로 받아줘」): AI 에게 보내지 않고 「내보내기 창 열기」 카드를 남긴다.
/// 카드는 형식·대상(이 결과 / 모든 결과)을 골라 둔 내보내기 창을 연다(파일은 사람이 그 창에서 저장한다). 결과가 없으면 그렇게 말한다.
/// </summary>
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public class AiChatExportTests
{
    private sealed class FakeExport : IChatResultExport
    {
        public int Count { get; set; } = 3;

        /// <summary>카드 단추를 누를 때 결과가 있는가(카드를 남긴 뒤 결과가 사라졌을 수 있다).</summary>
        public bool CanOpen { get; set; } = true;

        public List<(TransferFormat? Format, bool All)> Opened { get; } = [];

        public int CountResults() => Count;

        public Task<bool> OpenAsync(TransferFormat? format, bool all, CancellationToken ct)
        {
            if (!CanOpen)
            {
                return Task.FromResult(false);
            }

            Opened.Add((format, all));
            return Task.FromResult(true);
        }
    }

    private sealed class FakeEditor : IEditorContext
    {
        public EditorSnapshot? GetActiveDocument() => null;

        public SqlStatement? GetCurrentStatement() => null;

        public Task<bool> ProposeEditAsync(TextEdit edit, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class RecordingDriver : IAiDriver
    {
        public List<AiRequest> Requests { get; } = [];

        public AiDriverCapabilities Capabilities { get; } = new(false, true, true, false, false, true);

        public async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new AiFinal("답", null, "sess-1");
        }
    }

    private sealed class Harness
    {
        public Harness() => Flow = new AiTuningFlow(new FakeEditor(), Driver, Chat, (_, _, _) => { }, resultExport: Export);

        public AiChatViewModel Chat { get; } = new();

        public RecordingDriver Driver { get; } = new();

        public FakeExport Export { get; } = new();

        public AiTuningFlow Flow { get; }

        public Task SendAsync(string text) => Flow.FollowUpAsync(new ChatFollowUp(text, []));

        public ChatExportCard Card => Assert.IsType<ChatExportCard>(Assert.Single(Chat.Entries.OfType<ChatCardEntry>()).Card);
    }

    [Theory]
    [InlineData("엑셀로 저장해줘", TransferFormat.Xlsx, false)]
    [InlineData("결과 전부 엑셀로 저장해줘", TransferFormat.Xlsx, true)]
    [InlineData("모든 결과를 Excel 로 내보내 줘", TransferFormat.Xlsx, true)]
    [InlineData("insert 문으로 받아줘", TransferFormat.Insert, false)]
    [InlineData("결과마다 INSERT 문으로 저장", TransferFormat.Insert, true)]
    [InlineData("csv 로 다 저장해줘", TransferFormat.Csv, true)]
    [InlineData("save all results as xlsx", TransferFormat.Xlsx, true)]
    public void Save_requests_are_read_with_their_format_and_target(string text, TransferFormat format, bool all)
    {
        var request = ChatExportRequest.Parse(text);

        Assert.NotNull(request);
        Assert.Equal(format, request.Format);
        Assert.Equal(all, request.All);
    }

    [Fact]
    public void A_short_request_without_a_format_opens_with_the_last_format()
    {
        Assert.Equal(new ChatExportRequest(null, true), ChatExportRequest.Parse("결과 전부 저장"));
        Assert.Equal(new ChatExportRequest(null, false), ChatExportRequest.Parse("결과 저장해줘"));
    }

    [Theory]
    [InlineData("엑셀로 저장하는 방법 알려줘")]
    [InlineData("결과를 엑셀로 어떻게 저장해?")]
    [InlineData("EMP 에 INSERT 하는 프로시저 짜줘")]
    [InlineData("DEPT 테이블에 insert 문 작성해서 저장해줘")]
    [InlineData("NVL 과 COALESCE 차이가 뭐야?")]
    [InlineData("엑셀 파일 열 때 한글이 깨져")]
    [InlineData("how do I save results to excel")]
    [InlineData("TB_ 테이블 컬럼·주석·테이블명 목록 엑셀로 저장해줘")] // 새로 조회할 일: 앱 안 AI 가 새 탭·실행·저장 카드로 한다(2026-12-21)
    [InlineData("이 쿼리 돌려서 엑셀로 저장해줘")]
    [InlineData("TB_ 테이블 컬럼 목록 뽑아서 엑셀로 저장해줘")] // 설명서·릴리스 노트의 예(0.1.43)
    [InlineData("주문 목록 뽑아서 엑셀로 저장해줘")]
    [InlineData("run this and save as xlsx")]
    public void Questions_and_code_requests_are_not_save_requests(string text) => Assert.Null(ChatExportRequest.Parse(text));

    [Fact]
    public async Task An_excel_request_leaves_a_card_that_opens_the_export_window_for_all_results()
    {
        var h = new Harness();

        await h.SendAsync("결과 전부 엑셀로 저장해줘");

        Assert.Empty(h.Driver.Requests); // AI 에게 보내지 않는다
        Assert.Equal("결과 전부 엑셀로 저장해줘", Assert.Single(h.Chat.Entries.OfType<ChatUserEntry>()).Text);
        var card = h.Card;
        Assert.Equal("Excel 로 저장", card.Title);
        Assert.Equal("모든 결과 3개", card.Target);
        Assert.Contains("AI 에게 보내지 않습니다", card.Note, StringComparison.Ordinal);
        Assert.Empty(h.Export.Opened); // 단추를 누르기 전에는 열지 않는다

        await card.OpenCommand.ExecuteAsync(null);

        Assert.Equal([(TransferFormat.Xlsx, true)], h.Export.Opened);
        Assert.False(card.HasStatus);
    }

    [Fact]
    public async Task An_insert_request_opens_the_window_for_this_result_as_insert()
    {
        var h = new Harness();

        await h.SendAsync("insert 문으로 받아줘");

        var card = h.Card;
        Assert.Equal("INSERT 문(.sql)으로 저장", card.Title);
        Assert.Equal("이 결과", card.Target);
        await card.OpenCommand.ExecuteAsync(null);
        Assert.Equal([(TransferFormat.Insert, false)], h.Export.Opened);
    }

    [Fact]
    public async Task All_results_with_only_one_result_says_so()
    {
        var h = new Harness();
        h.Export.Count = 1;

        await h.SendAsync("csv 로 전부 저장해줘");

        Assert.Equal(ChatExportText.TargetOnlyOne, h.Card.Target);
    }

    [Fact]
    public async Task No_result_is_said_in_the_chat_and_nothing_opens()
    {
        var h = new Harness();
        h.Export.Count = 0;

        await h.SendAsync("엑셀로 저장해줘");

        Assert.Empty(h.Driver.Requests);
        Assert.Empty(h.Chat.Entries.OfType<ChatCardEntry>());
        Assert.Equal(ChatExportText.NoResult, h.Chat.Entries.OfType<ChatAssistantEntry>().Last().Text);
        Assert.Empty(h.Export.Opened);
    }

    [Fact]
    public async Task A_card_whose_results_are_gone_tells_why_it_did_not_open()
    {
        var h = new Harness();
        await h.SendAsync("엑셀로 저장해줘");
        h.Export.CanOpen = false; // 그사이 탭을 닫았다

        await h.Card.OpenCommand.ExecuteAsync(null);

        Assert.True(h.Card.HasStatus);
        Assert.Equal(ChatExportText.NoResult, h.Card.Status);
    }

    [Fact]
    public async Task A_question_about_exporting_still_goes_to_the_ai()
    {
        var h = new Harness();

        await h.SendAsync("엑셀로 저장하는 방법 알려줘");

        Assert.Single(h.Driver.Requests);
        Assert.Empty(h.Chat.Entries.OfType<ChatCardEntry>());
    }

    [Fact]
    public void Every_new_export_text_has_an_english_entry()
    {
        foreach (var text in ChatExportText.All.Concat(["내보내기 창 열기", "형식과 대상을 골라 둔 내보내기 창을 엽니다"]))
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }

        Assert.Contains("{0}", LiteralTranslator.Table[ChatExportText.TargetAll], StringComparison.Ordinal);
    }
}
