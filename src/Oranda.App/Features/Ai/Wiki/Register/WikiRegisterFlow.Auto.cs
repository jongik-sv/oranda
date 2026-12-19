using System.IO;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>「SQL 파일로 자동 등록…」: 창의 모델과, 한 건마다 쓰는 일(채우기·저장·넣기).</summary>
public sealed partial class WikiRegisterFlow
{
    /// <summary>
    /// 「SQL 파일로 자동 등록…」 창의 모델을 만든다(설계 §6 여러 건). 접속(활성 편집기 탭의 접속, 없으면 null)으로 업무를 정하고(<see cref="EnsureAreaAsync"/>),
    /// 취소하면 null(창을 열지 않는다). 운영 여부는 한 건 등록과 같다: 운영 표시 접속이거나 알 수 없는 접속이면 모든 리터럴을 바인드로 바꾼다.
    /// 알고 있는 접속의 AI 허용이 「끔」 이면 준비 창을 띄우지 않는다(쓸 수 없는 업무 홈·설정을 만들지 않게): 접속의 업무(<see cref="AiWikiSettings.AreaFor"/>)가 있으면
    /// 그것으로 등록할 수 없는 창(<see cref="WikiAutoRegisterViewModel.Blocked"/>: 「시작」 꺼짐, 요약에 까닭)을 열고, 없으면 그 까닭만 알리고 null.
    /// </summary>
    public Task<WikiAutoRegisterViewModel?> CreateAutoRegisterAsync(Guid? connectionId, CancellationToken ct) => CreateAutoRegisterAsync(connectionId, null, null, ct);

    /// <summary>자동 등록이 분석하지 않을 짧은 쿼리의 코드 줄 수(<see cref="SqlCodeLines.ShortMax"/>). 시험은 0 으로 끈다.</summary>
    internal int AutoShortMax { get; set; } = SqlCodeLines.ShortMax;

    /// <summary>
    /// 같은 일을 정해 둔 업무(<paramref name="chosen"/>)와 처음 읽을 폴더(<paramref name="folder"/>)로 한다: 폴더로 새 위키를 만든 뒤 여는 창(설계 2026-12-16).
    /// <paramref name="chosen"/> 이 null 이면 접속으로 업무를 정하고, 그때 준비 창에서 폴더를 골랐으면 그 폴더를 읽는다. 폴더가 있으면 「DB 테이블 정보 포함」 을 켠 채 연다(읽을 수 있을 때).
    /// </summary>
    public async Task<WikiAutoRegisterViewModel?> CreateAutoRegisterAsync(Guid? connectionId, SqlWikiArea? chosen, string? folder, CancellationToken ct)
    {
        if (_service is null)
        {
            throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        }

        var (profile, known) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var blocked = WikiAiGate.AccessOff(profile);
        var area = chosen;
        if (area is not null)
        {
            // 방금 만든 업무: 다시 묻지 않는다
        }
        else if (blocked)
        {
            area = Current.AreaFor(connectionId);
            if (area is null)
            {
                _dialogs.Message(WikiText.L(RegisterText.AccessOffBlocked), failure: true); // 편집기 탭 없이 연 창: 앱 공통 알림
                return null;
            }
        }
        else
        {
            (area, folder) = await EnsureAreaCoreAsync(connectionId, profile?.Name, db, ct).ConfigureAwait(true);
            if (area is null)
            {
                return null;
            }
        }

        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, db);
        if (profile is null)
        {
            db = string.Equals(config.Db, "tibero", StringComparison.OrdinalIgnoreCase) ? "tibero" : "oracle"; // 접속이 없으면 업무 위키 설정의 DB
        }

