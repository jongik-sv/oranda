using System.Diagnostics;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 실행 하나의 상태(<see cref="RunState"/>): 세션·레인, 단계, 보고, 진행 알림, 실행 기록.
/// </summary>
public partial class CopyRunner
{
    private sealed class RunState
    {
        private readonly IProgress<CopyProgress>? _progress;
        private readonly object _reportGate = new();
        private readonly Dictionary<string, TableInfo> _sourceTables;
        private readonly Dictionary<string, TableInfo> _targetTables;

        // 동시 복사(PF2): 레인(세션 쌍)마다 따로인 것(세션·지금 표·단계·버린 세션)은 지금 흐름의 레인(_lane)에 두고, 없으면(첫 레인·한 테이블씩) 주 값을 쓴다.
        // 레인 흐름은 시작할 때 UseLane 으로 자기 레인을 건다(AsyncLocal: 그 흐름과 그 흐름이 띄운 읽기·감시 작업에만 보인다). 나머지는 모두 공유다.
        private readonly AsyncLocal<RunLane?> _lane = new();
        private readonly ISession _source;
        private readonly ISession _target;
        private string _phase = PhaseStart;
        private string? _table;
        private volatile bool _aborted;
        private bool _sourceAbandoned;
        private bool _targetAbandoned;

        public RunState(CopySessions sessions, CopyJob job, PrecheckReport report, ResolvedPeriod period,
                        IReadOnlySet<string> preConfirmed, IProgress<CopyProgress>? progress)
        {
            _source = sessions.Source;
            _target = sessions.Target;
            External = sessions.ExternalLoad;
            Job = job;
            Report = report;
            _progress = progress;
            _sourceTables = report.Order.ToDictionary(p => CopyOwners.Key(job, p.Rule), p => p.Source, StringComparer.Ordinal);
            _targetTables = report.Order.ToDictionary(p => CopyOwners.Key(job, p.Rule), p => p.Target, StringComparer.Ordinal);
            Builder = new CopySqlBuilder(job, period, _sourceTables, _targetTables, FreshKeys(job, report));
            HistoryOptions = new ExecutionOptions { Source = HistorySource.DataCopy, PreConfirmed = preConfirmed };
            BulkOptions = new ExecutionOptions { Source = HistorySource.DataCopy, SkipHistory = true, PreConfirmed = preConfirmed };
            Notices = new NoticeList(text => Log(text, CopyLogKind.Warning));
        }

        /// <summary>오래된 외부 도구 임시 폴더를 이 실행에서 지웠는가(1 = 지움, 레인 여럿이 함께 본다).</summary>
        public int ExternalStaleCleaned;

        /// <summary>이 실행의 짧은 식별자(외부 도구 임시 폴더 이름).</summary>
        public string RunId { get; } = Guid.NewGuid().ToString("N")[..12];

        /// <summary>외부 적재 도구 준비물(<see cref="CopySessions.ExternalLoad"/>). null = 쓸 수 없음.</summary>
        public ExternalLoad.CopyExternalLoad? External { get; }

        /// <summary>원본 세션(지금 흐름이 레인이면 그 레인의 원본).</summary>
        public ISession Source => _lane.Value?.Source ?? _source;

        /// <summary>대상 세션(지금 흐름이 레인이면 그 레인의 대상).</summary>
        public ISession Target => _lane.Value?.Target ?? _target;

        /// <summary>지금 흐름의 레인(첫 레인·레인 밖이면 null).</summary>
        public RunLane? CurrentLane => _lane.Value;

        /// <summary>둘째 레인부터(<see cref="CopySessions.Workers"/>로 연 쌍). 첫 레인은 주 쌍이라 여기 없다. 한 테이블씩이면 비었다.</summary>
        public List<RunLane> Workers { get; } = [];

        /// <summary>동시 테이블 수(레인 수). 1 이면 예전처럼 한 테이블씩.</summary>
        public int LaneCount { get; set; } = 1;

        /// <summary>레인이 도는 중(<see cref="CopyRunner.LoadInLanesAsync"/>). 이때만 다른 레인의 전체 중단을 배치마다 본다.</summary>
        public bool InLanes { get; set; }

        /// <summary>둘째 레인부터 가운데 대상 트랜잭션을 끝내지 못한 것이 있다(<see cref="CopyRunner.FinishLanesAsync"/>). 마무리가 다시 켜기·되살리기를 하지 않는다.</summary>
        public bool LaneLeftOpen { get; set; }

