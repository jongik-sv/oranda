using System.IO;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 입력칸의 위키 칩(설계 2026-12-10-llm-wiki-connection §4): 켜진 위키 이름 또는 「위키 ▾」, 누르면 메뉴(등록한 위키 · 위키 없이 · 위키 붙이기… · 방식 바꾸기 · 이름 바꾸기 · 지우기 · 위키 점검 · 시간 제한).
/// 위키는 접속마다 고른다(<see cref="AiWikiSettings.ByConnection"/>): 칩은 지금 보이는 접속(<see cref="ConnectionIdProvider"/>)의 위키를 보이고 바꾼다.
/// 위키 상태는 <see cref="SettingsProvider"/> 의 <c>ai.wiki</c> 를 읽고, 바꾸는 일은 <see cref="Wiki"/>(<see cref="WikiAttachFlow"/>)가 설정에 저장한다.
/// 위키 실행은 시스템 CLI 의 Claude Code 에서만 되므로 다른 대상이면 칩을 끄고 까닭을 툴팁에 보인다.
/// </summary>
public sealed partial class AiChatViewModel
{
    private WikiAttachFlow? _wiki;
    private bool _wikiBusy;

    /// <summary>위키 붙이기 흐름. 대화 창이 앱에 붙을 때 화면이 앱 서비스에서 꺼내 넣는다(시험은 직접 넣는다). 없으면 칩이 꺼진다.</summary>
    public WikiAttachFlow? Wiki
    {
        get => _wiki;
        set
        {
            _wiki = value;
            RefreshWiki();
        }
    }

    /// <summary>위키 점검 흐름. 대화 창이 앱에 붙을 때 화면이 앱 서비스에서 꺼내 넣는다(시험은 직접 넣는다). 없으면 메뉴에 「위키 점검」 이 없다.</summary>
    public WikiLintFlow? WikiLint { get; set; }

    /// <summary>
    /// 지금 보이는 세션의 접속 id(일반 대화가 쓰는 접속과 같다). 접속이 없거나 모르면 null. 위키는 접속마다 고른다.
    /// 대화 창이 앱에 붙을 때 화면이 잇는다(시험은 직접 넣는다).
    /// </summary>
    internal Func<Guid?> ConnectionIdProvider { get; set; } = () => null;

    private Guid? _shownConnectionId;

    /// <summary>보이는 접속이 바뀌었을 수 있다: 바뀌었으면 칩을 그 접속의 위키로 다시 그린다.</summary>
    public void OnConnectionMaybeChanged()
    {
        var id = ConnectionIdProvider();
        if (id != _shownConnectionId)
        {
            _shownConnectionId = id;
            RefreshWiki();
        }
    }

    /// <summary>지금 설정의 위키 섹션(설정을 모르면 빈 기본값).</summary>
    private AiWikiSettings WikiSettings => SettingsProvider()?.Wiki ?? new AiWikiSettings();

    /// <summary>업무·참고 위키 폴더가 있는가(앱은 <see cref="Directory.Exists(string)"/>, 시험은 가짜). 칩 글·메뉴의 「찾을 수 없음」 이 쓴다.</summary>
    internal Func<string, bool> WikiDirectoryExists { get; set; } = Directory.Exists;

    /// <summary>
    /// 칩 메뉴의 「업무 추가…」: 레벨 1 준비 창을 열어 업무를 더하고 이 접속에서 켠다(앱은 <c>WikiRegisterFlow.AddAreaAsync</c>). 화면이 잇고, 없으면 그 줄을 누를 수 없다.
    /// </summary>
    internal Func<Guid?, CancellationToken, Task<SqlWikiArea?>>? AddWikiArea { get; set; }

    /// <summary>
    /// 위키가 아닌 SQL 파일 폴더를 붙이려 했을 때: 그 폴더를 원본으로 채운 준비 창을 열어 새 위키를 만든다(앱은 <c>WikiRegisterFlow.AddAreaAsync</c>). 취소하면 null. 화면이 잇는다.
    /// </summary>
    internal Func<Guid?, string, CancellationToken, Task<SqlWikiArea?>>? CreateWikiFromFolder { get; set; }

    /// <summary>칩 메뉴의 「내 위키 쿼리…」: 개인 SQL 위키 쿼리 창을 연다(앱은 <c>MyWikiQueriesCommands.ShowAsync</c>). 화면이 잇고, 없거나 업무가 없으면 그 줄을 누를 수 없다.</summary>
    internal Func<CancellationToken, Task>? OpenMyQueries { get; set; }

