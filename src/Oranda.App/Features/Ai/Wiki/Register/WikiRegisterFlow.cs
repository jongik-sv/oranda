using System.IO;
using System.Text;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>
/// 「위키에 등록…」 뒤의 일(설계 2026-12-15 §3·§5·§6). <see cref="RunAsync"/>: 편집기에서 SQL 을 읽고(<see cref="ReadEditor"/>),
/// 업무를 정하고(<see cref="EnsureAreaAsync"/>: 접속의 업무가 쓸 수 있으면 그것, 아니면 SQL 위키 준비 창), 등록 창을 열며 뒤에서 AI 채우기를 돌린다.
/// [등록] 이면 파일을 쓰고 기록한 뒤 넣기(ingest)를 하고 편집기 탭에 알린다. 등록은 DB 에 아무것도 실행하지 않는다.
/// 설정은 <see cref="SettingsService"/> 로만 바꾼다(파일의 다른 섹션은 건드리지 않는다).
/// </summary>
[OrandaService(typeof(WikiRegisterFlow))]
public sealed class WikiRegisterFlow
{
    private readonly SettingsService _settings;
    private readonly IWikiRegisterDialogs _dialogs;
    private readonly IWikiFolderScanner _scanner;
    private readonly WikiRegisterService? _service;
    private readonly IWikiAgentRunner? _runner;
    private readonly ISqlLiteralMasker? _masker;
    private readonly ILocalGit? _git;
    private readonly IConnectionStore? _connections;
    private readonly IWikiConsentGate? _consent;
    private readonly WikiTabOrigins? _origins;

    /// <summary>
    /// 업무 준비만 쓰는 곳(준비 창 시험)은 앞 셋만 넘긴다. 등록(<see cref="RunAsync"/>)에는 등록 서비스가 있어야 하고,
    /// 실행기·가림·git·접속 저장소가 없으면 그 일(채우기·이름·접속 정보)만 건너뛴다.
    /// 위키 사용 확인(<paramref name="consent"/>)이 없으면 확인을 받지 못한 것으로 보고 AI 채우기·정리를 하지 않는다.
    /// 위키 탭 기억(<paramref name="origins"/>)이 없으면 위키 답이 연 탭도 편집기에서 온 쿼리로 등록한다.
    /// </summary>
    public WikiRegisterFlow(
        SettingsService settings,
        IWikiRegisterDialogs dialogs,
        IWikiFolderScanner scanner,
        WikiRegisterService? service = null,
        IWikiAgentRunner? runner = null,
        ISqlLiteralMasker? masker = null,
        ILocalGit? git = null,
        IConnectionStore? connections = null,
        IWikiConsentGate? consent = null,
        WikiTabOrigins? origins = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(scanner);
        _settings = settings;
        _dialogs = dialogs;
        _scanner = scanner;
        _service = service;
        _runner = runner;
        _masker = masker;
        _git = git;
        _connections = connections;
        _consent = consent;
        _origins = origins;
    }

    /// <summary>조립 시험용: 선택 인자가 컨테이너에서 들어왔는가(등록 서비스·실행기·가림·git·접속 저장소·위키 사용 확인).</summary>
    internal (bool Service, bool Runner, bool Masker, bool Git, bool Connections, bool Consent) Wiring =>
        (_service is not null, _runner is not null, _masker is not null, _git is not null, _connections is not null, _consent is not null);

    /// <summary>조립 시험용: 위키 탭 기억이 컨테이너에서 들어왔는가.</summary>
    internal bool HasOrigins => _origins is not null;

    /// <summary>
    /// 편집기에서 등록할 SQL 을 읽는다: 선택이 있으면 선택 글, 없으면 커서의 문장(끝 <c>;</c> 은 뺀다). 바인드 값은 읽지 않는다.
    /// 열 블록·여러 커서 선택이면 null 과 <see cref="SqlEditorViewModel.BlockSelectionNotice"/>, 글이 비었으면 null 과 「등록할 SQL 이 없습니다」.
    /// 접속 이름·DB·운영 여부는 여기서 알 수 없어 기본값(<c>oracle</c>, 운영 아님)이다: <see cref="RunAsync"/> 가 접속 저장소로 채운다.
    /// 위키 답이 연 탭이면(<paramref name="origins"/> 에 있으면) 그때 한 질문을 채운다(등록 파일 <c>source: wiki</c>).
    /// </summary>
    public static WikiRegisterSource? ReadEditor(SqlEditorViewModel editor, out string? notice, WikiTabOrigins? origins = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        notice = null;
        if (editor.HasMultiPieceSelection)
        {
            notice = SqlEditorViewModel.BlockSelectionNotice;
            return null;
        }

        var text = editor.SelectionLength > 0 && editor.SelectionStart >= 0 && editor.SelectionStart + editor.SelectionLength <= editor.Text.Length
            ? editor.Text.Substring(editor.SelectionStart, editor.SelectionLength)
            : editor.GetStatementAtCaret()?.Text;
        var sql = Clean(text);
        if (sql.Length == 0)
        {
            notice = WikiText.L(RegisterText.NoSql);
            return null;
        }

        return new WikiRegisterSource(sql, editor.ConnectionProfileId, null, "oracle", false, origins?.For(editor.TabId)?.Question);
    }

