using System.Diagnostics;
using Oranda.Core.Connection;
using Oranda.Core.Transfer.Copy.CrossDbms;

namespace Oranda.Core.Transfer.Copy;

public partial class CopyRunner
{
    // ---- 상태 ----

    /// <summary>교차 복사(원본·대상 DBMS 가 다름)의 두 DBMS 와 대상 값 코덱. 같은 DBMS 복사는 이것이 없다(값 변환을 거치지 않는다).</summary>
    private sealed record CrossSides(Dbms Source, Dbms Target, IBulkValueCodec TargetCodec);

    /// <summary>교차 복사에서 옮길 형식이 없어 뺀 열(<see cref="CrossColumnMapping.DropReason"/>).</summary>
    private sealed record DroppedColumn(string Name, string DataType, CrossDropReason Reason);

    /// <param name="name">규칙 키(결과·진행·실패 행·실행 기록의 표 이름).</param>
    /// <param name="owner">대상 계정.</param>
    /// <param name="table">대상 표 이름.</param>
    private sealed class TableState(string name, string owner, string table)
    {
        private readonly List<string> _messages = [];

        /// <summary>규칙 키.</summary>
        public string Name { get; } = name;

        /// <summary>대상 계정.</summary>
        public string Owner { get; } = owner;

        /// <summary>대상 표 이름.</summary>
        public string TableName { get; } = table;

        /// <summary>대상 표 <c>계정.표</c>(안내 글).</summary>
        public string TargetName => Owner + "." + TableName;

        public long SourceRows { get; set; }

        public long Loaded { get; set; }

        /// <summary>보낸 배치 수(작업 로그의 배치 번호).</summary>
        public int Batches { get; set; }

        public long TargetRows { get; set; } = -1;

        public int FailedRows { get; set; }

        /// <summary>확정(커밋)을 기다리는 실패 행.</summary>
        public List<FailedRow> PendingFailed { get; } = [];

        /// <summary>이 표의 적재가 커밋으로 확정됐다(실패 행을 결과에 넣었다).</summary>
        public bool Confirmed { get; set; }

        /// <summary>이 표의 적재를 되돌렸다(실패 행 목록을 비웠다).</summary>
        public bool WasRolledBack { get; private set; }

        /// <summary>적재를 되돌렸다: 실패 행은 「실패 행만 다시 넣기」에 쓸 수 없으므로 버리고, 다시 실행하라고 적는다.</summary>
        public void RolledBack()
        {
            if (!WasRolledBack && (PendingFailed.Count > 0 || FailedRows > 0))
            {
                Note("적재를 되돌려 확정되지 않은 실패 행을 버렸습니다. 「실패 행만 다시 넣기」 대신 다시 실행하세요.");
            }

            WasRolledBack = true;
            PendingFailed.Clear();
        }

        /// <summary>대상 정리(DELETE)를 했다. 다시 만든 표는 DROP 을 했다.</summary>
        public bool Deleted { get; set; }

        /// <summary>「테이블 다시 만들기」 표.</summary>
        public bool Recreate { get; set; }

        /// <summary>지우기 전에 받아 둔 트리거·권한·참조 FK.</summary>
        public PreservedDdl? Preserved { get; set; }

        /// <summary>DROP 이 성공했다(옛 표는 휴지통에 있다).</summary>
        public bool Dropped { get; set; }

        /// <summary>CREATE TABLE 이 성공했다(되살리기 대상).</summary>
        public bool Created { get; set; }

        /// <summary>지운 뒤 CREATE 가 실패해 옛 표를 휴지통에서 되살렸다(<see cref="Created"/> 는 거짓, 옛 표·데이터가 그대로 돌아왔다).</summary>
        public bool Flashbacked { get; set; }

        /// <summary>대상에 없던 표를 이번 실행이 만들었다(「없으면 만들기」, <see cref="Created"/> 도 참). 옛 표가 없으니 휴지통·보존 DDL 이 없다.</summary>
        public bool CreatedNew { get; set; }

        /// <summary>만들 표로 정해 CREATE 를 시도했다(<see cref="Created"/> 가 거짓이면 만들지 못했다 — 그 표는 대상 건수를 세지 않는다).</summary>
        public bool CreateRequested { get; set; }

        /// <summary>적재를 끝내지 못해 이번에 만든 표를 <c>DROP … PURGE</c> 로 지웠다(되살리기·건수 비교 대상이 아니다).</summary>
        public bool Purged { get; set; }

        /// <summary>CREATE 문장(FK 없음, 준비 단계에서 만든다).</summary>
        public IReadOnlyList<string> CreateDdl { get; set; } = [];

        /// <summary>새 표에 적재 뒤 보낼 PK·UK·인덱스 문장(PF4a, <see cref="CrossCreate.AfterLoad"/>).</summary>
        public IReadOnlyList<string> AfterLoadDdl { get; set; } = [];

