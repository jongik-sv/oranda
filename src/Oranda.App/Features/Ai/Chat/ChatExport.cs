using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Localization;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// AI 대화에 쓴 결과 저장 요청(「엑셀로 저장해줘」·「결과 전부 저장」·「insert 문으로 받아줘」): 형식과 대상(이 결과 / 모든 결과).
/// 이미 있는 결과를 저장하는 짧은 요청은 AI 에게 보내지 않고 대화 창에 「내보내기 창 열기」 카드를 남긴다(<see cref="ChatExportCard"/>).
/// 쿼리를 새로 쓰고 실행해 저장하는 요청(「TB_ 테이블 컬럼 목록 돌려서 엑셀로」)은 AI 에게 보낸다: 앱 안 AI 가 새 탭에 쓰고 실행·저장 카드를 남긴다
/// (사용자 결정 2026-12-21, 파일 경로는 늘 사람이 저장 대화상자에서 고른다).
/// </summary>
/// <param name="Format">고른 형식. 형식을 말하지 않았으면 null(대화상자가 마지막에 쓴 형식).</param>
/// <param name="All">모든 결과(이번 실행의 결과 탭 전부)를 말했다.</param>
public sealed partial record ChatExportRequest(TransferFormat? Format, bool All)
{
    /// <summary>이보다 긴 글은 저장 요청으로 보지 않는다(SQL·긴 질문에 섞인 낱말에 걸리지 않게).</summary>
    public const int MaxLength = 80;

    /// <summary>형식을 말하지 않은 요청(「결과 저장해줘」)의 최대 길이.</summary>
    public const int MaxLengthWithoutFormat = 30;

    private static readonly string[] SaveWords = ["저장", "내보내", "받아", "다운로드", "export", "save", "download"];

    private static readonly string[] AllWords = ["전부", "모두", "모든", "전체 결과", "결과 전체", "결과마다", "시트별", "각각", "다 저장", "다 내보내", "다 받아"];

    private static readonly (string Word, TransferFormat Format)[] FormatWords =
    [
        ("엑셀", TransferFormat.Xlsx), ("excel", TransferFormat.Xlsx), ("xlsx", TransferFormat.Xlsx),
        ("insert", TransferFormat.Insert), ("인서트", TransferFormat.Insert), ("sql 파일", TransferFormat.Insert), ("sql파일", TransferFormat.Insert), (".sql", TransferFormat.Insert),
        ("csv", TransferFormat.Csv), ("tsv", TransferFormat.Tsv), ("json", TransferFormat.Json),
    ];

    /// <summary>
    /// 글이 결과 저장 요청이면 그 요청, 아니면 null. 저장 낱말(저장·내보내·받아·export·save…)과 형식 낱말(엑셀·insert·csv…)이 함께 있어야 한다
    /// (형식이 없으면 「결과」 가 있어야 한다). 방법을 묻는 글(어떻게·방법·how)과 여러 줄·긴 글은 요청으로 보지 않는다.
    /// </summary>
    public static ChatExportRequest? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength || text.Contains('\n', StringComparison.Ordinal))
        {
            return null;
        }

        var t = text.Trim().ToLowerInvariant();
        if (!SaveWords.Any(w => t.Contains(w, StringComparison.Ordinal)) || HowQuestion().IsMatch(t) || WriteCode().IsMatch(t) || NewQuery().IsMatch(t))
        {
            return null;
        }

        var format = FormatWords
            .Select(f => (f.Format, At: t.IndexOf(f.Word, StringComparison.Ordinal)))
            .Where(f => f.At >= 0)
            .OrderBy(f => f.At)
            .Select(f => (TransferFormat?)f.Format)
            .FirstOrDefault();
        // 형식 없이 「결과 저장해줘」 처럼 쓴 짧은 글만 받는다(긴 글은 다른 일을 묻는 것일 수 있다).
        if (format is null && (t.Length > MaxLengthWithoutFormat || (!t.Contains("결과", StringComparison.Ordinal) && !t.Contains("result", StringComparison.Ordinal))))
        {
            return null;
        }

        var all = AllWords.Any(w => t.Contains(w, StringComparison.Ordinal)) || AllEnglish().IsMatch(t);
        return new ChatExportRequest(format, all);
    }

    [GeneratedRegex(@"어떻게|방법|\bhow\b")]
    private static partial Regex HowQuestion();

    /// <summary>코드를 써 달라는 글(「INSERT 하는 프로시저 짜줘」): 저장 요청이 아니라 AI 에게 보낸다.</summary>
    [GeneratedRegex(@"작성|짜\s?줘|짜\s?주|만들어|프로시저|함수|트리거|\b(procedure|function|trigger|write)\b")]
    private static partial Regex WriteCode();

    /// <summary>
    /// 새로 조회해 달라는 글(「돌려서」·「조회해서」·「테이블 컬럼 목록」): 지금 결과가 아니라 쿼리를 쓰고 실행할 일이라 AI 에게 보낸다.
    /// </summary>
    [GeneratedRegex(@"실행(?!\s*계획)|돌려|조회|뽑아|쿼리|목록|테이블|컬럼|\b(run|query|select|table|tables|columns?)\b")]
    private static partial Regex NewQuery();

    [GeneratedRegex(@"\b(all|every|each)\b")]
    private static partial Regex AllEnglish();
}

