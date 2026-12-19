using System.IO;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>
/// 「위키에 등록…」 뒤의 일(설계 2026-12-15 §3·§5·§6). <see cref="RunAsync"/>: 편집기에서 SQL 을 읽고(<see cref="ReadEditor"/>),
/// 업무를 정하고(<see cref="EnsureAreaAsync"/>: 접속의 업무가 쓸 수 있으면 그것, 아니면 SQL 위키 준비 창), 등록 창을 열며 뒤에서 AI 채우기를 돌린다.
/// [등록] 이면 파일을 쓰고 기록한 뒤 넣기(ingest)를 하고 편집기 탭에 알린다. 등록은 DB 에 아무것도 실행하지 않는다.
/// 설정은 <see cref="SettingsService"/> 로만 바꾼다(파일의 다른 섹션은 건드리지 않는다).
/// </summary>
[OrandaService(typeof(WikiRegisterFlow))]
public sealed partial class WikiRegisterFlow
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
    private readonly IWikiTableReader? _tables;

    /// <summary>
    /// 업무 준비만 쓰는 곳(준비 창 시험)은 앞 셋만 넘긴다. 등록(<see cref="RunAsync"/>)에는 등록 서비스가 있어야 하고,
    /// 실행기·가림·git·접속 저장소가 없으면 그 일(채우기·이름·접속 정보)만 건너뛴다.
    /// 위키 사용 확인(<paramref name="consent"/>)이 없으면 확인을 받지 못한 것으로 보고 AI 채우기·정리를 하지 않는다.
    /// 위키 탭 기억(<paramref name="origins"/>)이 없으면 위키 답이 연 탭도 편집기에서 온 쿼리로 등록한다.
    /// 사전 읽기(<paramref name="tables"/>)가 없으면 자동 등록의 「DB 테이블 정보 포함」 을 켤 수 없다.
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
        WikiTabOrigins? origins = null,
        IWikiTableReader? tables = null)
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
        _tables = tables;
    }

    /// <summary>조립 시험용: 선택 인자가 컨테이너에서 들어왔는가(등록 서비스·실행기·가림·git·접속 저장소·위키 사용 확인).</summary>
    internal (bool Service, bool Runner, bool Masker, bool Git, bool Connections, bool Consent) Wiring =>
        (_service is not null, _runner is not null, _masker is not null, _git is not null, _connections is not null, _consent is not null);

    /// <summary>조립 시험용: 위키 탭 기억이 컨테이너에서 들어왔는가.</summary>
    internal bool HasOrigins => _origins is not null;

    /// <summary>조립 시험용: 사전 읽기가 컨테이너에서 들어왔는가.</summary>
    internal bool HasTables => _tables is not null;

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

        var (ensured, folder) = await EnsureAreaCoreAsync(source.ConnectionId, source.ConnectionName, source.Db, ct).ConfigureAwait(true);
        if (ensured is not { } area)
        {
            return;
        }

        // 준비 창에서 「SQL 파일이 있는 폴더」 를 골랐으면 이 등록이 끝난 뒤 자동 등록 창을 연다(모달인 등록 창과 겹치지 않게).
        var import = folder is null ? null : new ImportRequest(area, folder);
        var config = SqlWikiConfigFile.Read(area)
            ?? ConfigFor(area, source.Db);
        var author = await AuthorAsync(ct).ConfigureAwait(true);
        var model = new WikiRegisterViewModel(source, area, Current.Areas, config, author, DateOnly.FromDateTime(DateTime.Now))
        {
            AddArea = async addCt =>
            {
                var (added, addedFolder) = await AddAreaAsync(source, addCt).ConfigureAwait(true);
                import = added is not null && addedFolder is not null ? new ImportRequest(added, addedFolder) : import;
                return added;
            },
            Model = CreateModelChoice(),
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
        if (consented && CanFill(profile))
        {
            model.Refill = async () =>
            {
                await model.Model.SaveAsync(CancellationToken.None).ConfigureAwait(true);
                filling = StartFill(model, source, area, config, profile, known, fill.Token);
                await filling.ConfigureAwait(true);
            };
        }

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

        if (import is { } wanted)
        {
            _dialogs.OpenAutoRegister(wanted.Area, source.ConnectionId, wanted.Folder);
        }

        if (result is null)
        {
            return;
        }

        if (model.CanChooseModel)
        {
            await model.Model.SaveAsync(ct).ConfigureAwait(true); // 등록 뒤의 정리도 고른 모델로 한다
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

    /// <summary>작성자 이름: git 사용자, 없으면 OS 사용자.</summary>
    private async Task<string> AuthorAsync(CancellationToken ct) => (_git is null ? null : await _git.UserNameAsync(ct).ConfigureAwait(true)) ?? Environment.UserName;

    /// <summary>쿼리 등록에 쓸 모델 고르기(저장된 값으로 시작, 설정의 AI 설정에 저장).</summary>
    public WikiModelChoice CreateModelChoice() =>
        new(Current.RegisterModel, _settings.Current.Ai.Model, (model, ct) => UpdateWikiAsync(w => w with { RegisterModel = model }, ct));

    private SqlWikiConfig ConfigFor(SqlWikiArea area, string db) =>
        new(1, "karpathy", area.Name, [SqlWikiLayout.DefaultModule], db, null, Current.TimeoutSeconds);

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

    /// <summary>지금 설정의 위키 섹션.</summary>
    public AiWikiSettings Current => _settings.Current.Ai.Wiki;
}