    /// <summary>칩 메뉴의 「업무 관리…」: 「업무 관리」 창을 연다(화면이 잇고, 없으면 그 줄을 누를 수 없다).</summary>
    internal Func<CancellationToken, Task>? OpenWikiAreas { get; set; }

    /// <summary>칩이 보는 실행 범위와 그것이 「내 SQL 위키만」 인가. <see cref="RefreshWiki"/> 가 한 번 계산해 둔다(칩 글·툴팁·켜짐이 폴더를 따로 살피지 않게).</summary>
    private (WikiScopePlan? Plan, bool AreasOnly)? _wikiChip;

    /// <summary>
    /// 지금 접속의 위키 실행 범위(<see cref="WikiScopePlanner"/>: 주 위키 또는 「내 SQL 위키만」). 위키 없이면 null.
    /// <see cref="RefreshWiki"/> 가 계산해 둔 값이다(설정·접속이 바뀌면 그쪽이 다시 부른다). 아직 계산하지 않았으면 그때 한 번 계산한다.
    /// </summary>
    private WikiScopePlan? WikiPlan => (_wikiChip ??= PlanWiki()).Plan;

    private (WikiScopePlan? Plan, bool AreasOnly) PlanWiki()
    {
        var wiki = WikiSettings;
        var plan = WikiScopePlanner.Plan(wiki, ConnectionIdProvider(), WikiDirectoryExists);
        return (plan, plan is not null && WikiScopePlanner.IsAreaEntry(wiki, plan.Run));
    }

    /// <summary>지금 접속에서 질문이 갈 위키(주 위키, 또는 「내 SQL 위키만」 이면 기본 업무의 SQL 위키). 없으면 null.</summary>
    public AiWikiEntry? ActiveWiki => WikiPlan?.Run;

    /// <summary>위키를 쓸 수 없는 까닭(대상이 Claude Code 가 아님·흐름 없음). 쓸 수 있으면 null.</summary>
    public string? WikiBlockedReason => _wiki is null ? WikiText.L(WikiText.NotInstalled) : WikiAttachFlow.BlockedReason(SettingsProvider(), ModelLabel);

    /// <summary>위키를 쓸 수 있는 대상이다(시스템 CLI 의 Claude Code, 흐름이 연결됨).</summary>
    public bool WikiAvailable => WikiBlockedReason is null;

    /// <summary>칩을 누를 수 있다: 쓸 수 있고, 실행 중이 아니며, 붙이는 중도 아니다.</summary>
    public bool WikiChipEnabled => WikiAvailable && CanType && !_wikiBusy;

    /// <summary>
    /// 칩 글: 「위키 ▾」(위키 없이), 「위키: 팀 위키 ▾」, 켠 업무가 있으면 「위키: 팀 위키 · 업무: 원자재 + 설비 ▾」(기본 업무 먼저),
    /// 「내 SQL 위키만」 이면 「업무: 원자재 + 설비 ▾」.
    /// </summary>
    public string WikiChipText
    {
        get
        {
            if (WikiPlan is not { } plan)
            {
                return WikiText.L(WikiText.ChipNone);
            }

            var areas = string.Join(" + ", plan.Personal.Select(p => p.Name));
            if (_wikiChip?.AreasOnly == true)
            {
                return WikiText.F(WikiText.ChipAreasOnly, areas);
            }

            return plan.Personal.Count > 0 ? WikiText.F(WikiText.ChipActiveWithAreas, plan.Run.Name, areas) : WikiText.F(WikiText.ChipActive, plan.Run.Name);
        }
    }

    /// <summary>칩 툴팁: 쓸 수 없으면 까닭, 켜진 위키가 있으면 그 폴더, 아니면 안내.</summary>
    public string WikiChipTip => WikiBlockedReason ?? (ActiveWiki is { } active ? active.Folder : WikiText.L(WikiText.ChipTip));

    /// <summary>위키 칩이 켜져 있다(질문이 위키로 간다).</summary>
    public bool HasActiveWiki => ActiveWiki is not null && WikiAvailable;

