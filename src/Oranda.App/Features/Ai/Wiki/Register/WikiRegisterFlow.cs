using System.IO;
using System.Text;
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

    /// <summary>
    /// 업무 준비만 쓰는 곳(준비 창 시험)은 앞 셋만 넘긴다. 등록(<see cref="RunAsync"/>)에는 등록 서비스가 있어야 하고,
    /// 실행기·가림·git·접속 저장소가 없으면 그 일(채우기·이름·접속 정보)만 건너뛴다.
    /// </summary>
    public WikiRegisterFlow(
        SettingsService settings,
        IWikiRegisterDialogs dialogs,
        IWikiFolderScanner scanner,
        WikiRegisterService? service = null,
        IWikiAgentRunner? runner = null,
        ISqlLiteralMasker? masker = null,
        ILocalGit? git = null,
        IConnectionStore? connections = null)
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
    }

    /// <summary>
    /// 편집기에서 등록할 SQL 을 읽는다: 선택이 있으면 선택 글, 없으면 커서의 문장(끝 <c>;</c> 은 뺀다). 바인드 값은 읽지 않는다.
    /// 열 블록·여러 커서 선택이면 null 과 <see cref="SqlEditorViewModel.BlockSelectionNotice"/>, 글이 비었으면 null 과 「등록할 SQL 이 없습니다」.
    /// 접속 이름·DB·운영 여부는 여기서 알 수 없어 기본값(<c>oracle</c>, 운영 아님)이다: <see cref="RunAsync"/> 가 접속 저장소로 채운다.
    /// </summary>
    public static WikiRegisterSource? ReadEditor(SqlEditorViewModel editor, out string? notice)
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

        return new WikiRegisterSource(sql, editor.ConnectionProfileId, null, "oracle", false, null);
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
    /// 「위키에 등록…」 한 번. 편집기 글 → 업무 → 등록 창(뒤에서 AI 채우기) → [등록] 이면 파일 쓰기·기록 → 탭 알림 「개인 위키 정리 중…」 → 넣기 → 「개인 위키 정리 끝」 또는 실패 까닭.
    /// AI 를 쓸 수 없으면(<see cref="WikiAttachFlow.BlockedReason"/>) 채우기·넣기만 건너뛴다. 접속의 AI 허용이 「끔」 이면 채우기를 하지 않고, 저장 뒤 넣기 대신 그 까닭을 알린다.
    /// 편집기 탭이 닫혔으면 알림만 건너뛴다.
    /// </summary>
    public async Task RunAsync(SqlEditorViewModel editor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (_service is null)
        {
            throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        }

        if (ReadEditor(editor, out var notice) is not { } source)
        {
            _dialogs.Notify(editor, notice ?? WikiText.L(RegisterText.NoSql), failure: true);
            return;
        }

        var (profile, known) = await ProfileAsync(source.ConnectionId, ct).ConfigureAwait(true);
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
            ?? new SqlWikiConfig(1, "karpathy", area.Name, [SqlWikiLayout.DefaultModule], source.Db, null, Current.TimeoutSeconds);
        var author = (_git is null ? null : await _git.UserNameAsync(ct).ConfigureAwait(true)) ?? Environment.UserName;
        var model = new WikiRegisterViewModel(source, area, Current.Areas, config, author, DateOnly.FromDateTime(DateTime.Now))
        {
            AddArea = addCt => AddAreaAsync(source, addCt),
        };

        WikiRegisterResult? result;
        var fill = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var filling = StartFill(model, source, area, config, profile, known, fill.Token);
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
            saved = await _service.SaveAsync(result.Area, result.Document, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
        {
            Notify(editor, WikiText.F(RegisterText.SaveFailed, ex.Message), failure: true);
            return;
        }

        if (AccessOff(profile))
        {
            Notify(editor, WikiText.L(RegisterText.AccessOffSkip), failure: false); // 이 접속의 쿼리는 AI 에 보이지 않는다: 넣기를 하지 않는다
            return;
        }

        var aiOn = WikiAttachFlow.BlockedReason(_settings.Current.Ai, "") is null;
        if (aiOn)
        {
            Notify(editor, WikiText.L(RegisterText.Ingesting), failure: false);
        }

        var outcome = await _service.IngestAsync(result.Area, [saved.RelativePath], null, ct).ConfigureAwait(true);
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
    /// </summary>
    public async Task<WikiAutoRegisterViewModel?> CreateAutoRegisterAsync(Guid? connectionId, CancellationToken ct)
    {
        if (_service is null)
        {
            throw new InvalidOperationException("WikiRegisterService 가 없습니다.");
        }

        var (profile, known) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        if (await EnsureAreaAsync(connectionId, profile?.Name, db, ct).ConfigureAwait(true) is not { } area)
        {
            return null;
        }

        var config = SqlWikiConfigFile.Read(area)
            ?? new SqlWikiConfig(1, "karpathy", area.Name, [SqlWikiLayout.DefaultModule], db, null, Current.TimeoutSeconds);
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
            Work = CreateAutoWork(area, config, profile, known),
            PickFiles = pickCt => _dialogs.PickSqlFilesAsync(null, pickCt),
            ReadTabs = _dialogs.OpenSqlTabs,
        };
    }

    /// <summary>
    /// 자동 등록이 한 건마다 쓰는 일: 한 건 등록과 같은 채우기(<see cref="FillAsync"/>), 등록 서비스의 저장·넣기.
    /// 접속의 AI 허용이 「끔」 이면 채우기를 하지 않고 넣기는 그 까닭(<see cref="RegisterText.AccessOffSkip"/>)으로 건너뛴다.
    /// </summary>
    public IWikiAutoRegisterWork CreateAutoWork(SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(config);
        return _service is null
            ? throw new InvalidOperationException("WikiRegisterService 가 없습니다.")
            : new AutoWork(this, _service, area, config, profile, known);
    }

    private sealed class AutoWork(WikiRegisterFlow flow, WikiRegisterService service, SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known)
        : IWikiAutoRegisterWork
    {
        public Task<SqlFillResult?> FillAsync(string sql, string db, IReadOnlyList<string> tables, CancellationToken ct) =>
            flow.FillAsync(area, config, new WikiRegisterSource(sql, profile?.Id, profile?.Name, db, false, null), tables, profile, known, ct);

        public Task<RegisterSaved> SaveAsync(QueryDocument document, CancellationToken ct) => service.SaveAsync(area, document, ct);

        public Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct) =>
            AccessOff(profile)
                ? Task.FromResult(new WikiIngestOutcome(WikiIngestState.Skipped, WikiText.L(RegisterText.AccessOffSkip))) // 이 접속의 쿼리는 AI 에 보이지 않는다
                : service.IngestAsync(area, relativePaths, null, ct);
    }

    private void Notify(SqlEditorViewModel editor, string text, bool failure)
    {
        if (_dialogs.IsOpen(editor))
        {
            _dialogs.Notify(editor, text, failure);
        }
    }

    /// <summary>알고 있는 접속의 AI 허용 수준이 「끔」 이다: 채우기·넣기를 하지 않는다. 접속이 없거나 알 수 없으면 거짓(가림으로 다룬다).</summary>
    private static bool AccessOff(ConnectionProfile? profile) => profile is not null && AiAccessPolicy.Effective(profile) == AiAccessLevel.Off;

    /// <summary>접속 프로필. 접속이 없으면 (null, 참). 저장소에 없거나 읽지 못하면 (null, 거짓) — 알 수 없는 접속(가리는 쪽·운영처럼).</summary>
    private async Task<(ConnectionProfile? Profile, bool Known)> ProfileAsync(Guid? id, CancellationToken ct)
    {
        if (id is not { } connectionId)
        {
            return (null, true);
        }

        if (_connections is null)
        {
            return (null, false);
        }

        try
        {
            var document = await _connections.LoadAsync(ct).ConfigureAwait(true);
            var profile = document.Value.Profiles.FirstOrDefault(p => p.Id == connectionId);
            return (profile, profile is not null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // 저장소를 못 읽으면 접속을 알 수 없는 쪽(가림·모든 값 체크)으로 이어 간다.
        catch (Exception)
#pragma warning restore CA1031
        {
            return (null, false);
        }
    }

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
        _runner is not null && WikiAttachFlow.BlockedReason(_settings.Current.Ai, "") is null && !AccessOff(profile);

    /// <summary>
    /// AI 채우기 한 번(한 건 등록·여러 건 자동 등록이 같이 쓴다). 주 위키 폴더에서 ② index.md 방식, 읽기 전용 도구, 주 위키를 읽기 폴더로 돌린다.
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

        var ai = _settings.Current.Ai;
        var mask = profile is null ? !known || ai.MaskLiterals : AiAccessPolicy.MaskLiterals(profile, ai.MaskLiterals, localAi: false);
        var sql = mask ? MaskSql(source.Sql, ai.MaskComments) : source.Sql;
        if (sql is null)
        {
            return null; // 값을 가릴 수 없다: 원래 글을 보내지 않는다
        }

        var main = string.IsNullOrWhiteSpace(config.MainWikiFolder) || !Directory.Exists(config.MainWikiFolder) ? null : config.MainWikiFolder;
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

    private async Task SaveAsync(SqlWikiSetupResult result, Guid? connectionId, CancellationToken ct)
    {
        var area = result.Area;
        var scan = await Task.Run(() => _scanner.Scan(area.SqlFolder), ct).ConfigureAwait(true);
        var method = Method(scan, result.QuestionMode);
        var hash = method is { } m && result.Consented && m.Mode == result.QuestionMode ? WikiConsent.Fingerprint(scan.Folder, m.Mode, m.Skill, null) : null;

        await UpdateWikiAsync(wiki =>
        {
            var next = wiki.WithArea(area);
            if (result.DefaultForConnection)
            {
                next = next.WithAreaFor(connectionId, area.Id);
            }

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
        }, ct).ConfigureAwait(true);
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
