using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.ViewModels;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCopy;

/// <summary>
/// 규칙 편집 단계(1단계): 원본·대상 접속, 소유자, 기간, 읽기 일관성, 옵션, 테이블별 규칙. 기간은 상대값으로 저장하고
/// 작업을 열 때 오늘 날짜로 다시 계산한 날짜를 항상 화면에 보인다(설계 6.4).
/// </summary>
public sealed partial class RuleEditorViewModel : ViewModelBase
{
    private readonly DataCopyServices _services;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnsupportedPairNotice), nameof(HasUnsupportedPairNotice), nameof(ConcurrencyReason), nameof(HasConcurrencyReason))]
    private ConnectionOption? _source;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRecreate), nameof(AvailableActions), nameof(TargetReadOnlyNotice), nameof(HasTargetReadOnlyNotice),
        nameof(UnsupportedPairNotice), nameof(HasUnsupportedPairNotice))]
    private ConnectionOption? _target;

    [ObservableProperty]
    private string _sourceOwner = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText), nameof(IsCustomPeriod), nameof(HasPeriod))]
    private PeriodKindOption _periodChoice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText))]
    private DateTime? _customFrom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText))]
    private DateTime? _customTo;

    /// <summary>직접 지정의 끝 날짜를 어떻게 셀지(「미만」 또는 「끝 날짜 포함」). 새 작업과 예전 작업은 「미만」.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText))]
    private PeriodEndOption _periodEnd;

    /// <summary>전기일이 바뀌는 시각(0~23). DATE·TIMESTAMP 기간 열에만 쓴다. 0 = 자정.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText))]
    private int _dayStartHour;

    /// <summary>「모든 테이블을 같은 시점 기준으로 읽기」(설계 8.1). 새 작업은 켜져 있다.</summary>
    [ObservableProperty]
    private bool _consistentRead = true;

    [ObservableProperty]
    private int _batchSize = 5000;

    [ObservableProperty]
    private CommitMode _commit = CommitMode.PerTable;

    [ObservableProperty]
    private bool _disableTriggersByDefault;

    [ObservableProperty]
    private int _maxFailedRows = 100;

    [ObservableProperty]
    private long _sequenceGapConfirm = 10_000_000;

    /// <summary>테이블 안에서 원본 읽기와 대상 쓰기를 겹친다(결정 69, 기본 켬). 끄면 옛 동작(<see cref="CopyOptions.SerialReadWrite"/>).</summary>
    [ObservableProperty]
    private bool _overlapReadWrite = true;

    /// <summary>테이블당 대기 한도(분, 결정 73). 0 = 한도 없음.</summary>
    [ObservableProperty]
    private int _waitLimitMinutes;

    /// <summary>동시 테이블 수(PF2, 1~<see cref="CopyConcurrency.Max"/>). 1 = 한 테이블씩(작업 파일에 쓰지 않는다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConcurrencyReason), nameof(HasConcurrencyReason))]
    private int _concurrentTables = 1;

    /// <summary>
    /// 동시 테이블 수를 2 이상 골랐는데 지금 설정으로는 한 테이블씩 도는 이유(<see cref="CopyConcurrency.Effective"/>, 점검 전이라 작업 설정만 본다).
    /// 1 을 골랐거나 동시로 돌면 빈 글자. 같은 시점 읽기를 켠 채 동시로 돌면(PF2b) 시작 SCN 으로 읽는다는 안내.
    /// </summary>
    public string ConcurrencyReason
    {
        get
        {
            if (ConcurrentTables <= 1)
            {
                return string.Empty;
            }

            var probe = new CopyJob
            {
                Id = string.Empty,
                Name = string.Empty,
                Source = new ConnectionRef(string.Empty, string.Empty),
                Target = new ConnectionRef(string.Empty, string.Empty),
                SourceOwner = string.Empty,
                TargetOwner = string.Empty,
                MaskSalt = string.Empty,
                ConsistentRead = ConsistentRead,
                Options = new CopyOptions { Commit = Commit, ConcurrentTables = Math.Min(ConcurrentTables, CopyConcurrency.Max) },
            };
            var decision = CopyConcurrency.Effective(probe, report: null, Source?.Profile.Dbms ?? Dbms.Oracle);
            if (decision.ReadsAtPoint)
            {
                return DataCopyText.L(CopyConcurrency.ReadPointNote); // PF2b·PF2b2: 같은 시점 읽기를 켠 채 동시(Oracle 원본은 시작 SCN, Tibero 원본은 시작 TSN 으로 읽는다)
            }

            return decision.Tables > 1 || decision.Reason is null ? string.Empty : DataCopyText.L(decision.Reason);
        }
    }

    public bool HasConcurrencyReason => ConcurrencyReason.Length > 0;

    partial void OnConsistentReadChanged(bool value) => NotifyConcurrency();

    partial void OnCommitChanged(CommitMode value) => NotifyConcurrency();

    private void NotifyConcurrency()
    {
        OnPropertyChanged(nameof(ConcurrencyReason));
        OnPropertyChanged(nameof(HasConcurrencyReason));
    }

    [ObservableProperty]
    private TableRuleViewModel? _selectedRule;

    [ObservableProperty]
    private string _notice = string.Empty;

    private CopyJob? _loaded;

    public RuleEditorViewModel(DataCopyServices services)
    {
        _services = services;
        PeriodKinds =
        [
            new(PeriodKind.None, "기간 없음"),
            new(PeriodKind.LastWeek, "최근 1주"),
            new(PeriodKind.LastMonth, "최근 1달"),
            new(PeriodKind.Last3Months, "최근 3달"),
            new(PeriodKind.PreviousMonth, "지난달"),
            new(PeriodKind.Custom, "직접 지정"),
        ];
        _periodChoice = PeriodKinds[0];
        PeriodEnds = [new(false, "미만"), new(true, "끝 날짜 포함")];
        _periodEnd = PeriodEnds[0];
    }

    public IReadOnlyList<PeriodKindOption> PeriodKinds { get; }

    public IReadOnlyList<PeriodEndOption> PeriodEnds { get; }

    public ObservableCollection<ConnectionOption> SourceOptions { get; } = [];

    public ObservableCollection<ConnectionOption> TargetOptions { get; } = [];

    public ObservableCollection<TableRuleViewModel> Rules { get; } = [];

    public IReadOnlyList<RuleKind> RuleKinds { get; } = [RuleKind.All, RuleKind.Period, RuleKind.ParentKey, RuleKind.Custom, RuleKind.Exclude];

    public IReadOnlyList<CommitMode> CommitModes { get; } = [CommitMode.PerTable, CommitMode.PerBatch, CommitMode.AtEnd];

    public bool IsCustomPeriod => PeriodChoice.Kind == PeriodKind.Custom;

    public bool HasPeriod => PeriodChoice.Kind != PeriodKind.None;

    /// <summary>대상이 개발 접속일 때만 「테이블 다시 만들기」를 고를 수 있다(설계 6.2.3).</summary>
    public bool CanRecreate => Target is { } t && CopyTargetGuard.CanRecreate(t.Profile);

    /// <summary>고른 대상 접속이 읽기 전용이면 복사할 수 없다는 안내. 아니면 빈 글자.</summary>
    public string TargetReadOnlyNotice => Target is { Profile.ReadOnly: true } ? DataCopyText.ReadOnlyTarget : string.Empty;

    public bool HasTargetReadOnlyNotice => TargetReadOnlyNotice.Length > 0;

    /// <summary>
    /// 복사할 수 없는 DBMS 쌍이면 안내(xdb-copy D14). 같은 DBMS 끼리와, 교차 부품이 등록된 Oracle↔Tibero 는 허용한다.
    /// 한쪽을 안 골랐으면 빈 글자.
    /// </summary>
    public string UnsupportedPairNotice => Source is { } s && Target is { } t && !_services.IsPairSupported(s.Profile.Dbms, t.Profile.Dbms)
        ? DataCopyText.UnsupportedPair(DbmsAvailability.Label(s.Profile.Dbms), DbmsAvailability.Label(t.Profile.Dbms))
        : string.Empty;

    public bool HasUnsupportedPairNotice => UnsupportedPairNotice.Length > 0;

    public IReadOnlyList<TargetAction> AvailableActions =>
        CanRecreate
            ? [TargetAction.DeleteAllInsert, TargetAction.DeleteRangeInsert, TargetAction.AppendOnly, TargetAction.MergeByPk, TargetAction.Recreate]
            : [TargetAction.DeleteAllInsert, TargetAction.DeleteRangeInsert, TargetAction.AppendOnly, TargetAction.MergeByPk];

    /// <summary>오늘 날짜로 계산한 기간 범위 글자(예: <c>2026-10-07 ~ 2026-11-07</c>). 끝 날짜는 포함하지 않는다. 기간이 없으면 안내 글.</summary>
    public string PeriodText
    {
        get
        {
            var resolved = ResolvePeriod();
            return resolved is { From: { } from, To: { } to }
                ? string.Create(CultureInfo.InvariantCulture, $"{from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} 미만")
                : "기간 없음";
        }
    }

    public CopyPeriod Period => new(PeriodChoice.Kind, CustomFrom, CustomTo,
        PeriodChoice.Kind == PeriodKind.Custom && PeriodEnd.Inclusive,
        PeriodChoice.Kind == PeriodKind.None ? 0 : Math.Clamp(DayStartHour, 0, 23));

    public ResolvedPeriod ResolvePeriod() => PeriodCalculator.Resolve(Period, _services.Time.GetLocalNow().DateTime);

    /// <summary>접속 목록을 채운다. 대상 목록의 운영 접속은 선택할 수 없고 이유를 툴팁으로 보인다.</summary>
    public void SetConnections(IReadOnlyList<ConnectionProfile> profiles)
    {
        var keepSource = Source?.Profile;
        var keepTarget = Target?.Profile;
        SourceOptions.Clear();
        TargetOptions.Clear();
        foreach (var profile in profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            SourceOptions.Add(new ConnectionOption(profile, true, profile.ReadOnly ? "읽기 전용 접속" : null));
            var allowed = CopyTargetGuard.IsAllowedTarget(profile);
            TargetOptions.Add(new ConnectionOption(profile, allowed, allowed ? (profile.ReadOnly ? DataCopyText.ReadOnlyTarget : null) : DataCopyText.ProductionTarget));
        }

        // 목록을 다시 채워도 고른 접속은 같은 접속으로 이어 둔다(목록을 비우면 선택이 풀리기 때문).
        Source = keepSource is null ? null : SourceOptions.FirstOrDefault(o => o.Profile.Id == keepSource.Id && o.Profile.Name == keepSource.Name);
        Target = keepTarget is null ? null : TargetOptions.FirstOrDefault(o => o.Profile.Id == keepTarget.Id && o.Profile.Name == keepTarget.Name);
    }

    /// <summary>
    /// 저장된 작업을 편집 화면에 올린다. 접속은 호출한 쪽이 다시 이은 결과(<paramref name="source"/>·<paramref name="target"/>)를 받는다.
    /// 다시 이은 대상이 없으면(운영 차단 포함) 대상을 비우고 알림을 남긴다.
    /// </summary>
    public void Load(CopyJob job, ConnectionProfile? source, ConnectionProfile? target, string notice = "")
    {
        ArgumentNullException.ThrowIfNull(job);
        _loaded = job;
        _provisionalTargetOwner = null;
        Name = job.Name;
        Source = source is null ? null : SourceOptions.FirstOrDefault(o => o.Profile.Id == source.Id && o.Profile.Name == source.Name);
        Target = target is null ? null : TargetOptions.FirstOrDefault(o => o.Profile.Id == target.Id && o.Profile.Name == target.Name);
        _loading = true;
        try
        {
            SourceOwner = job.SourceOwner;
            TargetOwner = job.TargetOwner;
        }
        finally
        {
            _loading = false;
        }

        PeriodChoice = PeriodKinds.First(k => k.Kind == job.Period.Kind);
        CustomFrom = job.Period.From;
        CustomTo = job.Period.To;
        PeriodEnd = PeriodEnds.First(e => e.Inclusive == job.Period.EndInclusive);
        DayStartHour = Math.Clamp(job.Period.DayStartHour, 0, 23);
        ConsistentRead = job.ConsistentRead;
        BatchSize = job.Options.BatchSize;
        Commit = job.Options.Commit;
        DisableTriggersByDefault = job.Options.DisableTriggersByDefault;
        MaxFailedRows = job.Options.MaxFailedRows;
        SequenceGapConfirm = job.Options.SequenceGapConfirm;
        OverlapReadWrite = !job.Options.SerialReadWrite;
        WaitLimitMinutes = Math.Max(0, job.Options.WaitLimitMinutes);
        ConcurrentTables = CopyConcurrency.Requested(job.Options);
        Rules.Clear();
        // 규칙마다 실제 계정을 풀어 둔다(비어 있던 계정 = 작업 기본 계정). 저장할 때는 늘 계정을 적어 저장한다.
        // 「기본을 따름」: 원본 계정이 비었거나 작업 기본 원본 계정이면 따르고, 대상 계정이 비었거나 그 규칙의 기본 대상(MapTarget)이면 따른다.
        _removedOrigins.Clear();
        foreach (var rule in job.Tables)
        {
            var ruleSource = CopyOwners.Source(job, rule);
            var vm = new TableRuleViewModel(rule, ruleSource, CopyOwners.Target(job, rule))
            {
                Origin = rule,
                SessionUser = TargetSessionUser,
                FollowsDefaultSource = string.IsNullOrEmpty(rule.SourceOwner) || string.Equals(rule.SourceOwner, job.SourceOwner, StringComparison.Ordinal),
                FollowsDefaultTarget = string.IsNullOrEmpty(rule.TargetOwner) || string.Equals(rule.TargetOwner, CopyOwners.MapTarget(job, ruleSource), StringComparison.Ordinal),
            };
            vm.DefaultTarget = DefaultTargetFor(vm); // 대상 계정은 저장된 글자 그대로 둔다
            vm.RestoreOverrides(job.TableDefaults is null ? RuleOverrides.All : rule.Overrides); // 옛 파일: 모든 테이블을 따로 바꾼 것으로 연다(저장된 값이 그대로)
            Rules.Add(vm);
        }

        _legacyTableDefaults = job.TableDefaults is null;
        SetTableDefaults(job.TableDefaults ?? InitialTableDefaults);

        SelectedRule = Rules.FirstOrDefault();
        Variables.Clear();
        foreach (var variable in job.Variables)
        {
            Variables.Add(new CopyVariableViewModel(variable));
        }

        Notice = notice;
        OnPropertyChanged(nameof(PeriodText));
    }

    /// <summary>작업 변수(조건에서 <c>:이름</c> 으로 쓴다).</summary>
    public ObservableCollection<CopyVariableViewModel> Variables { get; } = [];

    /// <summary>빈 변수 한 줄을 더한다.</summary>
    public CopyVariableViewModel AddVariable()
    {
        var variable = new CopyVariableViewModel();
        Variables.Add(variable);
        return variable;
    }

    public void RemoveVariable(CopyVariableViewModel variable) => Variables.Remove(variable);

    /// <summary>화면에 없는 필드(마지막 실행·식별자 등)의 기준 작업을 바꾼다. 실행·이름 바꾸기 뒤 옛 값으로 덮어쓰지 않게 한다.</summary>
    /// <remarks>
    /// 새 기준 작업의 규칙이 이 화면이 만든 규칙(<see cref="TableRuleViewModel.LastBuilt"/>)이면 줄마다 그 규칙을 <see cref="TableRuleViewModel.Origin"/> 으로
    /// 다시 잇는다(그래야 다음 저장이 시퀀스 연결을 그 규칙의 새 키로 잇는다).
    /// </remarks>
    public void UpdateBase(CopyJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _loaded = job;
        var tables = new HashSet<TableRule>(job.Tables, ReferenceEqualityComparer.Instance);
        foreach (var rule in Rules)
        {
            if (rule.LastBuilt is { } built && tables.Contains(built))
            {
                rule.Origin = built;
            }
        }
    }

    // 지운 규칙(불러온 작업의 규칙). 그 규칙의 시퀀스 연결도 저장할 때 지운다.
    private readonly HashSet<TableRule> _removedOrigins = new(ReferenceEqualityComparer.Instance);

    /// <summary>화면의 값을 작업 모델로 만든다. 접속 참조는 이름과 사용자명, 이 PC 의 ID 는 힌트로만 담는다(설계 6.3).</summary>
    public CopyJob BuildJob()
    {
        var baseJob = _loaded ?? throw new InvalidOperationException("불러온 작업이 없다.");
        var sourceOwner = SourceOwner;
        var targetOwner = string.IsNullOrWhiteSpace(TargetOwner) ? SourceOwner : TargetOwner;
        var defaults = baseJob with { SourceOwner = sourceOwner, TargetOwner = targetOwner };

        // 전체 기본값이 없던 옛 작업은 전체 값도 테이블별 표시도 건드리지 않은 동안 옛 형식 그대로 둔다(모든 테이블이 따로 바꾼 것이라 값이 같다).
        var legacy = _legacyTableDefaults && CurrentTableDefaults == InitialTableDefaults && Rules.All(r => r.Overrides == RuleOverrides.All);

        // 규칙마다 계정을 적어 저장한다(묶음 B 설계 1장): 비었으면 기본 원본 계정, 대상이 비었으면 그 규칙의 기본 대상(화면에 흐린 글자로 보인 계정).
        TableRule Explicit(TableRuleViewModel vm)
        {
            var rule = vm.ToRule();
            var source = rule.SourceOwner ?? sourceOwner;
            var target = rule.TargetOwner ?? (vm.DefaultTarget.Length > 0 ? vm.DefaultTarget : CopyOwners.MapTarget(defaults, source));
            var built = rule with { SourceOwner = source, TargetOwner = target };
            if (legacy)
            {
                built = built with { Overrides = RuleOverrides.None }; // 옛 형식 그대로 다시 쓴다(열기만 한 작업이 바뀐 것으로 보이지 않게)
            }

            vm.LastBuilt = built;
            return built;
        }

        var pairs = Rules.Select(vm => (Vm: vm, Rule: Explicit(vm))).ToList();
        var tables = pairs.Select(p => p.Rule).ToList();
        var job = defaults with { Tables = tables };

        // 시퀀스 연결의 표는 규칙 키다. 기본 계정을 바꿔 키가 달라진 규칙은 새 키로 잇고, 시퀀스 계정이 그 표의 옛 대상 계정이면(예전 작업은
        // 작업 대상 계정을 적어 두었다) 새 대상 계정으로 함께 옮긴다. 지운 규칙의 시퀀스 연결은 함께 지운다(남기면 점검으로 넘어가지 못한다).
        var sequences = new List<SequenceRule>();
        foreach (var seq in baseJob.Sequences)
        {
            var before = CopyOwners.Find(baseJob, seq.Table);
            if (before is not null && pairs.FirstOrDefault(p => ReferenceEquals(p.Vm.Origin, before)) is { Vm: not null } now)
            {
                var owner = seq.Owner is { Length: > 0 } o && CopyOwners.SameOwner(o, CopyOwners.Target(baseJob, before))
                    ? CopyOwners.Target(job, now.Rule)
                    : seq.Owner;
                sequences.Add(seq with { Table = CopyOwners.Key(job, now.Rule), Owner = owner });
            }
            else if (before is null || !_removedOrigins.Contains(before))
            {
                sequences.Add(seq);
            }
        }
        return baseJob with
        {
            Name = Name,
            Source = Source is { } s ? new ConnectionRef(s.Profile.Name, s.Profile.User, s.Profile.Id) : baseJob.Source,
            Target = Target is { } t ? new ConnectionRef(t.Profile.Name, t.Profile.User, t.Profile.Id) : new ConnectionRef(string.Empty, string.Empty),
            SourceOwner = sourceOwner,
            TargetOwner = targetOwner,
            Period = Period,
            Tables = tables,
            Sequences = sequences,
            Variables = [.. Variables.Select(v => v.ToVariable())],
            TableDefaults = legacy ? null : CurrentTableDefaults,
            // 화면에 칸이 없는 옵션(예: NoLobPrefetch — 파일에서만 켬)은 불러온 값을 그대로 이어 쓴다. 새로 만들면 저장할 때 지워진다.
            Options = baseJob.Options with
            {
                BatchSize = BatchSize,
                Commit = Commit,
                DisableTriggersByDefault = DisableTriggersByDefault,
                MaxFailedRows = MaxFailedRows,
                SequenceGapConfirm = SequenceGapConfirm,
                SerialReadWrite = !OverlapReadWrite,
                WaitLimitMinutes = Math.Max(0, WaitLimitMinutes),
                ConcurrentTables = ConcurrentTables <= 1 ? null : Math.Min(ConcurrentTables, CopyConcurrency.Max), // 1 이면 파일에 쓰지 않는다
            },
            ConsistentRead = ConsistentRead,
        };
    }

    /// <summary>
    /// 점검으로 넘어가기 전 입력 확인. 문제가 있으면 그 이유 글자, 없으면 null.
    /// 대상이 운영 접속이면 여기서도 막는다(선택 목록·재연결·가져오기·실행기와 함께 네 곳 중 하나).
    /// </summary>
    public string? Validate()
    {
        if (Source is null)
        {
            return DataCopyText.SourceMissing;
        }

        if (Target is null)
        {
            return DataCopyText.TargetMissing;
        }

        // 지원하지 않는 DBMS 쌍은 세션을 열기 전에 이유를 알리고 막는다.
        if (UnsupportedPairNotice is { Length: > 0 } unsupportedPair)
        {
            return unsupportedPair;
        }

        if (!CopyTargetGuard.IsAllowedTarget(Target.Profile))
        {
            return DataCopyText.ProductionTarget;
        }

        // 읽기 전용 접속은 정책 관문이 모든 쓰기를 거부하므로, 사전 점검 전에 이유를 알리고 막는다.
        if (Target.Profile.ReadOnly)
        {
            return DataCopyText.ReadOnlyTarget;
        }

        // 규칙 사이 모순: 같은 원본 표를 두 번, 한 대상 표에 두 규칙.
        var job = _loaded is null ? null : BuildJob();
        if (job is not null && CopyOwners.Problems(job) is { Count: > 0 } problems)
        {
            return problems[0];
        }

        // 같은 접속에서 어떤 규칙이 쓰는(지우는) 대상 표가 어떤 규칙이 읽는 원본 표이면 원본 행을 지운다(표 단위, 규칙 사이까지 본다).
        if (job is not null && Source.Profile.Id == Target.Profile.Id && string.Equals(Source.Profile.Name, Target.Profile.Name, StringComparison.Ordinal)
            && CopyOwners.TargetsReadAsSource(job) is { Count: > 0 } overlaps)
        {
            return DataCopyText.SameSourceTables(overlaps.Select(o => o.Table));
        }

        // 「테이블 다시 만들기」는 개발 접속에서만 쓴다. 대상을 바꾸거나 가져온 작업에 남은 값은 여기서 막는다.
        if (!CopyTargetGuard.CanRecreate(Target.Profile) && Rules.FirstOrDefault(r => r.Kind != RuleKind.Exclude && r.Action == TargetAction.Recreate) is { } recreate)
        {
            return DataCopyText.RecreateNotAllowed(recreate.Table);
        }

        // 괄호 밖으로 빠져나가는 조건(주석·세미콜론 포함)은 대상 지우기 범위를 넓히므로 넘어가지 않는다.
        if (Rules.FirstOrDefault(r => r.Kind != RuleKind.Exclude && r.HasConditionError) is { } invalid)
        {
            return DataCopyText.InvalidCondition(invalid.Table, invalid.ConditionError!);
        }

        // 작업 변수: 이름·값이 바르고, 조건에 쓴 :이름 이 모두 변수(또는 :FROM_DT·:TO_DT)여야 한다.
        if (job is not null)
        {
            if (CopyVariables.Problems(job.Variables) is { Count: > 0 } variableProblems)
            {
                return variableProblems[0];
            }

            foreach (var rule in job.Tables.Where(r => r.Kind != RuleKind.Exclude))
            {
                var where = rule.Kind switch
                {
                    RuleKind.Custom => rule.CustomWhere,
                    RuleKind.Period => rule.ExtraWhere,
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(where) && CopyVariables.UnknownProblem(where, job.Variables) is { } unknown)
                {
                    return DataCopyText.InvalidCondition(rule.Table, unknown);
                }
            }
        }

        return Rules.Any(r => r.Kind != RuleKind.Exclude) ? null : DataCopyText.NoTables;
    }
}