        /// <summary>이 흐름(과 그 흐름이 띄우는 작업)을 <paramref name="lane"/> 의 세션으로 돌린다. 부른 비동기 메서드가 끝나면 원래대로 돌아간다.</summary>
        public void UseLane(RunLane lane) => _lane.Value = lane;

        public CopyJob Job { get; }

        public PrecheckReport Report { get; }

        public CopySqlBuilder Builder { get; }

        /// <summary>DELETE·ALTER: 이력에 남긴다.</summary>
        public ExecutionOptions HistoryOptions { get; }

        /// <summary>조회·배치 INSERT·MERGE·트랜잭션 제어: 이력에 남기지 않는다.</summary>
        public ExecutionOptions BulkOptions { get; }

        public ICopyRunRecord? Record { get; set; }

        public DateTimeOffset ReadStartedAt { get; set; } = DateTimeOffset.Now;

        /// <summary>같은 시점 읽기로 동시에 복사할 때(PF2b) 모든 테이블을 읽는 원본 시점(<see cref="CopyRunner.CaptureReadPointAsync"/>). 아니면 null.</summary>
        public CopyReadPoint? ReadPoint { get; set; }

        public Dictionary<string, TableState> Tables { get; } = new(StringComparer.Ordinal);

        public List<DisabledObject> Disabled { get; } = [];

        /// <summary>이번 실행이 표보다 먼저 만들려 한 시퀀스(대상 소유자·이름 → 상태, CopyRunner.CreateSequences.cs).</summary>
        public Dictionary<(string Owner, string Name), CreatedSequence> Sequences { get; } = [];

        /// <summary>끈 객체의 진행을 보인 규칙 키(다시 켤 때도 같은 줄에 보인다).</summary>
        public Dictionary<DisabledObject, string> DisabledKeys { get; } = [];

        public List<FailedRow> FailedRows { get; } = [];

        /// <summary>알림. 더할 때마다 작업 로그에도 한 줄 남긴다.</summary>
        public NoticeList Notices { get; }

        /// <summary>지금 단계(마지막 진행 보고의 단계). 작업 로그 줄의 단계 칸. 레인이면 그 레인의 것.</summary>
        public string CurrentPhase
        {
            get => _lane.Value is { } lane ? lane.Phase : _phase;
            private set
            {
                if (_lane.Value is { } lane)
                {
                    lane.Phase = value;
                }
                else
                {
                    _phase = value;
                }
            }
        }

        /// <summary>지금 표(마지막 진행 보고의 규칙 키). 작업 로그 줄의 표 칸. 레인이면 그 레인의 것.</summary>
        public string? CurrentTable
        {
            get => _lane.Value is { } lane ? lane.Table : _table;
            private set
            {
                if (_lane.Value is { } lane)
                {
                    lane.Table = value;
                }
                else
                {
                    _table = value;
                }
            }
        }

        /// <summary>실행 전체에 걸린 시간.</summary>
        public Stopwatch Clock { get; } = Stopwatch.StartNew();

        /// <summary>전체를 멈춤(끄기 실패·ORA-01555·원본 준비 실패). 중지(<see cref="Stopped"/>)와 달리 결과는 실패다.</summary>
        public bool Aborted => _aborted;

        public bool Stopped { get; set; }

        public bool CommitFailed { get; set; }

        public bool RolledBackAll { get; set; }

        /// <summary>「실패 행만 다시 넣기」 실행.</summary>
        public bool IsRetry { get; set; }

        /// <summary>「실패 행만 다시 넣기」의 입력 행. 확정되지 않은 표의 행은 끝낼 때 그대로 결과에 돌려준다.</summary>
        public IReadOnlyList<FailedRow> RetryInputs { get; set; } = [];

        /// <summary>끈 트리거·FK 중 다시 켜지 못한 것이 있음. 결과는 실패다(꺼진 채 남은 것을 사용자가 알아야 한다, 설계 4장).</summary>
        public bool EnableFailed { get; set; }

        /// <summary>다시 만든 표의 트리거·권한·참조 FK 중 되살리지 못한 것이 있음. 결과는 실패다(사라진 객체를 사용자가 알아야 한다).</summary>
        public bool RestoreFailed { get; set; }

