using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Chat.A2ui;
using Oranda.App.Features.Ai.Report;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Ai.A2ui;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>대화 창에 쌓이는 한 줄의 공통 뿌리(사용자 글·도구 카드·AI 글).</summary>
public abstract record ChatEntry;

/// <summary>사용자가 보낸 글(처음 요청 문구나 이어 말하기). 이어 말하기에 이미지를 붙였으면 축소 이미지가 글 위에 함께 보인다(메모리에만 있고 저장하지 않는다).</summary>
public sealed record ChatUserEntry(string Text) : ChatEntry
{
    public IReadOnlyList<ChatImage> Images { get; init; } = [];

    public bool HasImages => Images.Count > 0;

    /// <summary>함께 보낸 파일(이름·크기 칩으로 보인다, 내용은 보이지 않는다).</summary>
    public IReadOnlyList<ChatFile> Files { get; init; } = [];

    public bool HasFiles => Files.Count > 0;

    public bool HasText => !string.IsNullOrEmpty(Text);
}

/// <summary>
/// 대화에 붙인 이미지 한 장. 정규화를 마친 전송용 첨부와 화면용 축소 PNG 를 들고 있다. 축소 이미지(<see cref="Thumbnail"/>)는 처음 그릴 때 만든다
/// (모델 시험이 화면 플랫폼 없이 돌 수 있게).
/// </summary>
#pragma warning disable CA1001 // 축소 이미지(264px 이하)는 대화 줄이 사는 동안 쓰고 대화를 닫을 때 GC 가 거둔다. 줄마다 Dispose 시점을 따로 관리하지 않는다.
public sealed class ChatImage(AiNormalizedImage image)
#pragma warning restore CA1001
{
    private Bitmap? _thumbnail;
    private bool _thumbnailTried;

    /// <summary>모델로 보낼 이미지.</summary>
    public AiImageAttachment Attachment { get; } = image.Attachment;

    internal byte[] PreviewBytes { get; } = image.Preview;

    public int Width { get; } = image.Width;

    public int Height { get; } = image.Height;

    /// <summary>보낼 크기(「1.8 MB」).</summary>
    public string SizeText => AiImageNormalizer.SizeText(Attachment.Data.Length);

    /// <summary>툴팁·접근성 글: 「1280×720 · 340 KB」.</summary>
    public string Description => string.Create(CultureInfo.CurrentCulture, $"{Width}×{Height} · {SizeText}");

    /// <summary>화면에 보일 축소 이미지. 만들지 못하면 null.</summary>
    public Bitmap? Thumbnail
    {
        get
        {
            if (!_thumbnailTried)
            {
                _thumbnailTried = true;
                try
                {
                    _thumbnail = new Bitmap(new MemoryStream(PreviewBytes, writable: false));
                }
#pragma warning disable CA1031 // 화면 플랫폼이 없거나 디코딩에 실패하면 축소 이미지 없이 글 칸만 보인다.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    _thumbnail = null;
                }
            }

            return _thumbnail;
        }
    }

    /// <summary>여러 장의 전송 크기 합.</summary>
    public static long TotalBytes(IEnumerable<ChatImage> images) => images.Sum(i => (long)i.Attachment.Data.Length);
}

/// <summary>
/// 대화에 붙인 파일 하나(사용자 요청 2026-12-11: 파일 첨부). 보낼 첨부(<see cref="Attachment"/>: 이름·종류·크기·글 또는 PDF 바이트)와 화면 툴팁용 원래 경로를 들고 있다.
/// 원래 경로는 보내지 않는다.
/// </summary>
public sealed class ChatFile(AiFileAttachment attachment, string? fullPath = null)
{
    public AiFileAttachment Attachment { get; } = attachment ?? throw new ArgumentNullException(nameof(attachment));

    public string Name => Attachment.Name;

    /// <summary>원래 경로(툴팁). 모르면 이름.</summary>
    public string FullPath { get; } = string.IsNullOrEmpty(fullPath) ? attachment.Name : fullPath;