/// <summary>
/// AI 대화가 결과를 내보내기 창으로 넘기는 곳(시험이 바꾼다). 앱에서는 활성 SQL 탭의 결과로 내보내기 대화상자를 연다(<c>DataTransferCommands.ShowChatExportAsync</c>).
/// </summary>
public interface IChatResultExport
{
    /// <summary>활성 SQL 탭에서 내보낼 수 있는 질의 결과 수(없으면 0).</summary>
    int CountResults();

    /// <summary>형식과 대상을 골라 둔 내보내기 창을 연다. 결과가 없어 열지 못했으면 false.</summary>
    Task<bool> OpenAsync(TransferFormat? format, bool all, CancellationToken ct);
}

/// <summary>
/// 대화 창의 결과 저장 카드: 「Excel 로 저장」 · 대상(「모든 결과 3개」/「이 결과」) · 안내 · 「내보내기 창 열기」. 단추를 누를 때 결과를 다시 찾는다
/// (카드를 남긴 뒤 다시 실행했거나 탭을 닫았을 수 있다). 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class ChatExportCard : ObservableObject
{
    private readonly Func<CancellationToken, Task<bool>> _open;

    /// <param name="request">고른 형식·대상.</param>
    /// <param name="count">카드를 만들 때의 결과 수(1 이상).</param>
    /// <param name="open">내보내기 창을 연다(결과가 없으면 false).</param>
    public ChatExportCard(ChatExportRequest request, int count, Func<CancellationToken, Task<bool>> open)
    {
        ArgumentNullException.ThrowIfNull(request);
        _open = open ?? throw new ArgumentNullException(nameof(open));
        Request = request;
        Title = ChatExportText.Title(request.Format);
        Target = request.All
            ? count > 1 ? ChatExportText.F(ChatExportText.TargetAll, count) : ChatExportText.L(ChatExportText.TargetOnlyOne)
            : ChatExportText.L(ChatExportText.TargetThis);
        Note = ChatExportText.L(ChatExportText.Note);
    }

    public ChatExportRequest Request { get; }

    public string Title { get; }

    /// <summary>내보낼 대상 한 줄.</summary>
    public string Target { get; }

    public string Note { get; }

    /// <summary>단추를 누른 뒤의 알림(결과가 없어 열지 못함 등). 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    [RelayCommand]
    private async Task OpenAsync(CancellationToken ct)
    {
        Status = await _open(ct).ConfigureAwait(true) ? string.Empty : ChatExportText.L(ChatExportText.NoResult);
    }
}

/// <summary>
/// 결과 저장 카드·안내 글. 바인딩으로 보이므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다: 영어 화면이면 문구 표(literals-en.json)의 영어를 쓴다.
/// 수가 들어가는 글은 <c>{0}</c> 자리가 있는 틀을 표에 둔다.
/// </summary>
public static class ChatExportText
{
    public const string TitleXlsx = "Excel 로 저장";
    public const string TitleInsert = "INSERT 문(.sql)으로 저장";
    public const string TitleCsv = "CSV 로 저장";
    public const string TitleTsv = "TSV 로 저장";
    public const string TitleJson = "JSON 으로 저장";
    public const string TitleFile = "파일로 저장";
    public const string TargetAll = "모든 결과 {0}개";
    public const string TargetThis = "이 결과";
    public const string TargetOnlyOne = "이 결과 (결과가 하나뿐입니다)";
    public const string Note = "저장 위치를 고르고 「내보내기」 를 누르면 저장됩니다. 결과 행은 AI 에게 보내지 않습니다.";
    public const string NoResult = "내보낼 결과가 없습니다. SQL 탭에서 문장을 실행(F5)한 뒤 다시 요청하세요.";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } =
        [TitleXlsx, TitleInsert, TitleCsv, TitleTsv, TitleJson, TitleFile, TargetAll, TargetThis, TargetOnlyOne, Note, NoResult];

    public static string Title(TransferFormat? format) => L(format switch
    {
        TransferFormat.Xlsx => TitleXlsx,
        TransferFormat.Insert => TitleInsert,
        TransferFormat.Csv => TitleCsv,
        TransferFormat.Tsv => TitleTsv,
        TransferFormat.Json => TitleJson,
        _ => TitleFile,
    });

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
