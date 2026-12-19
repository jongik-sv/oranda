using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.ViewModels;
using Oranda.Core.Execution;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

/// <summary>
/// 사전 점검 단계(2단계): 점검 결과, 대상에서 실행할 SQL 미리 보기, 선택지. 오류가 하나라도 있으면 「복사 실행」이 꺼진다.
/// 정책이 <c>Confirm</c> 을 내는 문장은 한 목록으로 보이고 실행할 때 <see cref="CopyDecisions.PreConfirmedSql"/> 로 넘긴다.
/// </summary>
public sealed partial class PrecheckViewModel(DataCopyServices services) : ViewModelBase
{
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(CanCancel), nameof(CanApplyFixes))]
    private bool _isRunning;

    /// <summary>
    /// 보이는 결과가 지금 규칙과 다르다(점검한 뒤 규칙 편집에서 고쳤다): 결과는 남기되 「복사 실행」·「선택한 것 처리」를 막고 다시 점검하게 한다.
    /// 창(<see cref="DataCopyViewModel"/>)이 규칙 지문을 점검 때와 비교해 정한다. 새 점검·결과 지우기에서 거짓으로 돌아간다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(CanApplyFixes), nameof(StaleText))]
    private bool _isStale;

    /// <summary>「선택한 것 처리」 뒤 한 줄 요약(「3건 처리 — 사전 점검을 다시 했습니다」). 새 점검을 시작하면 빈 글자.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFixSummary))]
    private string _fixSummary = string.Empty;

    /// <summary>마지막 점검을 마친 때(UTC). 결과가 없으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckedAgoText))]
    private DateTimeOffset? _checkedAt;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _notice = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(HasErrors), nameof(HasDenied), nameof(NeedsRetype), nameof(ScriptText))]
    private PrecheckReport? _report;

    /// <summary>DROP 문장을 확인하려고 다시 입력한 대상 접속 이름(목록 전체에 대한 확인 하나).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun), nameof(RetypeSatisfied), nameof(RetypeState))]
    private string _retypeInput = string.Empty;

    /// <summary>다시 입력할 대상 접속 이름(안내 글·입력 칸 흐린 글자에 보인다).</summary>
    public string RetypeTargetName => _targetName;

    /// <summary>다시 입력 칸 옆의 상태 글: 아직 안 맞으면 「복사 실행」이 꺼진 이유, 맞으면 확인됨.</summary>
    public string RetypeState => !NeedsRetype ? string.Empty
        : IsRetypeMatch() ? "확인했습니다. 「복사 실행」을 누를 수 있습니다."
        : $"「{_targetName}」 을(를) 입력하기 전에는 「복사 실행」을 누를 수 없습니다.";

    /// <summary>점검 결과 그리드에서 고른 항목(아래 상세 칸이 문장 전체와 고를 거리를 보인다).</summary>
    [ObservableProperty]
    private CheckItemViewModel? _selectedItem;

    /// <summary>SQL 미리 보기 그리드에서 고른 문장(아래 코드 칸이 문장 전체를 보인다).</summary>
    [ObservableProperty]
    private PreviewRowViewModel? _selectedPreview;

    public ObservableCollection<CheckItemViewModel> Items { get; } = [];

    public ObservableCollection<PreviewRowViewModel> Preview { get; } = [];

    /// <summary>작업에 이미 연결된 시퀀스 규칙. 체크를 끄면 연결이 풀린다.</summary>
    public ObservableCollection<SequenceLinkViewModel> LinkedSequences { get; } = [];

    public bool HasLinkedSequences => LinkedSequences.Count > 0;

    /// <summary>그 자리에서 고칠 수 있는 점검 항목(PC1). 점검 결과 순서(오류 → 확인 필요 → 통과) 그대로.</summary>
    public ObservableCollection<FixRowViewModel> Fixes { get; } = [];

    public bool HasFixes => Fixes.Count > 0;

    public bool HasFixSummary => FixSummary.Length > 0;

    /// <summary>고칠 것 목록 머리 글(「그 자리에서 고칠 수 있는 항목 3건 · 고른 것 1건」).</summary>
    public string FixHeaderText
    {
        get
        {
            var total = Fixes.Count.ToString(CultureInfo.InvariantCulture);
            var picked = Fixes.Count(f => f.IsSelected).ToString(CultureInfo.InvariantCulture);
            return LiteralTranslator.IsEnglish
                ? $"Fixable here: {total} · selected: {picked}"
                : $"그 자리에서 고칠 수 있는 항목 {total}건 · 고른 것 {picked}건";
        }
    }

    /// <summary>「선택한 것 처리」를 누를 수 있는지: 점검이 돌지 않고, 결과가 지금 규칙과 같으며, 고른 항목이 있을 때.</summary>
    public bool CanApplyFixes => !IsRunning && !IsStale && Report is not null && Fixes.Any(f => f.IsSelected);

    /// <summary>규칙을 고쳐 결과가 옛것일 때 보이는 글. 아니면 빈 글자.</summary>
    public string StaleText => IsStale ? DataCopyText.L(DataCopyText.PrecheckStale) : string.Empty;

    /// <summary>점검한 때를 「n분 전 점검」으로(결과가 없으면 빈 글자). 단계로 돌아올 때 <see cref="RefreshCheckedAgo"/> 로 다시 계산한다.</summary>
    public string CheckedAgoText
    {
        get
        {
            if (CheckedAt is not { } at)
            {
                return string.Empty;
            }

            var minutes = (int)Math.Max(0, Math.Floor((services.Time.GetUtcNow() - at).TotalMinutes));
            var english = LiteralTranslator.IsEnglish;
            var n = minutes.ToString(CultureInfo.InvariantCulture);
            var hours = (minutes / 60).ToString(CultureInfo.InvariantCulture);
            var rest = (minutes % 60).ToString(CultureInfo.InvariantCulture);
            return minutes switch
            {
                < 1 => english ? "checked just now" : "방금 점검",
                < 60 => english ? $"checked {n} min ago" : $"{n}분 전 점검",
                _ => english ? $"checked {hours} h {rest} min ago" : $"{hours}시간 {rest}분 전 점검",
            };
        }
    }

    /// <summary>「n분 전 점검」 글을 지금 시각으로 다시 계산한다.</summary>
    public void RefreshCheckedAgo() => OnPropertyChanged(nameof(CheckedAgoText));

    /// <summary>모든 처리 줄을 고른다(「모두 선택」).</summary>
    public void SelectAllFixes()
    {
        foreach (var fix in Fixes)
        {
            fix.IsSelected = true;
        }
    }

    /// <summary>모든 처리 줄의 선택을 푼다(「선택 해제」).</summary>
    public void ClearFixSelection()
    {
        foreach (var fix in Fixes)
        {
            fix.IsSelected = false;
        }
    }

    /// <summary>고른 처리 줄마다 고른 대안 하나(점검 결과 순서).</summary>
    public IReadOnlyList<CopyPrecheckFix> SelectedFixes() => [.. Fixes.Where(f => f.IsSelected).Select(f => f.Chosen.Fix)];

    // 다시 점검해도 남길 실행 결정(테이블·선택지). 결과를 지울 때 지금 고른 것을 받아 두고, 같은 작업을 다시 채울 때 되살린다. 다른 작업을 열면 지운다.
    private HashSet<(string? Table, CheckChoice Choice)>? _keptChoices;
    private string? _keptJobId;

    /// <summary>새 SQL 탭으로 열기(창이 연결한다). 연결이 없으면 아무 일도 하지 않는다.</summary>
    public Func<string, Task>? OpenInEditor { get; set; }

    /// <summary>SQL 스크립트로 저장(창이 파일 선택 뒤 쓰기를 연결한다).</summary>
    public Func<string, Task>? SaveScript { get; set; }

    public bool HasErrors => Report?.HasErrors ?? false;

    public bool HasDenied => Preview.Any(p => p.IsDenied);

    /// <summary>다시 입력이 필요한 문장(DROP 등)이 있는지.</summary>
    public bool NeedsRetype => Preview.Any(p => p.IsConfirm && p.Statement.RetypeText is not null);

    /// <summary>필요한 문장이 모두 그 글자를 입력했는지. 없으면 늘 참.</summary>
    public bool RetypeSatisfied => !NeedsRetype || IsRetypeMatch();

    /// <summary>
    /// 다시 입력하는 글자는 대상 접속 이름이다(설계 6.2.3: 한 번 입력하면 지울 테이블 목록 전체를 확인한 것으로 본다).
    /// 정책이 문장마다 내는 <c>RetypeText</c>(지울 테이블 이름)는 「다시 입력이 필요하다」는 표시로만 쓴다.
    /// 대소문자·앞뒤 공백은 가리지 않는다(SQL 실행 확인 창 <c>ExecutionDialogs.CanAccept</c> 와 같다).
    /// </summary>
    private bool IsRetypeMatch() =>
        !string.IsNullOrEmpty(_targetName) && string.Equals(_targetName.Trim(), RetypeInput.Trim(), StringComparison.OrdinalIgnoreCase);

    private string _targetName = string.Empty;

    public bool CanCancel => IsRunning;

    /// <summary>점검을 마쳤고 오류·거부된 문장이 없으며, DROP 확인이 끝났고, 점검한 뒤 규칙을 고치지 않았을 때만 실행할 수 있다.</summary>
    public bool CanRun => !IsRunning && !IsStale && Report is not null && !Report.HasErrors && !HasDenied && RetypeSatisfied;

    /// <summary>대상에서 실행할 문장과 원본 조회 조건을 한 스크립트로 만든다(원본 문장은 주석).</summary>
    public string ScriptText
    {
        get
        {
            var text = new StringBuilder();
            foreach (var row in Preview)
            {
                if (!row.IsTarget)
                {
                    text.Append("-- 원본 조회\n-- ").Append(row.Sql.ReplaceLineEndings("\n-- ")).Append("\n\n");
                    continue;
                }

                text.Append(row.Sql.TrimEnd().TrimEnd(';')).Append(";\n\n");
            }

            return text.ToString();
        }
    }

    public async Task RunAsync(CopySessions sessions, CopyJob job, ResolvedPeriod period, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(job);
        if (services.Precheck is not { } service)
        {
            Notice = DataCopyText.PrecheckMissing;
            return;
        }

        if (IsRunning)
        {
            return; // 점검이 이미 도는 중이면 겹쳐 시작하지 않는다
        }

        // 새 점검을 시작하면 이전 결과는 실행에 쓸 수 없다(점검이 실패·취소돼도 옛 결과로 실행하지 않는다).
        ClearResult();
        _targetName = sessions.Target.Profile.Name;
        OnPropertyChanged(nameof(RetypeTargetName));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cts = cts;
        IsRunning = true;
        Notice = string.Empty;
        FixSummary = string.Empty;
        ProgressText = "점검 중…";
        try
        {
            var report = await service.RunAsync(sessions, job, period, new UiProgress<string>(text => ProgressText = text), cts.Token).ConfigureAwait(true);
            Fill(job, report);
            ProgressText = report.HasErrors ? "오류가 있어 실행할 수 없습니다." : "점검을 마쳤습니다.";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "점검을 취소했습니다.";
            ClearResult();
        }
        catch (Exception e)
        {
            ClearResult();
            Notice = "사전 점검을 마치지 못했습니다: " + e.Message;
            ProgressText = Notice;
        }
        finally
        {
            _cts = null;
            IsRunning = false;
        }
    }

    /// <summary>점검 결과를 비운다(작업·접속이 바뀌어 옛 결과로 실행하면 안 될 때).</summary>
    public void Invalidate() => ClearResult();

    /// <summary>다른 작업을 열 때: 이전 점검 결과로 실행하지 않게 비운다.</summary>
    public void Reset()
    {
        Cancel();
        ClearResult();
        _keptChoices = null;
        _keptJobId = null;
        _picked = null;
        FixSummary = string.Empty;
        ProgressText = string.Empty;
        Notice = string.Empty;
    }

    private void ClearResult()
    {
        KeepChoices();
        Report = null;
        IsStale = false;
        CheckedAt = null;
        Fixes.Clear();
        OnPropertyChanged(nameof(HasFixes));
        OnPropertyChanged(nameof(FixHeaderText));
        OnPropertyChanged(nameof(CanApplyFixes));
        SelectedItem = null;
        SelectedPreview = null;
        Items.Clear();
        Preview.Clear();
        LinkedSequences.Clear();
        RetypeInput = string.Empty;
        OnPropertyChanged(nameof(HasLinkedSequences));
        OnPropertyChanged(nameof(HasDenied));
        OnPropertyChanged(nameof(NeedsRetype));
        OnPropertyChanged(nameof(RetypeSatisfied));
        OnPropertyChanged(nameof(RetypeState));
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(ScriptText));
    }

    // 지금 고른 실행 결정을 받아 둔다(결과가 비어 있으면 앞서 받아 둔 것을 그대로 둔다).
    private void KeepChoices()
    {
        if (Items.Count == 0 || _job is null)
        {
            return;
        }

        _keptJobId = _job.Id;
        _keptChoices = [.. Items.SelectMany(i => i.Choices).Where(c => c.IsVisible && c.IsChosen).Select(c => (c.Table, c.Choice))];
    }

    /// <summary>예상 건수 세기까지 포함한 점검을 멈춘다.</summary>
    public void Cancel() => _cts?.Cancel();

    // 마지막으로 고른 점검 항목(테이블·코드). 다시 점검하면 결과를 비운 뒤 새로 채우므로 고른 항목을 여기에 기억해 둔다. 다른 작업을 열면 지운다.
    private (string? Table, string Code, string Message)? _picked;

    partial void OnSelectedItemChanged(CheckItemViewModel? value)
    {
        if (value is not null)
        {
            _picked = (value.Table, value.Code, value.Message);
        }
    }

    private void Fill(CopyJob job, PrecheckReport report)
    {
        var previous = _picked;
        SelectedItem = null;
        SelectedPreview = null;
        Items.Clear();
        Preview.Clear();
        LinkedSequences.Clear();
        RetypeInput = string.Empty;
        foreach (var rule in job.Sequences)
        {
            LinkedSequences.Add(new SequenceLinkViewModel(rule, isLinked: true));
        }

        var kept = _keptChoices is not null && string.Equals(_keptJobId, job.Id, StringComparison.Ordinal) ? _keptChoices : null;
        _job = job;
        Fixes.Clear();
        var plans = PlansByKey(job, report);
        foreach (var item in report.Items.OrderBy(i => i.Level switch { CheckLevel.Error => 0, CheckLevel.Confirm => 1, _ => 2 }))
        {
            var choices = new List<CheckChoiceViewModel>();
            plans.TryGetValue(item.Table ?? string.Empty, out var plan);
            foreach (var choice in item.Choices)
            {
                var visible = choice switch
                {
                    CheckChoice.DisableTriggers => plan?.CanDisableTriggers == true,
                    CheckChoice.DisableForeignKeys => plan is { DisablableForeignKeys.Count: > 0 },
                    _ => true,
                };
                // 다시 점검한 결과면 앞서 고른 것을 되살린다(처리 적용·규칙 선택지로 다시 점검해도 트리거 끄기 등이 풀리지 않게). 처음이면 작업 기본값.
                var chosen = visible && (kept is not null
                    ? kept.Contains((item.Table, choice))
                    : choice == CheckChoice.DisableTriggers && job.Options.DisableTriggersByDefault);
                choices.Add(new CheckChoiceViewModel(choice, item.Table, visible, chosen));
            }

            var row = new CheckItemViewModel(item, choices, TableText(job, item.Table));
            if (item is { Code: "SequenceGap", Table: { } table, Column: { } column, Sequence: { } sequence })
            {
                row.SequenceLink = new SequenceLinkViewModel(new SequenceRule(sequence, table, column), isLinked: false);
            }

            Items.Add(row);
            if (row.Fix is { } fix)
            {
                fix.PropertyChanged += OnFixChanged;
                Fixes.Add(fix);
            }
        }

        foreach (var statement in report.Preview)
        {
            Preview.Add(new PreviewRowViewModel(statement));
        }

        // 다시 점검하면 같은 항목(테이블·코드·내용, 내용이 바뀌었으면 테이블·코드)을 다시 고르고, 처음이면 첫 「확인 필요」 항목(없으면 첫 항목)을 고른다: 고를 거리는 상세 칸에만 있다.
        SelectedItem = (previous is { } p
                ? Items.FirstOrDefault(i => i.Table == p.Table && i.Code == p.Code && i.Message == p.Message) ?? Items.FirstOrDefault(i => i.Table == p.Table && i.Code == p.Code)
                : null)
            ?? Items.FirstOrDefault(i => i.IsConfirm) ?? Items.FirstOrDefault();
        Report = report;
        CheckedAt = services.Time.GetUtcNow();
        OnPropertyChanged(nameof(HasFixes));
        OnPropertyChanged(nameof(FixHeaderText));
        OnPropertyChanged(nameof(CanApplyFixes));
        OnPropertyChanged(nameof(HasLinkedSequences));
        OnPropertyChanged(nameof(HasDenied));
        OnPropertyChanged(nameof(NeedsRetype));
        OnPropertyChanged(nameof(RetypeSatisfied));
        OnPropertyChanged(nameof(RetypeState));
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(ScriptText));
    }

    private void OnFixChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FixRowViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(CanApplyFixes));
            OnPropertyChanged(nameof(FixHeaderText));
        }
    }

    // 점검한 작업(점검 항목·건수 어림·트리거 끄기 결정의 표 이름은 규칙 키다).
    private CopyJob? _job;

    public async Task OpenScriptInEditorAsync()
    {
        if (OpenInEditor is { } open)
        {
            await open(ScriptText).ConfigureAwait(true);
        }
    }

    public async Task SaveScriptAsync()
    {
        if (SaveScript is { } save)
        {
            await save(ScriptText).ConfigureAwait(true);
        }
    }
}