    public bool IsPdf => Attachment.Kind == AiFileKind.Pdf;

    /// <summary>「340 KB」.</summary>
    public string SizeText => AiImageNormalizer.SizeText(Attachment.SizeBytes);

    /// <summary>칩 글: 「query.sql · 2 KB」.</summary>
    public string Label => Name + " · " + SizeText;

    /// <summary>칩 왼쪽의 짧은 종류 표시(「PDF」·「글」).</summary>
    public string KindText => AiFileText.L(IsPdf ? AiFileText.PdfKind : AiFileText.TextKind);

    /// <summary>글 파일의 바이트 크기(합계 한도용). PDF 면 0.</summary>
    public long TextBytes => IsPdf ? 0 : Attachment.SizeBytes;

    /// <summary>여러 파일의 원래 크기 합.</summary>
    public static long TotalBytes(IEnumerable<ChatFile> files) => files.Sum(f => f.Attachment.SizeBytes);
}

/// <summary>보내기를 눌러 확정한 이어 말하기: 글과 붙인 이미지·파일. 호출 쪽이 취소하면 <see cref="AiChatViewModel.RestoreFollowUp"/> 으로 되돌린다.</summary>
public sealed record ChatFollowUp(string Text, IReadOnlyList<ChatImage> Images)
{
    /// <summary>AI 가 만든 화면에서 온 이어 말하기면 대화에 보일 짧은 글(<see cref="Text"/> 에는 규격의 JSON 이 붙어 있다). 사용자가 친 글이면 null.</summary>
    public string? Shown { get; init; }

    /// <summary>누른 화면을 글로 푼 것(<see cref="A2uiOutbound.Panel"/>).</summary>
    public string Panel { get; init; } = string.Empty;

    /// <summary>대화의 사용자 줄에 보일 글.</summary>
    public string DisplayText => Shown ?? Text;

    /// <summary>AI 가 만든 화면의 단추를 눌러 보낸 것이다: 친 글이 아니므로 입력칸으로 되돌리지 않고, 글로 뜻을 헤아리지도 않는다.</summary>
    public bool IsFromSurface => Shown is not null;

    /// <summary>
    /// 「앱 명령으로 다시 보내기」(사용자 결정 2026-12-18): 위키가 SQL 없이 답한 글을 다시 보낸 것이다. 위키를 켠 대화라도 글로 가르지 않고 앱에 대한 부탁(앱 도구를 연 일반 대화)으로 보낸다.
    /// </summary>
    public bool ForceApp { get; init; }

    /// <summary>붙인 파일(사용자 요청 2026-12-11). 없으면 비어 있다.</summary>
    public IReadOnlyList<ChatFile> Files { get; init; } = [];

    /// <summary>보낼 파일 첨부(요청에 싣는 형태).</summary>
    public IReadOnlyList<AiFileAttachment> FileAttachments => [.. Files.Select(f => f.Attachment)];

    /// <summary>PDF 가 있다.</summary>
    public bool HasPdf => Files.Any(f => f.IsPdf);

    /// <summary>글·이미지·파일 중 보낼 것이 없다.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && Images.Count == 0 && Files.Count == 0;
}

/// <summary>
/// 기능 카드: 튜닝 밖의 흐름(<see cref="IAiChatConversation"/>, 예 AI 파티션 추천 후보)이 대화에 넣는 카드. 모양은 <see cref="Card"/> 형식의
/// DataTemplate 이 정한다(대화 창 <c>AiChatView.axaml</c>). 카드 모델이 자기 단추 명령을 들고 있다.
/// </summary>
public sealed record ChatCardEntry(object Card) : ChatEntry;

