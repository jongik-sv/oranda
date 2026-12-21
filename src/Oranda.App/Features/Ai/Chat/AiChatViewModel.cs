using System;
using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.AiSetup.Contract;
using Oranda.App.Features.AiSetup.Entry;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// AI 대화 도구 창 최소판(시안 8): 도구 카드가 진행하는 모습, 멈춤, 이어 말하기 입력. 대화 기록은 저장하지 않는다(창을 닫으면 사라진다).
/// 호출 쪽(튜닝 실행 흐름)이 <see cref="BeginTurn"/>·<see cref="AddToolCall"/>·<see cref="AddAssistantText"/>·<see cref="EndTurn"/> 을 UI 스레드에서 부른다.
/// 셸이 도구 창으로 만들 때는 매개변수 없는 생성자를 쓰고, 그 인스턴스가 <see cref="Current"/> 가 된다.
/// </summary>
[OrandaToolPanel("oranda.panel.aiChat", ToolPanelKind.Tool, DockLocation.Right, Order = 50)]
public sealed partial class AiChatViewModel : ToolPanelViewModelBase
{
    /// <summary>새 소식이 이만큼 없으면 오래 걸린다고 알린다.</summary>
    internal static readonly TimeSpan SlowAfter = TimeSpan.FromMinutes(1);

    /// <summary>도구가 실행 중일 때의 기준. 성능 비교처럼 오래 걸리는 도구가 있어 더 길다.</summary>
    internal static readonly TimeSpan SlowToolAfter = TimeSpan.FromMinutes(5);

    private DateTime _turnStart;
    private DateTime _lastEventUtc;
    private int _turnToolCount;
    private bool _writingAnswer;
    private bool _turnStopped;
    private bool _turnFailed;