        /// <summary>대상 정리(DELETE) 뒤 커밋이 한 번이라도 성공함(다른 표의 DELETE 도 확정됨).</summary>
        public bool DeletesPersisted { get; set; }

        /// <summary>끝낼 때 대상 트랜잭션을 롤백으로 끝냈다(커밋하지 않은 적재가 모두 되돌아갔다).</summary>
        public bool TargetRolledBack { get; set; }

        /// <summary>
        /// 원본 명령이 취소에도 돌아오지 않아 원본 세션을 더 쓰지 않는다(<see cref="CopyRunner.AbandonStuckAsync"/>). Core 는 세션을 새로 열 수 없어 실행을 멈춘다.
        /// </summary>
        public bool SourceAbandoned
        {
            // 레인이면 그 레인의 원본이다.
            get => _lane.Value is { } lane ? lane.SourceAbandoned : _sourceAbandoned;
            set
            {
                if (_lane.Value is { } lane)
                {
                    lane.SourceAbandoned = value;
                }
                else
                {
                    _sourceAbandoned = value;
                }
            }
        }

        /// <summary>
        /// 대상 명령이 취소에도 돌아오지 않아 대상 세션을 더 쓰지 않는다(마무리의 커밋·롤백·다시 켜기·건수 비교를 보내지 않는다). 레인이면 그 레인의 대상이다
        /// (레인 마무리가 그 레인을 끝내지 못하면 주 값도 켠다: 남은 트랜잭션이 다시 켜기를 막는다).
        /// </summary>
        public bool TargetAbandoned
        {
            get => _lane.Value is { } lane ? lane.TargetAbandoned : _targetAbandoned;
            set
            {
                if (_lane.Value is { } lane)
                {
                    lane.TargetAbandoned = value;
                }
                else
                {
                    _targetAbandoned = value;
                }
            }
        }

        /// <summary>대상 쪽 대기 원인 감시(WH1). 앱이 감시 세션 여는 길을 주지 않았으면 null.</summary>
        public CopyWaitProbe? WaitProbe { get; set; }

        /// <summary>규칙 키.</summary>
        public string Key(CopyTablePlan plan) => CopyOwners.Key(Job, plan.Rule);

        public TableState Table(CopyTablePlan plan)
        {
            var key = Key(plan);
            if (!Tables.TryGetValue(key, out var t))
            {
                t = new TableState(key, plan.Target.Table.Owner, plan.Rule.Table)
                {
                    Failed = message => Log(message, CopyLogKind.Error, key),
                };
                Tables[key] = t;
            }

            return t;
        }

        /// <summary>대상 계정·표로 이 실행의 표를 찾는다(대상 FK 의 자식·부모를 맞출 때). 없으면 null.</summary>
        public TableState? ByTarget(string owner, string table)
            => Tables.Values.FirstOrDefault(t => CopyOwners.SameOwner(t.Owner, owner)
                                                 && string.Equals(t.TableName, table, StringComparison.Ordinal));

        public void Abort(string? notice)
        {
            _aborted = true;
            if (notice is not null)
            {
                Notices.Add(notice);
            }
        }

        public void Progress(string table, long rows, long? estimated, string phase)
        {
            CurrentPhase = phase;
            CurrentTable = table;
            Send(new CopyProgress(table, rows, estimated, phase));
        }

        /// <summary>적재 진행: 읽은 수(<paramref name="rows"/>)와 넣은 수(<paramref name="written"/>)를 함께 보낸다.</summary>
        public void Progress(string table, long rows, long? estimated, string phase, long written)
        {
            CurrentPhase = phase;
            CurrentTable = table;
            Send(new CopyProgress(table, rows, estimated, phase) { Written = written });
        }

        /// <summary>
        /// 멈춤 표시(감시가 보낸다). 지금 표·단계(<see cref="CurrentTable"/>·<see cref="CurrentPhase"/>)를 바꾸지 않는다: 감시는 적재 흐름과 따로 돈다.
        /// <paramref name="waits"/> 가 비면 표시를 지운다.
        /// </summary>
        /// <param name="phase">진행 줄 단계(적재, 또는 대상 정리 DELETE 를 기다릴 때 대상 정리).</param>
        public void ReportWaits(string table, long rows, long? estimated, long written, IReadOnlyList<CopyWait> waits, string phase = PhaseLoad) =>
            Send(new CopyProgress(table, rows, estimated, phase) { Written = written, Waits = waits });