/// <summary>
/// 이 턴에 답한 모델 이름(라우터의 <see cref="AiModelChosen"/>, 설계 §1.2 「표시」). 답 머리에 작게 보인다. 가벼운 일 모델이 정해져 있을 때만 사건이 오므로,
/// 없으면 이 줄도 없다(대화 창 머리의 모델 이름이 그대로 답한 모델이다).
/// </summary>
public sealed record ChatModelEntry(string Label) : ChatEntry;

/// <summary>
/// AI 가 돌려준 글. <see cref="Text"/> 는 받은 글 그대로이고(가리는 대화면 자리표시가 남아 있다), 화면·복사는 <see cref="DisplayText"/> 를 쓴다.
/// </summary>
public sealed record ChatAssistantEntry(string Text) : ChatEntry
{
    private readonly string _text = Text;

    /// <summary>받은 글 그대로.</summary>
    public string Text
    {
        get => Ui?.Source ?? _text;
        init => _text = value;
    }

    /// <summary>글에 A2UI 블록이 있으면 나눠 그릴 조각들(설계 2026-12-16 ai-chat-a2ui). 이때 이 줄은 바뀌지 않고 조각만 늘어난다.</summary>
    public ChatA2uiContent? Ui { get; init; }

    /// <summary>사람이 읽을 글: A2UI 블록은 JSON 대신 화면을 풀어 쓴 글이다. 보고서·문제 보고처럼 그릴 수 없는 곳이 쓴다. 자리표시는 그대로다.</summary>
    public string PlainText => Ui is null ? Text : A2uiPlainText.Flatten(Text, A2uiText.L(A2uiText.Unreadable));

    /// <summary>한 덩어리로 그릴 Markdown. 조각으로 그리는 줄이면 null.</summary>
    public string? Markdown => Ui is null ? DisplayText : null;

    /// <summary>이 글을 받은 가리는 대화의 사전. 있으면 화면에 보일 때 그 사전이 발급한 자리표시만 원래 값으로 되돌린다. 안 가리는 대화·앱 안내면 null.</summary>
    public Oranda.Core.Ai.Gate.LiteralVault? Vault { get; init; }

    /// <summary>SQL 코드 블록에 붙일 단추(「편집기에 적용」·「새 탭에 열기」). 일반 대화의 AI 글에만 있다.</summary>
    public IChatSqlActions? SqlActions { get; init; }

    /// <summary>화면에 보이는 글: <see cref="Vault"/> 가 있으면 자리표시를 되돌린 글(<see cref="Oranda.Core.Ai.Gate.LiteralVault.RestoreForDisplay"/>). 화면·복사·편집기 적용 전용이다.</summary>
    public string DisplayText => Vault is { } vault ? vault.RestoreForDisplay(PlainText) : PlainText;
}

/// <summary>
/// AI 글의 SQL 코드 블록 단추가 부르는 동작(일반 대화가 준다). 넘기는 글은 화면에 보인 글(되돌린 글)이다. 어느 동작도 SQL 을 실행하지 않는다.
/// </summary>
public interface IChatSqlActions
{
    /// <summary>「편집기에 적용」 을 쓸 수 있다(활성 SQL 탭이 있고, 그 탭이 답을 받은 접속에서 실행된다). 누를 때 다시 확인한다.</summary>
    bool CanApplyToEditor { get; }

    /// <summary>활성 SQL 탭은 있지만 이 답을 받은 접속과 다른 접속에서 실행될 탭이라 「편집기에 적용」 을 막았다.</summary>
    bool IsOtherConnection => false;

    /// <summary>활성 SQL 탭의 지금 문장을 <paramref name="sql"/> 로 바꾸는 편집 제안(차이 미리보기)을 띄운다. 받아들였으면 true.</summary>
    System.Threading.Tasks.Task<bool> ApplyToEditorAsync(string sql, System.Threading.CancellationToken ct);

    /// <summary><paramref name="sql"/> 을 그 답을 받은 접속으로 새 SQL 탭에 연다(그 뒤에 대화의 접속이 바뀌었어도).</summary>
    void OpenInNewTab(string sql);
}