        /// <summary>함께 다시 만드는 부모를 참조하는 원본 FK(부모 표, 문장). 모든 CREATE 뒤에 붙인다.</summary>
        public IReadOnlyList<(string Parent, string Ddl, string? Name)> JobForeignKeys { get; set; } = [];

        /// <summary>DROP 전 휴지통의 이 이름 표(BIN$…).</summary>
        public IReadOnlySet<string> BinBefore { get; set; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>이번 DROP 이 만든 휴지통 이름. <see cref="BinKnown"/> 인데 null 이면 영구 삭제됐다.</summary>
        public string? BinName { get; set; }

        /// <summary>DROP 뒤 휴지통을 확인했다.</summary>
        public bool BinKnown { get; set; }

        /// <summary>DROP 전에 떼어 낸 참조 FK(<see cref="PreservedDdl.ReferencingForeignKeys"/> 의 위치). 지우지 못한 표는 이것을 되붙인다.</summary>
        public List<int> DetachedReferencing { get; } = [];

        /// <summary>다시 넣기 커밋이 연결 끊김으로 실패했다(확정됐는지 모른다).</summary>
        public bool CommitUnknown { get; set; }

        /// <summary>적재 밖의 일부(다시 만든 표의 문장·되살리기)를 하지 못했다. 성공 표는 부분 실패로 보인다.</summary>
        public bool Incomplete { get; private set; }

        public void Degrade(string message)
        {
            Incomplete = true;
            _messages.Add(message);
        }

        /// <summary>적재를 끝까지 했다(실패 행이 있어도 표를 멈추지 않았다).</summary>
        public bool LoadCompleted { get; set; }

        /// <summary>표 시작 세이브포인트를 세웠다. 세우기 전에는 되돌리지 않는다(ORA-01086).</summary>
        public bool SavepointSet { get; set; }

        public TimeSpan Elapsed { get; set; }

        /// <summary>적재 시간 나눔(결정 74: 읽기·변환·쓰기). 적재 흐름(PumpTableAsync)을 지났을 때만 결과에 싣는다(<see cref="Pumped"/>).</summary>
        public TableTimes Times { get; } = new();

        /// <summary>적재 흐름을 지났다(시간 나눔이 뜻이 있다).</summary>
        public bool Pumped { get; set; }

        /// <summary>
        /// 지금 배치를 시작할 때의 <see cref="PendingFailed"/> 수. 대기 한도로 그 배치를 배치 세이브포인트로 되돌리면 그 뒤에 넣은 실패 행을 뺀다
        /// (「배치마다 커밋」, 리뷰 PF1-2: 되돌린 배치의 실패 행이 확정되지 않게).
        /// </summary>
        public int PendingAtBatchStart { get; set; }

        public CopyOutcome Outcome { get; private set; } = CopyOutcome.Succeeded;

        /// <summary>실패 메시지를 작업 로그에 남기는 통로.</summary>
        public Action<string>? Failed { get; init; }

        public void Fail(string message)
        {
            Outcome = CopyOutcome.Failed;
            _messages.Add(message);
            Failed?.Invoke(message);
        }

        public void Note(string message) => _messages.Add(message);

        /// <summary>중지로 적재를 끝내지 못한 표(실패로 판정된 표는 그대로 둔다).</summary>
        public void MarkStopped()
        {
            if (Outcome != CopyOutcome.Failed)
            {
                Outcome = CopyOutcome.Stopped;
            }
        }

        public TableRunResult ToResult()
        {
            var outcome = Outcome == CopyOutcome.Succeeded && (FailedRows > 0 || Incomplete) ? CopyOutcome.PartiallyFailed : Outcome;
            // 표 하나가 「중지」여도 실행 전체 판정(RunState.Outcome)은 따로 한다.
            var message = _messages.Count > 0 ? string.Join(" ", _messages) : null;
            return new TableRunResult(Name, SourceRows, TargetRows, Elapsed, outcome, message) { Times = Pumped ? Times.ToTimes(Loaded, Elapsed) : null };
        }
    }

    /// <summary>
    /// 테이블 하나의 적재 시간 나눔(결정 74). 읽기 = 원본 행을 받기까지 기다린 시간(겹치기에서는 읽기 작업이 실제로 DB 를 기다린 시간),
    /// 변환 = 마스킹·교차 복사 값 변환(바인드 값 준비), 쓰기 = 배치를 보낸 시간에서 그 배치의 값 변환을 뺀 것. 겹치기 켬·끔 모두 같은 자리에서 잰다.
    /// 읽기·마스킹은 읽기 작업, 쓰기·값 변환은 쓰기 흐름이 더한다(Interlocked).
    /// </summary>
    private sealed class TableTimes
    {
        private long _read;
        private long _convert;
        private long _write;
        private long _batchConvert; // 쓰기 흐름만: 지금 배치의 값 변환(쓰기 시간에서 뺀다)
        private long _firstRow = -1; // 첫 행까지(질의 시작·커서 열기). -1 = 아직
        private long _load; // 적재 구간(PumpTableAsync) 경과
        private long _outside; // 적재 흐름(LoadTableAsync) 밖에서 이 테이블에 쓴 시간: 대상 정리(DELETE)·건수 비교