    /// <summary>칩·메뉴가 보는 값을 다시 알린다(설정이 바뀜·대상이 바뀜·흐름이 붙음). 실행 범위는 여기서 한 번 계산해 둔다.</summary>
    public void RefreshWiki()
    {
        _wikiChip = PlanWiki();
        OnPropertyChanged(nameof(ActiveWiki));
        OnPropertyChanged(nameof(WikiBlockedReason));
        OnPropertyChanged(nameof(WikiAvailable));
        OnPropertyChanged(nameof(WikiChipEnabled));
        OnPropertyChanged(nameof(WikiChipText));
        OnPropertyChanged(nameof(WikiChipTip));
        OnPropertyChanged(nameof(HasActiveWiki));
    }

    /// <summary>
    /// 칩 메뉴(시안 ④): 세 절과 시간 제한.
    /// <list type="number">
    /// <item>
    /// 업무 절: 머리 · 업무마다 체크 줄(접속에 정해 둔 기본 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>) 먼저, 「기본」 힌트·체크 고정;
    /// 폴더가 없으면 「찾을 수 없음」·꺼져 있으면 누를 수 없음, 켜져 있으면 끌 수는 있음; 툴팁 = SQL 폴더) · 「업무 추가…」 · 「내 위키 쿼리…」(업무가 없으면 꺼짐).
    /// </item>
    /// <item>
    /// 주 위키 절: 머리 · 등록한 위키(업무 SQL 위키는 빼고, 켜진 것에 체크) · 위키 없이 · 「내 SQL 위키만」(접속의 기본 업무 SQL 위키로 켬) · 구분선 · 위키 붙이기… ·
    /// (주 위키가 켜져 있으면) 방식 바꾸기… · 이름 바꾸기… · 이 위키 지우기.
    /// </item>
    /// <item>참고 위키 절: 머리 · 참고 위키마다 체크 줄(폴더 없음 처리 같음) · 「참고 위키 추가…」.</item>
    /// </list>
    /// 방식 바꾸기…는 방식 고르기 창을 다시 여는 것이라 늘 보인다(메뉴를 열 때 위키 폴더를 살피지 않는다; 쓸 수 없는 방식은 창에서 꺼져 보인다).
    /// 같은 폴더를 쓰는 위키가 둘 이상이면 그 줄들에 방식을 작게 덧붙인다(<see cref="WikiMenuChoice.Hint"/>, 설계 결정 16).
    /// 맨 끝에 구분선과 「시간 제한: N분…」(모든 위키에 같이 적용, 사용자 제보 2026-12-11)이 늘 있다.
    /// 위키 점검 흐름(<see cref="WikiLint"/>)이 있으면 그 사이(구분선 뒤, 시간 제한 앞)에 「위키 점검」 이 있고, 이 접속의 기본 업무 SQL 위키를 점검할 수 있을 때만 켜진다.
    /// </summary>
    public IReadOnlyList<WikiMenuChoice> BuildWikiMenu()
    {
        var wiki = WikiSettings;
        var connection = ConnectionIdProvider();
        var active = wiki.ActiveFor(connection);
        var activeIsArea = active is not null && WikiScopePlanner.IsAreaEntry(wiki, active);
        var items = new List<WikiMenuChoice>();

        // 업무 절
        items.Add(Header(WikiText.MenuAreasHeader));
        var defaultArea = wiki.ExplicitAreaFor(connection);
        var areasOn = wiki.AreasOnFor(connection);
        foreach (var area in wiki.Areas.OrderBy(a => a.Id == defaultArea?.Id ? 0 : 1))
        {
            var isDefault = area.Id == defaultArea?.Id;
            var exists = WikiDirectoryExists(area.SqlFolder);
            var on = areasOn.Any(a => a.Id == area.Id);
            items.Add(new WikiMenuChoice(
                WikiMenuAction.AreaToggle,
                area.Name,
                area.Id,
                on,
                area.SqlFolder,
                AreaHint(isDefault, exists),
                (exists || on) && !isDefault)); // 폴더가 없어도 켜져 있으면 끌 수는 있다(기본 업무는 끌 수 없다)
        }

        items.Add(new WikiMenuChoice(WikiMenuAction.AreaAdd, WikiText.L(WikiText.MenuAreaAdd), IsEnabled: AddWikiArea is not null));
        items.Add(new WikiMenuChoice(WikiMenuAction.MyQueries, WikiText.L(WikiText.MenuMyQueries), IsEnabled: OpenMyQueries is not null && wiki.Areas.Count > 0));
        items.Add(new WikiMenuChoice(WikiMenuAction.ManageAreas, WikiText.L(WikiText.MenuManageAreas), IsEnabled: OpenWikiAreas is not null));
        items.Add(new WikiMenuChoice(WikiMenuAction.Separator, string.Empty));

        // 주 위키 절
        items.Add(Header(WikiText.MenuMainHeader));
        items.AddRange(wiki.Entries.Where(e => !WikiScopePlanner.IsAreaEntry(wiki, e)).Select(e => new WikiMenuChoice(
            WikiMenuAction.Select,
            e.Name,
            e.Id,
            e.Id == active?.Id,
            e.Folder,
            wiki.Entries.Count(o => WikiAttachFlow.SameFolder(o.Folder, e.Folder)) > 1 ? WikiText.Mode(e.Mode, e.SkillName, e.IndexPath) : null)));
        items.Add(new WikiMenuChoice(WikiMenuAction.None, WikiText.L(WikiText.MenuNone), IsChecked: active is null));
        // 접속에 정해 둔 업무가 없으면 마지막 업무(AreaFor)를 쓰고, 누르면 그 업무를 이 접속의 기본 업무로 정한다(팀 위키 없이 개인 위키만 쓰는 사람).
        var mineArea = defaultArea ?? wiki.AreaFor(connection);
        var mine = mineArea is not null && WikiDirectoryExists(mineArea.SqlFolder) ? WikiAiGate.EntryFor(wiki, mineArea) : null;
        var adopt = defaultArea is null && mine is not null ? mineArea : null;
        items.Add(new WikiMenuChoice(
            WikiMenuAction.Select,
            WikiText.L(WikiText.MenuMySqlOnly),
            mine?.Id,
            activeIsArea,
            mineArea?.SqlFolder,
            adopt is null ? null : WikiText.F(WikiText.HintAdoptArea, adopt.Name),
            IsEnabled: mine is not null,
            AdoptAreaId: adopt?.Id));
        items.Add(new WikiMenuChoice(WikiMenuAction.Separator, string.Empty));
        items.Add(new WikiMenuChoice(WikiMenuAction.Attach, WikiText.L(WikiText.MenuAttach)));
        if (active is not null && !activeIsArea)
        {
            items.Add(new WikiMenuChoice(WikiMenuAction.SwitchMode, WikiText.L(WikiText.MenuSwitchMode), active.Id));
            items.Add(new WikiMenuChoice(WikiMenuAction.Rename, WikiText.L(WikiText.MenuRename), active.Id));
            items.Add(new WikiMenuChoice(WikiMenuAction.Remove, WikiText.L(WikiText.MenuRemove), active.Id));
        }

        // 참고 위키 절
        items.Add(new WikiMenuChoice(WikiMenuAction.Separator, string.Empty));
        items.Add(Header(WikiText.MenuReferencesHeader));
        var referencesOn = wiki.ReferencesOnFor(connection);
        foreach (var reference in wiki.References)
        {
            var exists = WikiDirectoryExists(reference.Folder);
            var on = referencesOn.Any(r => r.Id == reference.Id);
            items.Add(new WikiMenuChoice(
                WikiMenuAction.ReferenceToggle,
                reference.Name,
                reference.Id,
                on,
                reference.Folder,
                exists ? null : WikiText.L(WikiText.HintNotFound),
                exists || on)); // 폴더가 없어도 켜져 있으면 끌 수는 있다(켬 자리를 비우게)
        }

        items.Add(new WikiMenuChoice(WikiMenuAction.ReferenceAdd, WikiText.L(WikiText.MenuReferenceAdd)));

        items.Add(new WikiMenuChoice(WikiMenuAction.Separator, string.Empty));
        if (WikiLint is { } lint)
        {
            items.Add(new WikiMenuChoice(WikiMenuAction.Lint, WikiText.L(WikiText.MenuLint), Tip: WikiText.L(WikiText.LintTip), IsEnabled: lint.CanRun(wiki, ConnectionIdProvider())));
        }

        items.Add(new WikiMenuChoice(WikiMenuAction.Timeout, WikiText.F(WikiText.MenuTimeout, WikiText.Timeout(wiki.TimeoutSeconds)), Tip: WikiText.L(WikiText.TimeoutHint)));
        return items;

        static WikiMenuChoice Header(string text) => new(WikiMenuAction.Header, WikiText.L(text), IsEnabled: false);

        static string? AreaHint(bool isDefault, bool exists) => (isDefault, exists) switch
        {
            (true, true) => WikiText.L(WikiText.HintDefaultArea),
            (true, false) => WikiText.L(WikiText.HintDefaultArea) + " · " + WikiText.L(WikiText.HintNotFound),
            (false, false) => WikiText.L(WikiText.HintNotFound),
            _ => null,
        };
    }