        /// <summary>
        /// 테이블 적재 끝 알림(<see cref="PhaseLoadEnd"/>). 지금 표·단계를 바꾸지 않는다(뒤따르는 로그 줄의 단계 이름이 달라지지 않게).
        /// </summary>
        public void ReportLoadEnd(string table, long rows, long written) =>
            Send(new CopyProgress(table, rows, rows, PhaseLoadEnd) { Written = written });

        /// <summary>진행·로그 보고는 한 번에 하나씩(적재 흐름·멈춤 감시가 서로 다른 스레드에서 보낼 수 있다).</summary>
        private void Send(CopyProgress p)
        {
            if (_progress is null)
            {
                return;
            }

            lock (_reportGate)
            {
                _progress.Report(p);
            }
        }

        /// <summary>단계를 바꾼다(표와 상관없는 단계: 시작·원본 준비·마무리). 진행 줄은 보내지 않는다.</summary>
        public void Enter(string phase)
        {
            CurrentPhase = phase;
            CurrentTable = null;
        }

        /// <summary>작업 로그 한 줄. 표·단계를 주지 않으면 지금 표·단계다. 행 값·비밀은 넣지 않는다(부르는 쪽 책임).</summary>
        public void Log(string text, CopyLogKind kind = CopyLogKind.Info, string? table = null, string? phase = null) =>
            Send(CopyProgress.ForLog(new CopyLogEntry(DateTimeOffset.Now, phase ?? CurrentPhase, table ?? CurrentTable, text, kind)));

        /// <summary>보낸 문장 한 줄(원본·대상, 바인드 요약).</summary>
        public void LogStatement(ISession session, string sql, IReadOnlyDictionary<string, BindValue>? binds = null) =>
            Log(CopyLogText.Statement(SideOf(session), sql, binds), CopyLogKind.Statement);

        /// <summary>문장 줄의 쪽 글. 원본 세션 집합(주 원본·레인 원본) 가운데 하나면 「원본」, 아니면 「대상」.</summary>
        public string SideOf(ISession session) =>
            ReferenceEquals(session, _source) || ReferenceEquals(session, Source) || Workers.Exists(w => ReferenceEquals(w.Source, session)) ? "원본" : "대상";

        /// <summary>동시 복사 단계 알림(<see cref="CopyProgress.Stage"/>): 화면 상태 글.</summary>
        public void ReportStage(CopyStage stage) => Send(new CopyProgress(string.Empty, 0, null, PhaseLoad) { Stage = stage });

        /// <summary>
        /// 대상 문장 결과를 받는다. 성공이면 true. 중지로 취소됐으면 중지 예외를 올리고, 정책 거부·확인 거절·실패면 표를 실패로 둔다(예외로 던지지 않는다).
        /// </summary>
        public static bool Accept(BulkResult r, TableState table, string what, CancellationToken ct)
        {
            if (r.Status == ExecutionStatus.Succeeded)
            {
                return true;
            }

            if (r.Status == ExecutionStatus.Cancelled && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }

            table.Fail(what + ": " + Describe(r));
            return false;
        }

        public CopyOutcome Outcome(bool faulted)
        {
            // 다시 켜지 못한 트리거·FK 가 있으면 중지했더라도 실패다(꺼진 채 남은 것을 결과에서 알아야 한다).
            if (EnableFailed || RestoreFailed)
            {
                return CopyOutcome.Failed;
            }

            if (Stopped)
            {
                return CopyOutcome.Stopped;
            }

            var results = Tables.Values.Select(t => t.ToResult().Outcome).ToList();
            if (faulted || Aborted || CommitFailed || RolledBackAll || EnableFailed || (results.Count > 0 && results.All(o => o == CopyOutcome.Failed)))
            {
                return CopyOutcome.Failed;
            }

            return results.Any(o => o is CopyOutcome.Failed or CopyOutcome.PartiallyFailed) ? CopyOutcome.PartiallyFailed : CopyOutcome.Succeeded;
        }

        public CopyRunResult Result() =>
            new(Outcome(faulted: false), [.. Tables.Values.Select(t => t.ToResult())], [.. FailedRows], [.. Notices], ReadStartedAt)
            {
                // 버린 세션은 앱이 닫고 새로 연다(리뷰 PF1-3).
                SourceAbandoned = SourceAbandoned,
                TargetAbandoned = TargetAbandoned,
                ReadPoint = ReadPoint?.Text,
            };
    }
}