    [ObservableProperty]
    private string _title = "대화";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(StopCommand), nameof(ReviewProposalCommand), nameof(ViewProposalCommand), nameof(SaveReportCommand), nameof(NewConversationCommand))]
    [NotifyPropertyChangedFor(nameof(CanType), nameof(CanSaveReport), nameof(CanAttach), nameof(CanPick), nameof(ShowProgressNormal), nameof(WikiChipEnabled), nameof(ModelChipEnabled))]
    private bool _isRunning;

    /// <summary>제안 비교 창을 다시 연 채다(그동안 다른 제안을 겹쳐 열지 않는다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReviewProposalCommand), nameof(ViewProposalCommand))]
    private bool _isReviewing;

    /// <summary>
    /// 지금 대화가 튜닝 대화다(<see cref="StartConversation"/> 이 불렸다). 튜닝 대화의 이어 말하기는 튜닝 규칙(구조 결과·제안·인덱스 후보)으로 가고,
    /// 아니면 처음부터 열려 있는 일반 대화로 간다(<see cref="StartNewConversation"/> 이 일반 대화로 되돌린다). 입력칸은 어느 쪽이든 열려 있다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStartHint))]
    [NotifyCanExecuteChangedFor(nameof(NewConversationCommand))]
    private bool _isTuning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _draft = string.Empty;

    /// <summary>떼어진 화면이 보던 세로 자리(맨 아래를 보고 있었으면 무한대). 배치를 다시 지어 새로 만들어진 화면이 이어받고 지운다.</summary>
    internal double? ScrollPlace { get; set; }

    /// <summary>진행 줄 글(실행 중에만 있다): 지금 무엇을 하는지.</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>진행 줄의 이번 차례 경과 시간.</summary>
    [ObservableProperty]
    private string _progressElapsed = string.Empty;

    /// <summary>새 소식이 오래 없다(진행 줄을 경고 색으로 보이고 멈춤을 안내한다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgressNormal))]
    private bool _isProgressSlow;

    /// <summary>끝난 차례의 결과 줄 글. 다음 차례가 시작될 때까지 남는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string _resultText = string.Empty;

    [ObservableProperty]
    private string _resultMark = string.Empty;

    [ObservableProperty]
    private bool _resultIsCompleted;

    [ObservableProperty]
    private bool _resultIsFailed;

    /// <summary>이미지 첨부 결과 안내(5장 초과·읽지 못함 등). 다음 첨부·빼기·보내기 때 지운다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachNotice))]
    private string? _attachNotice;

    /// <summary>지금 카드를 이어 붙일 도구 묶음(차례가 새로 시작되면 끊긴다).</summary>
    private ChatToolGroup? _openGroup;

    /// <summary>셸이 만든 대화 창 모델(튜닝 명령이 같은 창에 쓴다). 아직 만들어지지 않았으면 null.</summary>
    public static AiChatViewModel? Current { get; private set; }

    public AiChatViewModel()
    {
        Current = this;
        ProblemLog = new Oranda.App.Features.Ai.ProblemReport.ChatProblemLog(Entries, () => UtcNow());
        Attachments.CollectionChanged += (_, _) => OnAttachmentsChanged();
        FileAttachments.CollectionChanged += (_, _) => OnAttachmentsChanged();
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowStartHint));
            NewConversationCommand.NotifyCanExecuteChanged();
        };
    }

    public ObservableCollection<ChatEntry> Entries { get; } = [];

    /// <summary>다음 이어 말하기에 실을 이미지(입력칸 위에 보인다). 최대 <see cref="AiImageNormalizer.MaxCount"/> 장.</summary>
    public ObservableCollection<ChatImage> Attachments { get; } = [];

    /// <summary>다음 이어 말하기에 실을 파일(입력칸 위에 칩으로 보인다, 사용자 요청 2026-12-11). 최대 <see cref="AiFileReader.MaxCount"/> 개(이미지와 따로).</summary>
    public ObservableCollection<ChatFile> FileAttachments { get; } = [];

    /// <summary>
    /// 지금 설정(<c>ai</c> 섹션). 활성 프로필의 이미지 지원 판단과 제목 줄의 모델 이름에 쓴다. 셸이 대화 창을 만든 뒤 튜닝 시작 쪽이 연결하며,
    /// 연결이 없으면 모든 것을 허용으로 본다. <c>IAiDriver.Capabilities</c> 는 동기 속성이라 프로필별로 답하지 못해 쓰지 않는다.
    /// </summary>
    internal Func<AiSettings?> SettingsProvider { get; set; } = () => null;

    /// <summary>이미지 입구를 닫는 사유 글(활성 프로필이 이미지를 지원하지 않음). 열려 있으면 null. 지원 여부를 모르는(null) 프로필은 열어 둔다.</summary>
    public string? ImagesBlockedReason =>
        SettingsProvider() is { } settings && (AiActiveProfile.Find(settings) is { Kind: AiActiveKind.Profile, Profile.SupportsImages: false }
            or { Kind: AiActiveKind.SystemCli or AiActiveKind.SystemCliUnavailable, SystemCli.SupportsImages: false }
            or { Kind: AiActiveKind.CustomCli or AiActiveKind.CustomCliUnavailable }) // 기타 CLI 는 글만 주고받는다
            ? ImagesUnsupportedText
            : null;

    public const string ImagesUnsupportedText = "이 모델은 이미지 입력을 지원하지 않습니다. 설정에서 다른 프로필을 고르십시오.";

    /// <summary>입구(붙여 넣기·끌어 놓기·파일 선택)가 열려 있다.</summary>
    public bool ImagesAllowed => ImagesBlockedReason is null;

    /// <summary>
    /// AI 를 쓸 수 없는 원인을 돌려주는 쪽(없으면 null = 쓸 수 있음 또는 모름). 입력칸은 이 원인이 있어도 열려 있고, 원인을 입력칸 위에 보인다.
    /// 셸이 대화 창을 만든 뒤 튜닝 쪽 조립이 연결한다.
    /// </summary>
    internal Func<string?> UnavailableProvider { get; set; } = () => null;

    /// <summary>AI 를 쓸 수 없는 원인 글(드라이버 없음·모델 선택 안 함·프로필 없음 등). 쓸 수 있으면 null.</summary>
    public string? UnavailableReason => UnavailableProvider();

    public bool HasUnavailableReason => UnavailableReason is not null;

    /// <summary>
    /// 도우미를 연다(실패 띠 단추, 까닭 → 열었으면 true). 기본 = 앱의 <see cref="IAiSetupLauncher"/>(없으면 아무것도 안 함). 시험이 바꾼다.
    /// </summary>
    internal Func<Oranda.Core.Ai.Setup.AiSetupErrorKind?, Task<bool>> OpenSetup { get; set; } =
        reason => AiSetupOpener.OpenFromAppAsync(AiSetupEntry.FailureBand, reason);

    /// <summary>지금 설정의 실행 대상 종류(실패 띠 판단). 설정을 모르면 null.</summary>
    private AiActiveKind? ActiveKind => SettingsProvider() is { } settings ? AiActiveProfile.Find(settings).Kind : null;

    /// <summary>입력칸 위 원인 줄 옆에 「AI 연결 도우미 열기」 를 보인다(AI 모델 「선택 안 함」).</summary>
    public bool ShowsSetupForUnavailable => HasUnavailableReason && AiSetupOffer.ShouldOffer(errorCode: null, ActiveKind);

    /// <summary>실패 띠·원인 줄의 단추 글.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "화면 바인딩은 인스턴스 속성을 본다.")]
    public string SetupButtonText => AiSetupEntryText.OpenButton(AiSetupText.CurrentIsEnglish);

    /// <summary>
    /// 오류 코드가 도우미로 풀 수 있는 것이면(<see cref="AiSetupOffer.ShouldOffer"/>) 대화 끝에 실패 띠 한 줄을 더한다. 더했으면 true.
    /// </summary>
    public bool OfferSetup(string? errorCode)
    {
        if (!AiSetupOffer.ShouldOffer(errorCode, ActiveKind))
        {
            return false;
        }

        var english = AiSetupText.CurrentIsEnglish;
        Entries.Add(new ChatSetupEntry(AiSetupEntryText.BandHint(english), AiSetupEntryText.OpenButton(english), AiSetupOffer.ReasonFor(errorCode)));
        return true;
    }

    /// <summary>실패 띠·원인 줄의 「AI 연결 도우미 열기」.</summary>
    [RelayCommand]
    private async Task OpenSetupAsync(ChatSetupEntry? entry) => await OpenSetup(entry?.Reason).ConfigureAwait(true);

    /// <summary>입력칸 위 안내: 일반 대화 시작 전(줄이 하나도 없음)이고 AI 를 쓸 수 없는 원인도 없을 때 보인다.</summary>
    public bool ShowStartHint => !IsTuning && Entries.Count == 0 && !HasUnavailableReason;

    /// <summary>제목 줄 오른쪽의 모델 이름: 프로필 이름 또는 Claude Code. 설정을 모르면 빈 글.</summary>
    public string ModelLabel => SettingsProvider() is { } settings
        ? AiActiveProfile.Find(settings) switch
        {
            { Kind: AiActiveKind.Profile or AiActiveKind.ProfileInvalid, Profile: { } profile } => profile.Name,
            { Kind: AiActiveKind.ClaudeCode } => "Claude Code",
            { Kind: AiActiveKind.SystemCli or AiActiveKind.SystemCliUnavailable, SystemCli: { } cli } => cli.DisplayName,
            { Kind: AiActiveKind.CustomCli, CustomCli: { } custom } => custom.Name.Trim().Length > 0 ? custom.Name.Trim() : custom.Id,
            _ => string.Empty,
        }
        : string.Empty;

    /// <summary>더 붙일 수 있는 장수(입구가 읽을 파일 수를 미리 자르는 데 쓴다).</summary>
    public int RemainingSlots => Math.Max(0, AiImageNormalizer.MaxCount - Attachments.Count);

    public bool HasAttachments => Attachments.Count > 0;

    public bool HasFileAttachments => FileAttachments.Count > 0;

    /// <summary>파일을 더 붙일 수 있는 개수.</summary>
    public int RemainingFileSlots => Math.Max(0, AiFileReader.MaxCount - FileAttachments.Count);

    /// <summary>첨부 단추(파일 선택)를 쓸 수 있다: 입력이 열려 있고 이미지나 파일 중 하나라도 더 붙일 수 있다(파일은 모델의 이미지 지원과 무관하다).</summary>
    public bool CanPick => CanType && (CanAttach || FileAttachments.Count < AiFileReader.MaxCount);

    public bool HasAttachNotice => !string.IsNullOrEmpty(AttachNotice);

    /// <summary>이미지를 더 붙일 수 있다: 입력이 열려 있고 입구가 열려 있으며 장수가 남았다.</summary>
    public bool CanAttach => CanType && ImagesAllowed && Attachments.Count < AiImageNormalizer.MaxCount;

    /// <summary>입력칸 아래 상태 줄: 이미지를 붙였으면 「이미지 N장 · 최대 5장」. 실행 상태는 대화 끝의 진행 줄·결과 줄이 보인다.</summary>
    public string FooterText => string.Join(
        " · ",
        new[]
        {
            Attachments.Count > 0 ? AiFileText.F(AiFileText.FooterImages, Attachments.Count, AiImageNormalizer.MaxCount) : null,
            FileAttachments.Count > 0 ? AiFileText.F(AiFileText.Footer, FileAttachments.Count, AiFileReader.MaxCount) : null,
        }.Where(t => t is not null));

    public bool ShowProgressNormal => IsRunning && !IsProgressSlow;

    public bool HasResult => ResultText.Length > 0;

    /// <summary>지금 시각(시험에서 바꾼다).</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>설정이 바뀌었을 수 있다(프로필 교체 등): 입구·모델 이름·보내기 상태를 다시 계산한다.</summary>
    public void RefreshActiveModel()
    {
        OnPropertyChanged(nameof(ImagesBlockedReason));
        OnPropertyChanged(nameof(ImagesAllowed));
        OnPropertyChanged(nameof(ModelLabel));
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(HasUnavailableReason));
        OnPropertyChanged(nameof(ShowsSetupForUnavailable));
        OnPropertyChanged(nameof(ShowStartHint));
        RefreshWiki();
        RefreshModelChip();
        SendCommand.NotifyCanExecuteChanged();
    }

    /// <summary>입력 칸에 쓸 수 있다: 처음부터 열려 있고, 실행 중이 아니며 레포트를 저장하는 중도 아니다(저장 중에 보낸 글이 레포트와 어긋나지 않게).</summary>
    public bool CanType => !IsRunning && !_isSavingReport;

    /// <summary>이어 말하기를 보냈다(인수 = 보낸 글과 붙인 이미지). 호출 쪽이 같은 세션으로 다시 실행한다. 입력칸과 첨부는 이 사건 전에 비운다.</summary>
    public event EventHandler<ChatFollowUp>? FollowUpRequested;

    /// <summary>멈춤을 눌렀다.</summary>
    public event EventHandler? StopRequested;

    /// <summary>새 튜닝 대화를 연다(앞의 줄은 지운다).</summary>
    public void StartConversation(string title)
    {
        ResetConversation(title);
        IsTuning = true;
    }

    /// <summary>
    /// 튜닝 밖의 흐름이 새 대화를 연다(앞의 줄은 지운다). 이 대화의 이어 말하기·멈춤은 <paramref name="owner"/> 로 간다(튜닝·일반 대화 규칙을 타지 않는다).
    /// </summary>
    public void StartConversation(string title, IAiChatConversation owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ResetConversation(title);
        IsTuning = false;
        Owner = owner;
    }

    /// <summary>지금 대화를 가진 흐름(튜닝·일반 대화면 null). 새 대화가 열리면 놓는다.</summary>
    public IAiChatConversation? Owner { get; private set; }

    /// <summary>기능 카드를 대화 끝에 넣는다(<see cref="ChatCardEntry"/>).</summary>
    public void AddCard(object card)
    {
        ArgumentNullException.ThrowIfNull(card);
        Entries.Add(new ChatCardEntry(card));
    }

    /// <summary>
    /// 새 일반 대화로 되돌린다(앞의 줄·세션 이어받기 id·레포트 재료를 지운다). 일반 대화든 튜닝 대화든 쓸 수 있고, 실행 중이거나 레포트를 저장하는 중에는 쓰지 않는다.
    /// 입력칸에 쓰던 글과 붙인 이미지는 그대로 둔다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStartNew))]
    private void NewConversation() => StartNewConversation();

    private bool CanStartNew() => !IsRunning && !IsBusy && !_isSavingReport && (IsTuning || Entries.Count > 0 || ResumeId is not null);

    /// <summary>
    /// 대화 세대: 새 대화(<see cref="StartConversation"/>·<see cref="StartNewConversation"/>)나 이어받기 id 를 잊는 일(<see cref="ForgetResume"/>)마다 늘어난다.
    /// 보내기를 준비하거나 결과를 반영하는 흐름이 시작 때의 값을 기억했다가 끝에서 대조해, 그 사이 대화가 바뀌었으면 옛 대화의 요청·레포트 재료·줄이 새 대화에 섞이지 않게 한다.
    /// </summary>
    public int ConversationGeneration { get; private set; }

    /// <summary>
    /// 흐름이 보내기를 준비하거나(확인 창·감사) 튜닝 결과를 반영하는 중이다(실행 중이 아니어도). 이 동안 「새 대화」 는 쓸 수 없다.
    /// 흐름이 시작과 끝에서 켜고 끈다.
    /// </summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (_isBusy != value)
            {
                _isBusy = value;
                OnPropertyChanged();
                NewConversationCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool _isBusy;

    /// <summary>
    /// 흐름이 보내기 전에 정보를 읽는 중이다(기타 CLI 명령의 문맥 미리 읽기). 아직 실행(<see cref="IsRunning"/>)은 아니지만 「멈춤」 은 쓸 수 있다.
    /// 흐름이 읽기 시작과 끝에서 켜고 끈다.
    /// </summary>
    public bool IsPreparing
    {
        get => _isPreparing;
        set
        {
            if (_isPreparing != value)
            {
                _isPreparing = value;
                OnPropertyChanged();
                StopCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool _isPreparing;

    /// <summary>새 일반 대화로 되돌린다(<see cref="NewConversationCommand"/> 와 같다).</summary>
    public void StartNewConversation()
    {
        var draft = Draft;
        var attachments = Attachments.ToList();
        ResetConversation("대화");
        Draft = draft;
        foreach (var image in attachments)
        {
            Attachments.Add(image);
        }

        IsTuning = false;
    }

    private void ResetConversation(string title)
    {
        ConversationGeneration++;
        ForgetSurfaces();
        Owner = null; // 앞 대화를 가진 흐름은 새 대화의 이어 말하기를 받지 않는다
        Entries.Clear();
        ProblemLog.Clear(); // 앞 대화의 위키 차례 기록을 새 대화의 문제 보고서에 넣지 않게
        DisplayVault = null; // 앞 대화의 사전·단추를 새 대화의 글에 붙이지 않게
        SqlActions = null;
        SetReportSource(null); // 앞 대화의 결과로 새 대화의 레포트를 저장하지 않게
        ResumeId = null; // 앞 대화의 claude 세션을 새 대화가 이어 받지 않게
        Title = title;
        Draft = string.Empty;
        Attachments.Clear();
        FileAttachments.Clear();
        AttachNotice = null;
        _openGroup = null;
        IsRunning = false;
        ClearResult();
        RefreshProgress();
        OnPropertyChanged(nameof(ShowStartHint));
        NewConversationCommand.NotifyCanExecuteChanged();
    }
}