    /// <summary>칩 메뉴 한 줄을 실행한다. 예외는 밖으로 내지 않고 대화 창에 알린다.</summary>
    public async Task RunWikiMenuAsync(WikiMenuChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (_wiki is not { } flow || !WikiChipEnabled)
        {
            return;
        }

        var connection = ConnectionIdProvider();
        if (choice.Action == WikiMenuAction.Lint)
        {
            if (WikiLint is { } lint)
            {
                await RunLintAsync(lint, connection).ConfigureAwait(true); // 꺼진 줄이어도 점검이 까닭을 대화에 남긴다
            }

            return;
        }

        if (!choice.IsEnabled)
        {
            return; // 머리·기본 업무·찾을 수 없는 폴더·쓸 수 없는 「내 SQL 위키만」
        }

        await RunWikiAsync(async ct =>
        {
            switch (choice.Action)
            {
                case WikiMenuAction.Select when choice.Id is { } id && choice.AdoptAreaId is { } adoptArea:
                    await flow.AdoptAreaAsync(connection, adoptArea, id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Select when choice.Id is { } id:
                    await flow.SetActiveAsync(connection, id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.AreaToggle when choice.Id is { } id:
                    await flow.SetAreaOnAsync(connection, id, !choice.IsChecked, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.AreaAdd when AddWikiArea is { } addArea:
                    await addArea(connection, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.MyQueries when OpenMyQueries is { } openMyQueries:
                    await openMyQueries(ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.ManageAreas when OpenWikiAreas is { } openAreas:
                    await openAreas(ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.ReferenceToggle when choice.Id is { } id:
                    if (!await flow.SetReferenceOnAsync(connection, id, !choice.IsChecked, ct).ConfigureAwait(true))
                    {
                        AddAssistantText(WikiText.L(WikiText.ReferenceLimit));
                    }

                    break;
                case WikiMenuAction.ReferenceAdd:
                    if (await flow.AddReferenceAsync(connection, ct).ConfigureAwait(true) is { TurnedOn: false })
                    {
                        AddAssistantText(WikiText.L(WikiText.ReferenceLimit));
                    }

                    break;
                case WikiMenuAction.None:
                    await flow.SetActiveAsync(connection, null, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Attach:
                    await AttachAsync(flow, null, connection, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.SwitchMode when choice.Id is { } id:
                    await flow.SwitchModeAsync(id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Rename when choice.Id is { } id:
                    await flow.RenameAsync(id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Remove when choice.Id is { } id:
                    await flow.RemoveAsync(id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Timeout:
                    await flow.ChooseTimeoutAsync(ct).ConfigureAwait(true);
                    break;
            }
        }).ConfigureAwait(true);
    }

    /// <summary>폴더를 위키로 붙인다(대화 창에 폴더를 끌어 놓음). 칩을 누를 수 없으면 아무것도 하지 않는다.</summary>
    public async Task AttachWikiFolderAsync(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (_wiki is not { } flow || !WikiChipEnabled)
        {
            return;
        }

        var connection = ConnectionIdProvider();
        await RunWikiAsync(ct => AttachAsync(flow, folder, connection, ct)).ConfigureAwait(true);
    }

    /// <summary>붙인다. 위키가 아니라 SQL 파일 폴더면 그 폴더로 새 위키를 만드는 준비 창을 열고, 취소하면 붙이지 못한 까닭을 보인다.</summary>
    private async Task AttachAsync(WikiAttachFlow flow, string? folder, Guid? connection, CancellationToken ct)
    {
        var result = await flow.AttachAsync(folder, connection, ct).ConfigureAwait(true);
        if (result.SqlFolder is { } sqlFolder && CreateWikiFromFolder is { } create
            && await create(connection, sqlFolder, ct).ConfigureAwait(true) is { } area)
        {
            AddAssistantText(WikiText.F(WikiText.AreaFromFolder, area.Name, area.SqlFolder));
            return;
        }

        ShowAttachResult(result);
    }

    /// <summary>
    /// 진단 카드의 「시간 늘려 다시 보내기」(사용자 제보 2026-12-11): 끊긴 실행의 제한(<paramref name="timedOutSeconds"/>)을 두 배로(10분 이상, 30분까지,
    /// <see cref="AiWikiSettings.Doubled"/>, 그사이 더 길게 바꿨으면 그 값) 늘려 설정에 저장하고, 같은 질문·이미지·파일을 보내기와 같은 길로 다시 보낸다.
    /// 끊긴 세션은 쓸 수 없어 흐름이 세션을 버렸으므로 새 위키 세션으로 간다. 지금 접속에 켜진 위키가 없거나 실행 중이면 보내지 않고 알린다(일반 대화로 새지 않게).
    /// 보냈으면 true.
    /// </summary>
    public async Task<bool> RetryWikiAfterTimeoutAsync(ChatFollowUp followUp, int timedOutSeconds)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        if (IsRunning || IsBusy || _wikiBusy)
        {
            AddAssistantText(WikiText.L(WikiText.RetryBusy));
            return false;
        }

        if (_wiki is not { } flow)
        {
            AddAssistantText(WikiText.L(WikiText.NotInstalled));
            return false;
        }

        RefreshWiki(); // 보낼지 정하는 판단이다: 칩이 계산해 둔 값이 아니라 지금 설정으로 다시 본다
        if (!HasActiveWiki)
        {
            AddAssistantText(WikiText.L(WikiText.RetryNoWiki));
            return false;
        }

        // 그사이 칩·설정에서 더 길게 바꿨으면 그 값을 줄이지 않는다.
        var seconds = Math.Max(AiWikiSettings.Doubled(timedOutSeconds), WikiSettings.TimeoutSeconds);
        var saved = false;
        await RunWikiAsync(async ct =>
        {
            await flow.SetTimeoutAsync(seconds, ct).ConfigureAwait(true);
            saved = true;
        }).ConfigureAwait(true);
        if (!saved)
        {
            return false; // 저장하지 못했다(RunWikiAsync 가 까닭을 남겼다)
        }

        AddAssistantText(WikiText.F(WikiText.TimeoutRaised, WikiText.Timeout(seconds)));
        SubmitFollowUp(followUp);
        return true;
    }

    /// <summary>
    /// 「위키 점검」: 사용자 줄 「위키 점검」 을 넣고 위키 질문과 같은 실행 중 표시로 점검을 돌린 뒤, 보고(또는 돌지 않은·실패한 까닭)를 AI 줄로 붙인다.
    /// 점검 세션은 대화의 이어 말하기(<see cref="ResumeId"/>)를 바꾸지 않는다. 「멈춤」 은 점검을 멈춘다.
    /// </summary>
    private async Task RunLintAsync(WikiLintFlow lint, Guid? connection)
    {
        _wikiBusy = true;
        OnPropertyChanged(nameof(WikiChipEnabled));
        BeginTurn(WikiText.L(WikiText.MenuLint));
        using var stop = new CancellationTokenSource();
        void OnStop(object? sender, EventArgs e) => stop.Cancel();
        StopRequested += OnStop;
        try
        {
            var result = await lint.RunAsync(connection, stop.Token).ConfigureAwait(true);
            _turnFailed = !result.Ran || result.Failed;
            AddAssistantText(result.Text);
        }
        catch (OperationCanceledException)
        {
            _turnStopped = true;
        }
#pragma warning disable CA1031 // 메뉴 처리는 예외를 밖으로 내지 않고 대화에 알린다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _turnFailed = true;
            AddAssistantText(WikiText.F(WikiText.LintFailed, ex.Message));
        }
        finally
        {
            StopRequested -= OnStop;
            EndTurn();
            _wikiBusy = false;
            RefreshWiki();
        }
    }

    private void ShowAttachResult(WikiAttachResult result)
    {
        if (result.Message is { } message)
        {
            AddAssistantText(message);
        }
        else if (result.Entry is { } entry)
        {
            AddAssistantText(WikiText.F(result.Updated ? WikiText.AttachedUpdated : WikiText.Attached, entry.Name, WikiText.Mode(entry.Mode, entry.SkillName, entry.IndexPath)));
        }
    }

    private async Task RunWikiAsync(Func<CancellationToken, Task> work)
    {
        _wikiBusy = true;
        OnPropertyChanged(nameof(WikiChipEnabled));
        try
        {
            await work(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AddAssistantText(WikiText.F(WikiText.SaveFailed, ex.Message));
        }
        finally
        {
            _wikiBusy = false;
            RefreshWiki(); // 시험의 메모리 저장소처럼 설정 바뀜 알림이 없는 곳에서도 칩이 새 값을 보인다
        }
    }
}