/// <summary>
/// AI 실패 띠(AI 를 아직 연결하지 않아 못 보냈을 때): 안내 한 줄 + 「AI 연결 도우미 열기」 단추. 보일지는 <c>AiSetupOffer.ShouldOffer</c> 가 정한다.
/// </summary>
/// <param name="Reason">도우미에 넘길 까닭(로그인 안 됨 등). 「선택 안 함」 은 null.</param>
public sealed record ChatSetupEntry(string Hint, string ButtonText, Oranda.Core.Ai.Setup.AiSetupErrorKind? Reason) : ChatEntry;

/// <summary>
/// 도구 카드: 도구 이름, 응답 크기, 게이트 판단(허용·거절·실행 중 등). 한 줄 제목·핵심 인자·거부/실패 사유 문장은 <see cref="ToolCardText"/> 표에서 만든다.
/// <see cref="Arguments"/> 는 드라이버의 인자 요약(LLM 이 보낸 글 그대로라 리터럴은 이미 <c>:vN</c> 으로 가려져 있다), <see cref="Note"/> 는 게이트 사유 코드.
/// </summary>
public sealed record ChatToolEntry(string Name, string ResponseSize, string Verdict, bool Done = true, string? CallId = null) : ChatEntry
{
    public string Arguments { get; init; } = string.Empty;

    /// <summary>이 카드를 받은 가리는 대화의 사전. 있으면 제목·펼침 칸은 <see cref="Arguments"/> 의 자리표시를 되돌려 보인다(<see cref="Arguments"/> 는 받은 그대로 둔다).</summary>
    public Oranda.Core.Ai.Gate.LiteralVault? Vault { get; init; }

    /// <summary>화면에 보일 인자: <see cref="Vault"/> 가 발급한 자리표시만 되돌린 글.</summary>
    public string DisplayArguments => Vault is { } vault ? vault.RestoreForDisplay(Arguments) : Arguments;

    /// <summary>이 카드가 속한 묶음(한 차례에 이어 부른 도구들). 묶음이 접히면 카드는 감춰진다.</summary>
    public ChatToolGroup? Group { get; init; }

    /// <summary>걸린 초(묶음 합계용, 잴 수 없었으면 0).</summary>
    internal double Seconds { get; init; }

    public string? Note { get; init; }

    /// <summary>부름부터 결과까지 걸린 시간(잴 수 없었거나 아주 짧으면 빈 글).</summary>
    public string Elapsed { get; init; } = string.Empty;

    internal DateTime StartedUtc { get; init; }

    /// <summary>결과가 오기 전에 차례가 끝났다(멈춤·오류). 더는 돌지 않는다.</summary>
    public bool Interrupted { get; init; }

    /// <summary>지금 실행 중인 카드다(앞에 회전 표식을 보인다).</summary>
    public bool IsSpinning => !Done && !Interrupted;

    /// <summary>거부·실패·중단이거나, 했는지 확인되지 않은 앱 도구 호출이다.</summary>
    public bool HasProblem => Interrupted || (Done && (IsRefusedOrFailed || ToolCardText.ActionOf(Name, Note) == ToolCardText.ActionState.Unconfirmed));

    /// <summary>앱 도구가 아직 하지 않았거나(사람이 확인 카드의 단추를 눌러야 한다) 시작만 했다. 그 뒤의 결과는 확인 카드나 화면이 보이고 이 카드는 그대로다.</summary>
    public bool IsWaiting => Done && !IsRefusedOrFailed && ToolCardText.ActionOf(Name, Note) is ToolCardText.ActionState.Waiting or ToolCardText.ActionState.Started;

    private bool IsRefusedOrFailed => Verdict is "거부" or "실패";

    /// <summary>카드 앞 상태 표식(시안 9, 묶음 머리 줄과 같은 뜻): 문제 없이 끝났으면 ✓, <see cref="HasProblem"/> 이면 !, 진행 중이거나 사람을 기다리거나 시작만 했으면 …</summary>
    public string Mark => HasProblem ? "!" : Done && !IsWaiting ? "✓" : "…";