    private static string Clean(string? text)
    {
        var s = (text ?? "").Trim();
        while (s.EndsWith(';'))
        {
            s = s[..^1].TrimEnd();
        }

        return s;
    }

    /// <summary>
    /// 「위키에 등록…」 한 번. 편집기 글 → 업무 → 위키 사용 확인 → 등록 창(뒤에서 AI 채우기) → [등록] 이면 파일 쓰기·기록 → 탭 알림 「개인 위키 정리 중…」 → 넣기 → 「개인 위키 정리 끝」 또는 실패 까닭.
    /// AI 를 쓸 수 없으면(<see cref="WikiAttachFlow.BlockedReason"/>) 채우기·넣기만 건너뛴다. 알고 있는 접속의 AI 허용이 「끔」 이면 업무를 정하거나 창을 열지 않고
    /// 「AI 허용이 꺼진 접속의 쿼리는 위키에 등록할 수 없습니다」 를 알린다(<see cref="RegisterText.AccessOffBlocked"/>).
    /// AI 를 쓸 때는 창을 열기 전에 업무 SQL 위키의 위키 항목으로 사용 확인(<see cref="IWikiConsentGate"/>)을 받는다. 받지 못하면(거절·항목 없음) 채우기·넣기를 하지 않고 파일만 저장한다.
    /// 값을 가리는 접속이면 저장한 SQL 에 리터럴·값 든 주석이 남은 파일은 넣기에서 뺀다(<see cref="Ingestable"/>). SQL 위키 폴더에 <c>.git</c> 이 없으면 넣기를 건너뛴다.
    /// 편집기 탭이 닫혔으면 알림만 건너뛴다.
    /// </summary>
    public async Task RunAsync(SqlEditorViewModel editor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (_service is null)
        {
            throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        }

        if (ReadEditor(editor, out var notice, _origins) is not { } source)
        {
            _dialogs.Notify(editor, notice ?? WikiText.L(RegisterText.NoSql), failure: true);
            return;
        }

        var (profile, known) = await ProfileAsync(source.ConnectionId, ct).ConfigureAwait(true);
        if (WikiAiGate.AccessOff(profile))
        {
            _dialogs.Notify(editor, WikiText.L(RegisterText.AccessOffBlocked), failure: true); // 이 접속의 쿼리는 AI 에 보이지 않는다: 위키(AI 가 읽는 곳)에 넣지 않는다
            return;
        }

        source = source with
        {
            ConnectionName = profile?.Name,
            Db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle",
            Production = profile is null ? !known : profile.Environment == ConnectionEnvironment.Production, // 접속을 알 수 없으면 운영처럼 모든 값을 체크
        };

        if (await EnsureAreaAsync(source.ConnectionId, source.ConnectionName, source.Db, ct).ConfigureAwait(true) is not { } area)
        {
            return;
        }

        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, source.Db);
        var author = (_git is null ? null : await _git.UserNameAsync(ct).ConfigureAwait(true)) ?? Environment.UserName;
        var model = new WikiRegisterViewModel(source, area, Current.Areas, config, author, DateOnly.FromDateTime(DateTime.Now))
        {
            AddArea = addCt => AddAreaAsync(source, addCt),
        };

        // AI 를 쓸 때만 묻는다(창을 열기 전에 한 번, 넣기에도 같은 답을 쓴다).
        string? askedFolder = null;
        var consented = false;
        if (NeedsAi(profile))
        {
            askedFolder = area.SqlFolder;
            consented = await ConsentAsync(area, ct).ConfigureAwait(true);
        }