        var production = profile is null ? !known : profile.Environment == ConnectionEnvironment.Production;
        var author = await AuthorAsync(ct).ConfigureAwait(true);
        var model = new WikiAutoRegisterViewModel(area, config, author, DateOnly.FromDateTime(DateTime.Now), production)
        {
            ShortMax = AutoShortMax,
            ConnectionId = connectionId,
            Db = db,
            Blocked = blocked,
            Work = CreateAutoWork(area, config, profile, known),
            Model = CreateModelChoice(),
            TableReader = _tables, // ConnectionId 뒤에 둔다: 넣을 때 그 접속을 읽을 수 있는지 살핀다
            StartFolder = folder,
            PickFiles = pickCt => _dialogs.PickSqlFilesAsync(null, pickCt),
            PickFolder = pickCt => _dialogs.PickSqlFolderAsync(null, pickCt),
            ReadTabs = _dialogs.OpenSqlTabs,
        };
        model.IncludeTables = folder is not null && !blocked && model.CanIncludeTables;
        return model;
    }

    /// <summary>
    /// 자동 등록이 한 건마다 쓰는 일: 한 건 등록과 같은 채우기(<see cref="FillAsync"/>), 등록 서비스의 저장·넣기.
    /// 시작(<see cref="IWikiAutoRegisterWork.BeginAsync"/>)에 AI 를 쓸 수 있으면 위키 사용 확인을 한 번 받고, 받지 못하면 그 실행의 채우기·넣기를 하지 않는다.
    /// 접속의 AI 허용이 「끔」 이면 채우기를 하지 않고 넣기는 그 까닭(<see cref="RegisterText.AccessOffSkip"/>)으로 건너뛴다.
    /// 값을 가리는 접속이면 리터럴·값 든 주석이 남은 파일은 넣기에서 뺀다(<see cref="Ingestable"/>).
    /// </summary>
    public IWikiAutoRegisterWork CreateAutoWork(SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(config);
        return _service is null
            ? throw new InvalidOperationException("WikiRegisterService 가 없습니다.")
            : new AutoWork(this, _service, area, config, profile, known, pendingOnly: true);
    }

    private sealed class AutoWork(WikiRegisterFlow flow, WikiRegisterService service, SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known, bool pendingOnly)
        : IWikiAutoRegisterWork
    {
        /// <summary>이번 실행에서 AI 채우기·넣기를 해도 된다(위키 사용 확인을 받았거나 AI 를 쓰지 않는다).</summary>
        private bool _allowed = true;

        public bool UsesAi => flow.NeedsAi(profile);

        public async Task<string?> BeginAsync(CancellationToken ct)
        {
            _allowed = true;
            if (!flow.NeedsAi(profile))
            {
                return null;
            }

            _allowed = await flow.ConsentAsync(area, ct).ConfigureAwait(true);
            return _allowed ? null : WikiText.L(AutoRegisterText.ConsentStop);
        }

        public Task<WikiFillOutcome> FillAsync(WikiFillRequest request, CancellationToken ct) =>
            _allowed
                ? flow.FillAsync(area, config, new WikiRegisterSource(request.Sql, profile?.Id, profile?.Name, request.Db, false, null), request.Tables, profile, known, ct, request)
                : Task.FromResult(new WikiFillOutcome(null));

        /// <summary>AI 에 보낼 수 있는 파일이면 정리할 목록에도 올린다(정리하지 못하고 멈추면 다음에 이어 간다).</summary>
        public Task<RegisterSaved> SaveAsync(QueryDocument document, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct) =>
            service.SaveAsync(area, document, waiting, ct, IsIngestable(document), origin);

        public async Task<RegisterSaved> UpdateAsync(string relativePath, Func<QueryDocument, QueryDocument> change, string verb, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct) =>
            await service.UpdateAsync(area, relativePath, change, verb, await flow.AuthorAsync(ct).ConfigureAwait(true), IsIngestable, origin, waiting, ct).ConfigureAwait(true);

        public async Task<WikiFileOutcome> RecordSourcesAsync(IReadOnlyDictionary<string, QueryOrigin> origins, IReadOnlyCollection<string> folders, CancellationToken ct) =>
            await service.RecordOriginsAsync(area, origins, folders, await flow.AuthorAsync(ct).ConfigureAwait(true), ct).ConfigureAwait(true);

        private bool IsIngestable(QueryDocument document) => !flow.MaskApplies(profile, known) || HasNoValues(document.Sql);

        public IReadOnlyList<string> Leftovers() => UsesAi ? Ingestable(area, PendingIngest.Read(area.SqlFolder), flow.MaskApplies(profile, known)).Paths : [];

        public async Task<TableLayoutWrite> SaveLayoutsAsync(IReadOnlyList<TableInfo> tables, CancellationToken ct)
        {
            var author = await flow.AuthorAsync(ct).ConfigureAwait(true);
            var db = profile is null ? config.Db : profile.Dbms == Dbms.Tibero ? "tibero" : "oracle";
            return await service.SaveLayoutsAsync(area, tables, db, author, ct).ConfigureAwait(true);
        }

        public async Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct)
        {
            if (WikiAiGate.AccessOff(profile))
            {
                return new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.AccessOffSkip)); // 이 접속의 쿼리는 AI 에 보이지 않는다
            }

            if (!flow.AiOn)
            {
                return await service.IngestAsync(area, relativePaths, null, ct).ConfigureAwait(true); // AI 설정이 없다는 안내
            }

            if (!_allowed)
            {
                return new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.ConsentRefused));
            }

            var (paths, left) = Ingestable(area, relativePaths, flow.MaskApplies(profile, known));
            var outcome = paths.Count == 0
                ? new WikiIngestOutcome(WikiIngestState.Skipped, "")
                : await service.IngestAsync(area, paths, null, ct, pendingOnly).ConfigureAwait(true);
            return outcome with { Left = left };
        }
    }
}