        /// <summary>원본 행 하나를 받기까지 기다린 시간. 처음 부른 것(질의 시작 → 첫 행)은 따로도 남긴다(원격 #155).</summary>
        public void AddRead(long started)
        {
            var spent = Stopwatch.GetTimestamp() - started;
            Interlocked.Add(ref _read, spent);
            Interlocked.CompareExchange(ref _firstRow, spent, -1);
        }

        /// <summary>읽기 시간을 Stopwatch 틱으로 더한다(외부 도구: 조각 데이터 파일 쓰기, 결정 97).</summary>
        public void AddReadTicks(long ticks) => Interlocked.Add(ref _read, Math.Max(0, ticks));

        /// <summary>쓰기 시간을 Stopwatch 틱으로 더한다(외부 도구: 도구가 돈 시간의 합).</summary>
        public void AddWriteTicks(long ticks) => Interlocked.Add(ref _write, Math.Max(0, ticks));

        /// <summary>적재 구간(원본 질의 시작 → 마지막 배치 쓰기 끝) 경과. 행/초의 기준이다.</summary>
        public void AddLoad(long started) => Interlocked.Add(ref _load, Stopwatch.GetTimestamp() - started);

        /// <summary>적재 흐름 밖에서 이 테이블에 쓴 시간(대상 정리 DELETE·건수 비교): 테이블 전체 경과에 든다.</summary>
        public void AddOutside(long started) => Interlocked.Add(ref _outside, Stopwatch.GetTimestamp() - started);

        public void AddConvert(long started) => Interlocked.Add(ref _convert, Stopwatch.GetTimestamp() - started);

        /// <summary>
        /// 지금 배치의 값 변환. <paramref name="excluded"/> = 변환 고리 안에서 실패 행을 처리한 시간(상한을 넘으면 ROLLBACK TO 왕복):
        /// 대상 DB 를 기다린 시간이라 변환에서 빼고 쓰기에 남긴다(리뷰 PF1-5).
        /// </summary>
        public void AddBatchConvert(long started, long excluded = 0)
        {
            var spent = Math.Max(0, Stopwatch.GetTimestamp() - started - excluded);
            Interlocked.Add(ref _convert, spent);
            _batchConvert += spent;
        }

        public void AddWrite(long started)
        {
            var spent = Stopwatch.GetTimestamp() - started - _batchConvert;
            _batchConvert = 0;
            Interlocked.Add(ref _write, Math.Max(0, spent));
        }

        /// <summary>
        /// 행/초 = 넣은 행 / 적재 구간 경과(적재 구간을 재지 못했으면 <paramref name="elapsed"/>). 테이블 전체 = <paramref name="elapsed"/>(적재 흐름: 세이브포인트·
        /// 읽기 시점·적재 구간·커밋) + 대상 정리·건수 비교(원격 #155: 「걸린 시간과 행/초가 안 맞음」 — 기준을 나눠 적는다).
        /// </summary>
        public CopyTableTimes ToTimes(long written, TimeSpan elapsed)
        {
            var load = Interlocked.Read(ref _load);
            var basis = load > 0 ? Span(load) : elapsed;
            var first = Interlocked.Read(ref _firstRow);
            return new CopyTableTimes(Span(Interlocked.Read(ref _read)), Span(Interlocked.Read(ref _convert)), Span(Interlocked.Read(ref _write)),
                basis.TotalSeconds > 0 ? written / basis.TotalSeconds : 0)
            {
                Load = load > 0 ? Span(load) : null,
                Total = elapsed + Span(Interlocked.Read(ref _outside)),
                FirstRow = first >= 0 ? Span(first) : null,
            };
        }

        private static TimeSpan Span(long stopwatchTicks) => Stopwatch.GetElapsedTime(0, stopwatchTicks);
    }

    /// <summary>알림 목록. 더할 때마다 <paramref name="added"/> 로 작업 로그에 남긴다.</summary>
    private sealed class NoticeList(Action<string> added) : IEnumerable<string>
    {
        private readonly List<string> _items = [];

        public void Add(string notice)
        {
            // 동시 복사(PF2)면 레인 여럿이 더한다. 읽기(결과 만들기)는 레인이 모두 끝난 뒤다.
            lock (_items)
            {
                _items.Add(notice);
            }

            added(notice);
        }

        public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
