using System.IO;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 입력칸의 위키 칩(설계 2026-12-10-llm-wiki-connection §4): 켜진 위키 이름 또는 「위키 ▾」, 누르면 메뉴(등록한 위키 · 위키 없이 · 위키 붙이기… · 방식 바꾸기 · 이름 바꾸기 · 지우기).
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

    /// <summary>지금 접속에서 켜진 위키. 없으면 null.</summary>
    public AiWikiEntry? ActiveWiki => WikiSettings.ActiveFor(ConnectionIdProvider());

    /// <summary>위키를 쓸 수 없는 까닭(대상이 Claude Code 가 아님·흐름 없음). 쓸 수 있으면 null.</summary>
    public string? WikiBlockedReason => _wiki is null ? WikiText.L(WikiText.NotInstalled) : WikiAttachFlow.BlockedReason(SettingsProvider(), ModelLabel);

    /// <summary>위키를 쓸 수 있는 대상이다(시스템 CLI 의 Claude Code, 흐름이 연결됨).</summary>
    public bool WikiAvailable => WikiBlockedReason is null;

    /// <summary>칩을 누를 수 있다: 쓸 수 있고, 실행 중이 아니며, 붙이는 중도 아니다.</summary>
    public bool WikiChipEnabled => WikiAvailable && CanType && !_wikiBusy;

    /// <summary>칩 글: 「위키: 업무 위키 ▾」 또는 「위키 ▾」.</summary>
    public string WikiChipText => ActiveWiki is { } active ? WikiText.F(WikiText.ChipActive, active.Name) : WikiText.L(WikiText.ChipNone);

    /// <summary>칩 툴팁: 쓸 수 없으면 까닭, 켜진 위키가 있으면 그 폴더, 아니면 안내.</summary>
    public string WikiChipTip => WikiBlockedReason ?? (ActiveWiki is { } active ? active.Folder : WikiText.L(WikiText.ChipTip));

    /// <summary>위키 칩이 켜져 있다(질문이 위키로 간다).</summary>
    public bool HasActiveWiki => ActiveWiki is not null && WikiAvailable;

    /// <summary>칩·메뉴가 보는 값을 다시 알린다(설정이 바뀜·대상이 바뀜·흐름이 붙음).</summary>
    public void RefreshWiki()
    {
        OnPropertyChanged(nameof(ActiveWiki));
        OnPropertyChanged(nameof(WikiBlockedReason));
        OnPropertyChanged(nameof(WikiAvailable));
        OnPropertyChanged(nameof(WikiChipEnabled));
        OnPropertyChanged(nameof(WikiChipText));
        OnPropertyChanged(nameof(WikiChipTip));
        OnPropertyChanged(nameof(HasActiveWiki));
    }

    /// <summary>
    /// 칩 메뉴: 등록한 위키(이름, 켜진 것에 체크) · 위키 없이 · 구분선 · 위키 붙이기… · (켜진 위키가 있으면) 방식 바꾸기… · 이름 바꾸기… · 이 위키 지우기.
    /// 방식 바꾸기…는 방식 고르기 창을 다시 여는 것이라 늘 보인다(메뉴를 열 때 폴더를 살피지 않는다; 쓸 수 없는 방식은 창에서 꺼져 보인다).
    /// 같은 폴더를 쓰는 위키가 둘 이상이면 그 줄들에 방식을 작게 덧붙인다(<see cref="WikiMenuChoice.Hint"/>, 설계 결정 16).
    /// </summary>
    public IReadOnlyList<WikiMenuChoice> BuildWikiMenu()
    {
        var wiki = WikiSettings;
        var active = wiki.ActiveFor(ConnectionIdProvider());
        var items = new List<WikiMenuChoice>();
        items.AddRange(wiki.Entries.Select(e => new WikiMenuChoice(
            WikiMenuAction.Select,
            e.Name,
            e.Id,
            e.Id == active?.Id,
            e.Folder,
            wiki.Entries.Count(o => WikiAttachFlow.SameFolder(o.Folder, e.Folder)) > 1 ? WikiText.Mode(e.Mode, e.SkillName, e.IndexPath) : null)));
        items.Add(new WikiMenuChoice(WikiMenuAction.None, WikiText.L(WikiText.MenuNone), IsChecked: active is null));
        items.Add(new WikiMenuChoice(WikiMenuAction.Separator, string.Empty));
        items.Add(new WikiMenuChoice(WikiMenuAction.Attach, WikiText.L(WikiText.MenuAttach)));
        if (active is not null)
        {
            items.Add(new WikiMenuChoice(WikiMenuAction.SwitchMode, WikiText.L(WikiText.MenuSwitchMode), active.Id));
            items.Add(new WikiMenuChoice(WikiMenuAction.Rename, WikiText.L(WikiText.MenuRename), active.Id));
            items.Add(new WikiMenuChoice(WikiMenuAction.Remove, WikiText.L(WikiText.MenuRemove), active.Id));
        }

        return items;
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
        await RunWikiAsync(async ct =>
        {
            switch (choice.Action)
            {
                case WikiMenuAction.Select:
                    await flow.SetActiveAsync(connection, choice.Id, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.None:
                    await flow.SetActiveAsync(connection, null, ct).ConfigureAwait(true);
                    break;
                case WikiMenuAction.Attach:
                    ShowAttachResult(await flow.AttachAsync(null, connection, ct).ConfigureAwait(true));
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
        await RunWikiAsync(async ct => ShowAttachResult(await flow.AttachAsync(folder, connection, ct).ConfigureAwait(true))).ConfigureAwait(true);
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