        WikiRegisterResult? result;
        var fill = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var filling = consented ? StartFill(model, source, area, config, profile, known, fill.Token) : Task.CompletedTask;
        try
        {
            result = await _dialogs.RegisterAsync(model, ct).ConfigureAwait(true);
        }
        finally
        {
            // 창을 닫았다: 채우기를 멈춘다. 실행기가 멈출 때까지 기다리지 않는다(채우기는 예외를 내지 않는다).
            await fill.CancelAsync().ConfigureAwait(true);
            _ = filling.ContinueWith(_ => fill.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        if (result is null)
        {
            return;
        }

        RegisterSaved saved;
        try
        {
            saved = await _service.SaveAsync(result.Area, result.Document, text => Notify(editor, text, failure: false), ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
        {
            Notify(editor, WikiText.F(RegisterText.SaveFailed, ex.Message), failure: true);
            return;
        }

        // 등록한 업무를 기억한다: 마지막 업무는 늘, 이 접속의 기본 업무는 체크했을 때(접속을 알 때)만.
        var chosenId = result.Area.Id;
        var makeDefault = result.MakeDefaultForConnection && source.ConnectionId is { } cid && cid != Guid.Empty;
        await UpdateWikiAsync(w => makeDefault ? WithDefaultArea(w, source.ConnectionId, result.Area) : w with { LastAreaId = chosenId }, ct).ConfigureAwait(true);

        var aiOn = AiOn;
        IReadOnlyList<string> paths = [saved.RelativePath];
        if (aiOn)
        {
            // 창에서 다른 업무를 골랐거나 처음에 묻지 않았으면(그때 AI 를 쓸 수 없었음) 넣을 업무로 다시 묻는다.
            if (askedFolder is null || !WikiNames.SameFolder(askedFolder, result.Area.SqlFolder))
            {
                consented = await ConsentAsync(result.Area, ct).ConfigureAwait(true);
            }

            if (!consented)
            {
                Notify(editor, WikiText.L(RegisterText.ConsentRefused), failure: false);
                return;
            }

            if (!await _service.HasRepositoryAsync(result.Area).ConfigureAwait(true))
            {
                Notify(editor, WikiText.L(RegisterText.NoRepository), failure: false);
                return;
            }

            (paths, var left) = Ingestable(result.Area, paths, MaskApplies(profile, known));
            if (left > 0)
            {
                Notify(editor, WikiText.F(RegisterText.ValuesLeft, left), failure: false);
            }

            if (paths.Count == 0)
            {
                return;
            }

            Notify(editor, WikiText.L(RegisterText.Ingesting), failure: false);
        }

        var outcome = await _service.IngestAsync(result.Area, paths, null, ct).ConfigureAwait(true);
        switch (outcome.State)
        {
            case WikiIngestState.Done:
                Notify(editor, WikiText.L(RegisterText.IngestDone), failure: false);
                break;
            case WikiIngestState.Failed:
                Notify(editor, WikiText.F(RegisterText.IngestFailed, outcome.Message), failure: true);
                break;
            case WikiIngestState.Skipped when outcome.Message.Length > 0:
                Notify(editor, outcome.Message, failure: aiOn); // AI 설정이 없어 건너뜀은 안내, 기록 실패로 건너뜀은 실패
                break;
        }
    }

    /// <summary>
    /// 「SQL 파일로 자동 등록…」 창의 모델을 만든다(설계 §6 여러 건). 접속(활성 편집기 탭의 접속, 없으면 null)으로 업무를 정하고(<see cref="EnsureAreaAsync"/>),
    /// 취소하면 null(창을 열지 않는다). 운영 여부는 한 건 등록과 같다: 운영 표시 접속이거나 알 수 없는 접속이면 모든 리터럴을 바인드로 바꾼다.
    /// 알고 있는 접속의 AI 허용이 「끔」 이면 준비 창을 띄우지 않는다(쓸 수 없는 업무 홈·설정을 만들지 않게): 접속의 업무(<see cref="AiWikiSettings.AreaFor"/>)가 있으면
    /// 그것으로 등록할 수 없는 창(<see cref="WikiAutoRegisterViewModel.Blocked"/>: 「시작」 꺼짐, 요약에 까닭)을 열고, 없으면 그 까닭만 알리고 null.
    /// </summary>
    public async Task<WikiAutoRegisterViewModel?> CreateAutoRegisterAsync(Guid? connectionId, CancellationToken ct)
    {
        if (_service is null)
        {
            throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        }

        var (profile, known) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var blocked = WikiAiGate.AccessOff(profile);
        SqlWikiArea? area;
        if (blocked)
        {
            area = Current.AreaFor(connectionId);
            if (area is null)
            {
                _dialogs.Message(WikiText.L(RegisterText.AccessOffBlocked), failure: true); // 편집기 탭 없이 연 창: 앱 공통 알림
                return null;
            }
        }
        else if ((area = await EnsureAreaAsync(connectionId, profile?.Name, db, ct).ConfigureAwait(true)) is null)
        {
            return null;
        }

        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, db);
        if (profile is null)
        {
            db = string.Equals(config.Db, "tibero", StringComparison.OrdinalIgnoreCase) ? "tibero" : "oracle"; // 접속이 없으면 업무 위키 설정의 DB
        }

        var production = profile is null ? !known : profile.Environment == ConnectionEnvironment.Production;
        var author = (_git is null ? null : await _git.UserNameAsync(ct).ConfigureAwait(true)) ?? Environment.UserName;
        return new WikiAutoRegisterViewModel(area, config, author, DateOnly.FromDateTime(DateTime.Now), production)
        {
            ConnectionId = connectionId,
            Db = db,
            Blocked = blocked,
            Work = CreateAutoWork(area, config, profile, known),
            PickFiles = pickCt => _dialogs.PickSqlFilesAsync(null, pickCt),
            ReadTabs = _dialogs.OpenSqlTabs,
        };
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
            : new AutoWork(this, _service, area, config, profile, known);
    }

    /// <summary>
    /// 개인 위키의 쿼리를 다시 정리한다(넣기). 자동 등록과 같은 관문을 거친다: 접속의 AI 허용 「끔」·AI 설정 없음·위키 사용 확인 거절이면 건너뛰고(<see cref="WikiIngestState.Skipped"/>),
    /// 값을 가리는 접속이면 값이 남은 파일은 뺀다. <paramref name="relativePaths"/> 가 비면 건너뛴다.
    /// 접속에 기대는 길이라 시험 전용이다: 「내 위키 쿼리」(라이브러리)는 반드시 엄격한 겹 <see cref="ReIngestAsync(SqlWikiArea, IReadOnlyList{string}, IProgress{WikiIngestOutcome}?, CancellationToken)"/> 을 쓴다.
    /// </summary>
    internal async Task<WikiIngestOutcome> ReIngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, Guid? connectionId, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);
        var valid = relativePaths.Where(p => WikiRegisterService.IsQueryPath(area, p)).Distinct(StringComparer.Ordinal).ToList();
        if (valid.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, ""));
        }

        relativePaths = valid;

        var (profile, known) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, db);
        var work = CreateAutoWork(area, config, profile, known);
        if (await work.BeginAsync(ct).ConfigureAwait(true) is { } refused)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, refused));
        }

        progress?.Report(new WikiIngestOutcome(WikiIngestState.Running, ""));
        return Report(progress, await work.IngestAsync(relativePaths, ct).ConfigureAwait(true));
    }

    /// <summary>
    /// 「내 위키 쿼리」 의 다시 정리: 어느 접속에도 기대지 않는 엄격한 길. 저장된 쿼리는 어느 접속에서 왔는지 모르므로
    /// 접속의 AI 허용 「끔」 은 보지 않고, 값 가림은 늘 켠 것으로 친다(리터럴·값 든 주석·힌트가 남은 파일은 AI 에 보내지 않는다, <see cref="Ingestable"/>).
    /// 전역 AI 차단(AI 설정 없음)과 위키 사용 확인은 그대로 거친다. 올바르지 않은 경로는 빼고, 남은 것이 없으면 건너뛴다.
    /// 값 든 파일 거르기는 위키 사용 확인보다 먼저(백그라운드에서) 한다: 보낼 파일이 하나도 없으면 묻지 않고 건너뛴다.
    /// </summary>
    public async Task<WikiIngestOutcome> ReIngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(relativePaths);
        var service = _service ?? throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        var valid = relativePaths.Where(p => WikiRegisterService.IsQueryPath(area, p)).Distinct(StringComparer.Ordinal).ToList();
        if (valid.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, ""));
        }

        if (!AiOn)
        {
            return Report(progress, await service.IngestAsync(area, valid, null, ct).ConfigureAwait(true)); // AI 설정이 없다는 안내
        }

        var (paths, left) = await Task.Run(() => Ingestable(area, valid, mask: true), ct).ConfigureAwait(true); // 파일 읽기는 화면 스레드 밖에서
        var leftText = left > 0 ? WikiText.F(RegisterText.ValuesLeft, left) : "";
        if (paths.Count == 0)
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, leftText)); // 보낼 것이 없으니 묻지 않는다
        }

        if (!await ConsentAsync(area, ct).ConfigureAwait(true))
        {
            return Report(progress, new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.ConsentRefused)));
        }

        progress?.Report(new WikiIngestOutcome(WikiIngestState.Running, ""));
        var outcome = await service.IngestAsync(area, paths, null, ct).ConfigureAwait(true);
        return Report(progress, left == 0 ? outcome : outcome with { Message = outcome.Message.Length == 0 ? leftText : leftText + " · " + outcome.Message });
    }

    private SqlWikiConfig ConfigFor(SqlWikiArea area, string db) =>
        new(1, "karpathy", area.Name, [SqlWikiLayout.DefaultModule], db, null, Current.TimeoutSeconds);

    private static WikiIngestOutcome Report(IProgress<WikiIngestOutcome>? progress, WikiIngestOutcome outcome)
    {
        progress?.Report(outcome);
        return outcome;
    }

    private sealed class AutoWork(WikiRegisterFlow flow, WikiRegisterService service, SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known)
        : IWikiAutoRegisterWork
    {
        /// <summary>이번 실행에서 AI 채우기·넣기를 해도 된다(위키 사용 확인을 받았거나 AI 를 쓰지 않는다).</summary>
        private bool _allowed = true;

        public async Task<string?> BeginAsync(CancellationToken ct)
        {
            _allowed = true;
            if (!flow.NeedsAi(profile))
            {
                return null;
            }

            _allowed = await flow.ConsentAsync(area, ct).ConfigureAwait(true);
            return _allowed ? null : WikiText.L(RegisterText.ConsentRefused);
        }

        public Task<SqlFillResult?> FillAsync(string sql, string db, IReadOnlyList<string> tables, CancellationToken ct) =>
            _allowed
                ? flow.FillAsync(area, config, new WikiRegisterSource(sql, profile?.Id, profile?.Name, db, false, null), tables, profile, known, ct)
                : Task.FromResult<SqlFillResult?>(null);

        public Task<RegisterSaved> SaveAsync(QueryDocument document, Action<string>? waiting, CancellationToken ct) => service.SaveAsync(area, document, waiting, ct);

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
            var leftText = left > 0 ? WikiText.F(RegisterText.ValuesLeft, left) : "";
            if (paths.Count == 0)
            {
                return new WikiIngestOutcome(WikiIngestState.Skipped, leftText);
            }

            var outcome = await service.IngestAsync(area, paths, null, ct).ConfigureAwait(true);
            return left == 0 ? outcome : outcome with { Message = outcome.Message.Length == 0 ? leftText : leftText + " · " + outcome.Message };
        }
    }

    /// <summary>
    /// 넣기에 보낼 파일만 고른다. 값을 가리는 접속이면(<paramref name="mask"/>) 저장한 SQL 을 다시 살펴(<see cref="SqlValueScanner.Scan"/>, 운영처럼)
    /// 리터럴이 하나도 없고 값 든 주석·힌트도 없는 파일만 남긴다. 읽지 못하거나 형식이 틀린 파일도 뺀다(보내지 않는 쪽).
    /// <c>Left</c> 는 뺀 파일 수(파일은 저장·기록된 채 남는다).
    /// </summary>
    internal static (IReadOnlyList<string> Paths, int Left) Ingestable(SqlWikiArea area, IReadOnlyList<string> relativePaths, bool mask)
    {
        if (!mask)
        {
            return (relativePaths, 0);
        }

        var kept = new List<string>();
        foreach (var relative in relativePaths)
        {
            string? sql;
            try
            {
                sql = QueryDocumentFormat.Read(File.ReadAllText(Path.Combine(area.SqlFolder, relative)))?.Sql;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                sql = null;
            }

            if (sql is not null && SqlValueScanner.Scan(sql, production: true) is { Values.Count: 0, Comments.Count: 0 })
            {
                kept.Add(relative);
            }
        }

        return (kept, relativePaths.Count - kept.Count);
    }

    private void Notify(SqlEditorViewModel editor, string text, bool failure)
    {
        if (_dialogs.IsOpen(editor))
        {
            _dialogs.Notify(editor, text, failure);
        }
    }

    /// <summary>AI 를 쓸 수 있는 설정이다(<see cref="WikiAttachFlow.BlockedReason"/>: 활성 대상이 Claude Code).</summary>
    private bool AiOn => WikiAttachFlow.BlockedReason(_settings.Current.Ai, "") is null;

    /// <summary>이 접속의 등록이 AI(채우기·넣기)를 쓴다: AI 를 쓸 수 있고 접속의 AI 허용이 「끔」 이 아니다. 이때만 위키 사용 확인을 받는다.</summary>
    private bool NeedsAi(ConnectionProfile? profile) => AiOn && !WikiAiGate.AccessOff(profile);

    /// <summary>
    /// 값을 가리는 대화다(일반 대화·위키와 같은 판단): 알고 있는 접속이면 <see cref="AiAccessPolicy.MaskLiterals"/>, 접속이 없으면 가림 설정,
    /// 알 수 없는 접속이면 가리는 쪽. 채우기(SQL 가리기)와 넣기(값 남은 파일 빼기)가 같이 쓴다.
    /// </summary>
    private bool MaskApplies(ConnectionProfile? profile, bool known)
    {
        var ai = _settings.Current.Ai;
        return profile is null ? !known || ai.MaskLiterals : AiAccessPolicy.MaskLiterals(profile, ai.MaskLiterals, localAi: false);
    }

    /// <summary>
    /// 업무 SQL 위키로 AI 를 돌려도 되는지 위키 사용 확인을 받는다(채팅의 위키 실행과 같은 <see cref="IWikiConsentGate"/>).
    /// 그 SQL 위키 폴더의 위키 항목(업무 준비가 「&lt;업무&gt; · SQL」 로 더한 것, 확인한 항목 먼저)을 쓴다. 확인 창이 없거나 항목이 없거나 거절하면 false.
    /// </summary>
    private async Task<bool> ConsentAsync(SqlWikiArea area, CancellationToken ct)
    {
        if (_consent is null)
        {
            return false;
        }

        return WikiAiGate.EntryFor(Current, area) is { } entry && await _consent.EnsureConsentAsync(entry, ct).ConfigureAwait(true);
    }

    /// <summary>접속 프로필(<see cref="WikiAiGate.ProfileAsync"/>).</summary>
    private Task<(ConnectionProfile? Profile, bool Known)> ProfileAsync(Guid? id, CancellationToken ct) => WikiAiGate.ProfileAsync(_connections, id, ct);

    /// <summary>등록 창의 「업무 추가…」: 준비 창을 띄우고 고른 업무를 설정에 저장한다.</summary>
    private async Task<SqlWikiArea?> AddAreaAsync(WikiRegisterSource source, CancellationToken ct)
    {
        var result = await _dialogs.SetupAsync(new SqlWikiSetupRequest(source.ConnectionId, source.ConnectionName, source.Db), ct).ConfigureAwait(true);
        if (result is null)
        {
            return null;
        }

        await SaveAsync(result, source.ConnectionId, ct).ConfigureAwait(true);
        return result.Area;
    }

    /// <summary>
    /// AI 채우기를 시작한다(창 여는 것을 막지 않는다). 채울 수 없으면(<see cref="CanFill"/>) 아무것도 하지 않는다(띠도 비운 채).
    /// 돌려주는 작업은 예외를 내지 않는다. 창을 닫으면(취소) 모델을 건드리지 않는다.
    /// </summary>
    private Task StartFill(WikiRegisterViewModel model, WikiRegisterSource source, SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known, CancellationToken ct)
    {
        if (!CanFill(profile))
        {
            return Task.CompletedTask;
        }

        model.BeginFill();
        return ApplyFillAsync(model, FillAsync(area, config, source, model.Tables, profile, known, ct), ct);
    }

    private static async Task ApplyFillAsync(WikiRegisterViewModel model, Task<SqlFillResult?> filling, CancellationToken ct)
    {
        SqlFillResult? result;
        try
        {
            result = await filling.ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // 창을 닫았다: 모델을 건드리지 않는다
        }

        if (!ct.IsCancellationRequested)
        {
            model.ApplyFill(result);
        }
    }

    /// <summary>AI 채우기를 할 수 있다: 실행기가 있고, AI 를 쓸 수 있고(<see cref="WikiAttachFlow.BlockedReason"/>), 접속의 AI 허용이 「끔」 이 아니다.</summary>
    private bool CanFill(ConnectionProfile? profile) =>
        _runner is not null && WikiAttachFlow.BlockedReason(_settings.Current.Ai, "") is null && !WikiAiGate.AccessOff(profile);

    /// <summary>
    /// AI 채우기 한 번(한 건 등록·여러 건 자동 등록이 같이 쓴다). 업무 SQL 위키 폴더(<see cref="SqlWikiArea.SqlFolder"/>)에서 ② index.md 방식·읽기 전용 도구로 돌리고,
    /// 주 위키(팀)는 설정의 위키 항목으로 이미 붙인 있는 폴더일 때만(<see cref="MainWikiFolder"/>) 읽기 폴더(<c>--add-dir</c>)로 더한다.
    /// 값을 가리는 대화(일반 대화·위키와 같은 판단: 운영 접속·가림 설정, 알 수 없는 접속은 가리는 쪽)면 SQL 을 가려 싣고, 가릴 수 없으면 실행하지 않고 null.
    /// 채울 수 없거나(<see cref="CanFill"/>) 실패(시간 초과·실행 오류·틀린 답)면 null. <paramref name="ct"/> 취소는 <see cref="OperationCanceledException"/> 로 낸다.
    /// </summary>
    private async Task<SqlFillResult?> FillAsync(
        SqlWikiArea area, SqlWikiConfig config, WikiRegisterSource source, IReadOnlyList<string> tables, ConnectionProfile? profile, bool known, CancellationToken ct)
    {
        if (!CanFill(profile) || _runner is not { } runner)
        {
            return null;
        }

        var sql = MaskApplies(profile, known) ? MaskSql(source.Sql, _settings.Current.Ai.MaskComments) : source.Sql;
        if (sql is null)
        {
            return null; // 값을 가릴 수 없다: 원래 글을 보내지 않는다
        }

        var main = MainWikiFolder(config.MainWikiFolder);
        var prompt = SqlWikiPrompts.Fill(new SqlFillInput(sql, tables, config.Modules, source.Db, main, source.WikiQuestion));
        var timeout = TimeSpan.FromSeconds(config.TimeoutSeconds > 0 ? config.TimeoutSeconds : AiWikiSettings.DefaultTimeoutSeconds);
        var request = new WikiRunRequest(area.SqlFolder, WikiMode.Index, prompt, null, timeout, WikiAgentKind.ClaudeCode,
            Profile: WikiToolProfile.ReadOnly, ReadDirectories: main is null ? null : [main]);
        try
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            var answer = await Task.Run(() => AnswerAsync(runner, request, timer.Token), timer.Token).ConfigureAwait(true);
            return SqlFillAnswer.Read(answer, config.Modules);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 채우기 실패(시간 초과·실행 오류)는 칸을 비운 채로 둔다.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>
    /// 채우기에 읽기 폴더로 더할 주 위키 폴더: 있는 폴더이고 설정의 위키 항목(사용자가 붙인 위키) 가운데 같은 폴더가 있을 때만.
    /// 손으로 고친 <c>oranda-wiki.json</c> 이 아무 폴더나 AI 에 열지 못하게 한다. 아니면 null(프롬프트에도 적지 않는다).
    /// </summary>
    private string? MainWikiFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        return Current.Entries.Any(e => WikiNames.SameFolder(e.Folder, folder)) ? folder : null;
    }

    /// <summary>실행기의 마지막 답 글. 오류면 null.</summary>
    private static async Task<string?> AnswerAsync(IWikiAgentRunner runner, WikiRunRequest request, CancellationToken ct)
    {
        var deltas = new StringBuilder();
        await foreach (var e in runner.RunAsync(request, ct).ConfigureAwait(false))
        {
            switch (e)
            {
                case AiError:
                    return null;
                case AiTextDelta delta:
                    deltas.Append(delta.Text);
                    break;
                case AiFinal final:
                    return string.IsNullOrEmpty(final.Text) ? deltas.ToString() : final.Text;
            }
        }

        return deltas.Length > 0 ? deltas.ToString() : null;
    }

    /// <summary>일반 대화·튜닝과 같은 가림으로 SQL 의 값(설정에 따라 주석도)을 가린다. 가림이 없거나 실패하면 null.</summary>
    private string? MaskSql(string sql, bool maskComments)
    {
        if (_masker is null)
        {
            return null;
        }

        try
        {
            var vault = _masker.CreateVault(sql, maskComments);
            var masked = _masker.Mask(sql, vault);
            return masked.Succeeded ? masked.Text : null;
        }
#pragma warning disable CA1031 // 가림 구현의 어떤 실패든 원래 글을 보내는 쪽으로 이어지면 안 된다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>지금 설정의 위키 섹션.</summary>
    public AiWikiSettings Current => _settings.Current.Ai.Wiki;

    /// <summary>
    /// 이 접속의 업무. <see cref="AiWikiSettings.AreaFor"/> 가 있고 그 홈의 SQL 위키가 쓸 수 있으면(<see cref="SqlWikiHomeState.Ready"/>) 창 없이 그것.
    /// 아니면 준비 창을 띄우고, 결과를 <see cref="AiWikiSettings.WithArea"/> + (「이 접속의 기본 업무로 쓰기」 면) <see cref="AiWikiSettings.WithAreaFor"/> 로 저장하며
    /// 그 SQL 위키를 위키 항목(「&lt;업무&gt; · SQL」)으로 더한다. 취소하면 null.
    /// </summary>
    public async Task<SqlWikiArea?> EnsureAreaAsync(Guid? connectionId, string? connectionName, string db, CancellationToken ct)
    {
        if (Current.AreaFor(connectionId) is { } known && SqlWikiLayout.Probe(known.Home) == SqlWikiHomeState.Ready)
        {
            return known;
        }

        var result = await _dialogs.SetupAsync(new SqlWikiSetupRequest(connectionId, connectionName, db), ct).ConfigureAwait(true);
        if (result is null)
        {
            return null;
        }

        await SaveAsync(result, connectionId, ct).ConfigureAwait(true);
        return result.Area;
    }

    /// <summary>
    /// 위키 칩 메뉴의 「업무 추가…」: 접속의 업무가 있어도 준비 창(새로 만들기·있던 홈 연결)을 늘 띄우고, <see cref="EnsureAreaAsync"/> 와 같이 저장한 뒤
    /// 그 업무를 이 접속에서 켠다(<see cref="AiWikiSettings.WithAreaOn"/>; 기본 업무가 되었으면 이미 켜져 있다). 취소하면 null.
    /// 「이 접속의 기본 업무로 쓰기」 는 이 접속에 정해 둔 기본 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>, 칩의 「기본」 줄)가 없을 때만 처음에 켜져 있다(있던 기본 업무를 모르는 사이 바꾸지 않게).
    /// </summary>
    public async Task<SqlWikiArea?> AddAreaAsync(Guid? connectionId, CancellationToken ct)
    {
        var (profile, _) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var request = new SqlWikiSetupRequest(connectionId, profile?.Name, db, Current.ExplicitAreaFor(connectionId) is null);
        var result = await _dialogs.SetupAsync(request, ct).ConfigureAwait(true);
        if (result is null)
        {
            return null;
        }

        await SaveAsync(result, connectionId, ct).ConfigureAwait(true);
        await UpdateWikiAsync(wiki => wiki.WithAreaOn(connectionId, result.Area.Id, true), ct).ConfigureAwait(true);
        return result.Area;
    }

    private async Task SaveAsync(SqlWikiSetupResult result, Guid? connectionId, CancellationToken ct)
    {
        var area = result.Area;
        var scan = await Task.Run(() => _scanner.Scan(area.SqlFolder), ct).ConfigureAwait(true);
        var method = Method(scan, result.QuestionMode);
        var hash = method is { } m && result.Consented && m.Mode == result.QuestionMode ? WikiConsent.Fingerprint(scan.Folder, m.Mode, m.Skill, null) : null;

        await UpdateWikiAsync(wiki =>
        {
            var next = WithEntry(wiki.WithArea(area));
            return result.DefaultForConnection ? WithDefaultArea(next, connectionId, area) : next; // 위키 항목을 더한 뒤 옮겨야 새 업무의 항목으로 옮긴다
        }, ct).ConfigureAwait(true);

        AiWikiSettings WithEntry(AiWikiSettings next)
        {
            if (method is not { } chosen)
            {
                return next; // 질문에 쓸 스킬도 index.md 도 없다(사용자가 지운 등): 업무만 저장한다
            }

            var agent = chosen.Skill?.Agent ?? WikiAgentKind.ClaudeCode;
            var existing = next.Entries.FirstOrDefault(e => WikiNames.SameMethod(e, scan.Folder, chosen.Mode, chosen.Skill?.Name, agent, null));
            if (existing is not null)
            {
                return hash is null ? next : next with { Entries = [.. next.Entries.Select(e => e.Id == existing.Id ? e with { ConsentHash = hash } : e)] };
            }

            var name = WikiNames.Unique(area.Name + " · SQL", next.Entries, null);
            var entry = new AiWikiEntry(Guid.NewGuid(), name, scan.Folder, chosen.Mode, chosen.Skill?.Name, agent, hash);
            return next with { Entries = [.. next.Entries, entry] };
        }
    }

    /// <summary>
    /// 이 접속의 기본 업무를 <paramref name="area"/> 로 정한 사본(<see cref="AiWikiSettings.WithAreaFor"/>). 칩에서 업무 SQL 위키(「내 SQL 위키만」)를 골라 두었으면
    /// 그것도 새 기본 업무의 위키 항목(<see cref="WikiAiGate.EntryFor"/>)으로 옮긴다: 옛 업무 SQL 위키에서 계속 묻지 않게. 그 항목이 없으면 고른 위키는 그대로 둔다. 주 위키(팀)를 골랐으면 건드리지 않는다.
    /// </summary>
    internal static AiWikiSettings WithDefaultArea(AiWikiSettings wiki, Guid? connectionId, SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(area);
        var next = wiki.WithAreaFor(connectionId, area.Id);
        return next.ActiveFor(connectionId) is { } active && WikiScopePlanner.IsAreaEntry(next, active) && WikiAiGate.EntryFor(next, area) is { } entry
            ? next.WithActive(connectionId, entry.Id)
            : next;
    }

    /// <summary>고른 방식으로 쓸 것: ① 이면 Claude Code 의 <c>sql</c> 스킬(없으면 ②), ② 면 맨 위 index.md. 둘 다 없으면 null.</summary>
    private static (WikiMode Mode, WikiSkill? Skill)? Method(WikiFolderScan scan, WikiMode wanted)
    {
        var skill = scan.Skills.FirstOrDefault(s => s.Agent == WikiAgentKind.ClaudeCode && string.Equals(s.Name, "sql", StringComparison.Ordinal));
        if (wanted == WikiMode.Skill && skill is not null)
        {
            return (WikiMode.Skill, skill);
        }

        return scan.FindIndex(null) is not null ? (WikiMode.Index, null) : skill is not null ? (WikiMode.Skill, skill) : null;
    }

    /// <summary>설정의 위키 섹션을 바꿔 저장한다. 다른 앱 창이 저장한 AI 설정을 덮지 않게 먼저 파일의 <c>ai</c> 섹션을 다시 읽는다(못 읽으면 메모리 값으로).</summary>
    private async Task UpdateWikiAsync(Func<AiWikiSettings, AiWikiSettings> change, CancellationToken ct)
    {
        try
        {
            await _settings.ReloadAiAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("업무 저장 전 AI 설정을 다시 읽지 못했습니다: {0}", ex.GetType().Name);
        }

        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = change(s.Ai.Wiki) } }, ct).ConfigureAwait(true);
    }
}