    public bool ShowDoneMark => Done && !HasProblem && !IsWaiting;

    public bool ShowProblemMark => HasProblem;

    public bool ShowWaitingMark => IsWaiting;

    /// <summary>사람 말 한 줄(예 「인덱스 정보 조회 · APS.TB_A」). 모르는 도구는 이름 그대로.</summary>
    public string Headline
    {
        get
        {
            var line = ToolCardText.Describe(Name, DisplayArguments);
            return line.Detail is { } detail ? line.Title + " · " + detail : line.Title;
        }
    }

    /// <summary>
    /// 도구 결과 글의 끝부분 발췌(<see cref="AiToolResult.Output"/>: 실패했거나 오류처럼 보이는 결과만, 위키 실행). 받은 그대로라 가리는 대화면 자리표시가 남아 있다.
    /// 화면에만 보이고 어디로도 보내지 않는다. 없으면 null.
    /// </summary>
    public string? Output { get; init; }

    /// <summary>화면에 보일 발췌: <see cref="Vault"/> 가 발급한 자리표시만 되돌린 글.</summary>
    public string? DisplayOutput => Output is null ? null : Vault is { } vault ? vault.RestoreForDisplay(Output) : Output;

    /// <summary>
    /// 거부·실패 사유 문장(없으면 null). 게이트 사유가 없는 실패(위키 실행의 Bash 등)는 발췌에서 고른 오류 한 줄(<see cref="WikiRunDiagnosis.ErrorLine"/>)을 보인다.
    /// </summary>
    public string? Reason => ToolCardText.ReasonText(Note) ?? (Verdict == "실패" ? WikiRunDiagnosis.ErrorLine(DisplayOutput) : null);

    public bool HasReason => Reason is not null;

    /// <summary>펼침 칸: 도구 이름, 인자(가린 글 그대로 한 줄에 하나), 사유 코드 원문, 결과 발췌(<c>output:</c> 아래).</summary>
    public string Details
    {
        get
        {
            var parts = new List<string> { "tool: " + Name };
            if (!string.IsNullOrWhiteSpace(Arguments))
            {
                parts.Add(ToolCardText.Expand(DisplayArguments));
            }

            if (!string.IsNullOrWhiteSpace(Note))
            {
                parts.Add("reason: " + Note);
            }

            if (DisplayOutput is { Length: > 0 } output)
            {
                parts.Add("output:" + Environment.NewLine + output);
            }

            return string.Join(Environment.NewLine, parts);
        }
    }
}

/// <summary>
/// 도구 카드 묶음의 머리 줄(st-3): 「도구 N개 실행 · 합계 초 · 모두 허용」. 펼치면 아래에 카드 목록이 보인다.
/// 실행 중에는 펼친 채로 두고 차례가 끝나면 접는다. 카드는 <see cref="AiChatViewModel.Entries"/> 에 그대로 있고 <see cref="ChatToolEntry.Group"/> 으로 묶인다.
/// </summary>
public sealed record ChatToolGroupEntry(ChatToolGroup Group) : ChatEntry;

/// <summary>도구 카드 묶음의 상태(펼침·요약 글). 카드가 늘거나 끝날 때 대화 창 모델이 <see cref="Update"/> 로 다시 센다.</summary>
public sealed partial class ChatToolGroup : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool _isExpanded = true;

    /// <summary>머리 줄 오른쪽 글(펼친 채면 「접기」).</summary>
    public string ToggleText => IsExpanded ? "접기" : "펼치기";

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>머리 줄 앞 표식: 진행 중 …, 문제 없이 끝남 ✓, 문제가 있는 카드(<see cref="ChatToolEntry.HasProblem"/>)가 있으면 !, 사람을 기다리는 카드가 있으면 ….</summary>
    [ObservableProperty]
    private string _mark = "…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDoneMark), nameof(ShowProblemMark), nameof(ShowWaitingMark))]
    private bool _hasProblem;

    /// <summary>사람이 확인 카드의 단추를 눌러야 하는 호출이 있다: 묶음을 끝난 것(✓)으로 보이지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDoneMark), nameof(ShowWaitingMark))]
    private bool _isWaiting;

    /// <summary>묶음 안에 지금 실행 중인 카드가 있다(머리 줄 앞에 회전 표식을 보인다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDoneMark), nameof(ShowProblemMark), nameof(ShowWaitingMark))]
    private bool _isToolRunning;

    public bool ShowDoneMark => !IsToolRunning && !HasProblem && !IsWaiting;

    public bool ShowProblemMark => !IsToolRunning && HasProblem;

    public bool ShowWaitingMark => !IsToolRunning && !HasProblem && IsWaiting;

    internal void Update(IReadOnlyList<ChatToolEntry> cards)
    {
        var running = cards.Any(c => c.IsSpinning);
        var seconds = cards.Sum(c => c.Seconds);
        var parts = new List<string> { string.Create(CultureInfo.CurrentCulture, $"도구 {cards.Count}개 {(running ? "실행 중" : "실행")}") };
        if (seconds >= 0.1)
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"{seconds:0.0} 초"));
        }

        var done = cards.Where(c => c.Done).ToList();
        var counts = done.GroupBy(c => c.Verdict).Select(g => (Verdict: g.Key, Count: g.Count())).ToList();
        if (counts is [var only] && done.Count == cards.Count)
        {
            parts.Add("모두 " + only.Verdict);
        }
        else
        {
            parts.AddRange(counts.Select(c => string.Create(CultureInfo.CurrentCulture, $"{c.Verdict} {c.Count}")));
        }

        Summary = string.Join(" · ", parts);
        IsToolRunning = running;
        HasProblem = cards.Any(c => c.HasProblem);
        IsWaiting = cards.Any(c => c.IsWaiting);
        Mark = running ? "…" : HasProblem ? "!" : IsWaiting ? "…" : "✓";
    }
}

/// <summary>
/// 재작성 제안 카드(c6): 비교 창을 거절·닫기 한 뒤에도 대화 창에 남고 「다시 보기」 로 같은 비교 창을 다시 연다. 받아들인 제안은 「적용함」 과
/// 「비교 보기」(원본과 적용한 글을 보기만 하는 비교 창).
/// <see cref="Label"/>·<see cref="Summary"/> 는 AI 가 보낸 글 그대로다(가린 대화면 자리표시 그대로 — 되돌린 SQL 은 <see cref="Reopen"/> 안에만 있다).
/// </summary>
public sealed record ChatProposalEntry(string Label, string Summary, bool Applied) : ChatEntry
{
    /// <summary>벤치마크 경과 변화율(예 「−37%」). 벤치마크가 없으면 null 이고 카드에 안 보인다.</summary>
    public string? Change { get; init; }

    public bool HasChange => !string.IsNullOrEmpty(Change);

    /// <summary>제안의 기준을 알리는 한 줄(MyBatis 펼친 SQL 이면 「펼친 SQL 기준입니다. XML 은 바뀌지 않습니다.」). 없으면 null 이고 카드에 안 보인다.</summary>
    public string? Note { get; init; }

    public bool HasNote => !string.IsNullOrEmpty(Note);

    /// <summary>비교 창을 다시 연다. 받아들이면 true, 거절하면 false, 열지 못했으면(탭이 닫힘·문장이 바뀜) null.</summary>
    internal Func<Task<bool?>>? Reopen { get; init; }

    /// <summary>적용한 제안을 보기만 하는 비교 창(원본과 적용한 글)을 연다. 편집기 글은 바꾸지 않는다.</summary>
    internal Func<Task>? View { get; init; }

    public string Headline => "재작성 제안 · " + Label;

    public bool CanReview => !Applied;

    public bool CanView => Applied && View is not null;
}
