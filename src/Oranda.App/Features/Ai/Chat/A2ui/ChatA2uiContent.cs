using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.A2ui;
using Oranda.Core.Ai.Gate;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>
/// A2UI 블록이 든 답 하나의 화면 상태. 글 조각이 오면 <see cref="Append"/> 로 이어 붙이고, 블록은 닫힌 때 한 번만 대화의 화면들(<see cref="A2uiConversation"/>)에 적용한다.
/// 조각이 올 때마다 대화 줄을 새로 만들면 그리던 화면(고르던 탭, 글 칸의 초점)이 사라지므로 줄은 그대로 두고 <see cref="Parts"/> 만 바꾼다.
/// </summary>
public sealed class ChatA2uiContent(A2uiConversation surfaces, IA2uiHost host, LiteralVault? vault = null, IChatSqlActions? sqlActions = null)
{
    private readonly A2uiSplitter _splitter = new();
    private readonly StringBuilder _source = new();

    /// <summary>보이는 차례대로의 조각(<see cref="ChatA2uiText"/> 또는 <see cref="ChatA2uiBlock"/>).</summary>
    public ObservableCollection<ObservableObject> Parts { get; } = [];

    /// <summary>받은 글 그대로(자리표시를 되돌리지 않은).</summary>
    public string Source => _source.ToString();

    public bool IsCompleted { get; private set; }

    public LiteralVault? Vault => vault;

    public IChatSqlActions? SqlActions => sqlActions;

    public void Append(string delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        _source.Append(delta);
        _splitter.Append(delta);
        Sync();
    }

    /// <summary>답이 끝났다(끝남·멈춤·오류). 닫는 태그만 빠진 블록은 그리고, 끊긴 블록은 그렇게 알린다.</summary>
    public void Complete()
    {
        if (IsCompleted)
        {
            return;
        }

        IsCompleted = true;
        _splitter.Complete();
        Sync();
    }

    // 나눈 조각과 화면 조각은 자리로 짝이 맞는다: 앞의 조각은 바뀌지 않고 마지막 조각만 자라거나 닫힌다.
    private void Sync()
    {
        var parts = _splitter.Parts;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.Text is { } text)
            {
                var shown = vault?.RestoreForDisplay(text) ?? text;
                if (i < Parts.Count && Parts[i] is ChatA2uiText existing)
                {
                    existing.Text = shown;
                }
                else
                {
                    Place(i, new ChatA2uiText(shown, sqlActions));
                }

                continue;
            }

            if (i >= Parts.Count || Parts[i] is not ChatA2uiBlock block)
            {
                block = new ChatA2uiBlock(host, vault, sqlActions);
                Place(i, block);
            }

            if (!block.IsPending || (!part.Closed && !IsCompleted))
            {
                continue;
            }

            block.Show(part.Closed || A2uiReader.Read(part.Json!).Error is null
                ? surfaces.Apply(part.Json!)
                : new A2uiBlock(part.Json!, [], [], new A2uiError(A2uiError.InvalidJson, "The block ended before </a2ui-json>.")),
                truncated: !part.Closed);
        }

        while (Parts.Count > parts.Count)
        {
            Parts.RemoveAt(Parts.Count - 1);
        }
    }

    private void Place(int index, ObservableObject part)
    {
        if (index < Parts.Count)
        {
            Parts[index] = part;
        }
        else
        {
            Parts.Add(part);
        }
    }
}

/// <summary>블록 앞뒤의 보통 글(Markdown).</summary>
public sealed partial class ChatA2uiText(string text, IChatSqlActions? sqlActions) : ObservableObject
{
    [ObservableProperty]
    private string _text = text;

    public IChatSqlActions? SqlActions { get; } = sqlActions;
}

/// <summary>화면 하나를 그리는 데 드는 것. 고른 탭·편 상자처럼 AI 에게 보내지 않는 상태도 여기에 두어 다시 그려도 남는다.</summary>
public sealed class ChatA2uiScreen(A2uiSurface surface, IA2uiHost host, LiteralVault? vault, IChatSqlActions? sqlActions)
{
    public A2uiSurface Surface { get; } = surface;

    public IA2uiHost Host { get; } = host;

    public LiteralVault? Vault { get; } = vault;

    public IChatSqlActions? SqlActions { get; } = sqlActions;

    /// <summary>부품 자리 → 고른 탭 번호.</summary>
    internal Dictionary<string, int> Tabs { get; } = new(StringComparer.Ordinal);

    /// <summary>펴 놓은 상자(Modal)의 자리.</summary>
    internal HashSet<string> Opened { get; } = new(StringComparer.Ordinal);

    /// <summary>사용자가 만진 입력의 자리: 만지기 전에는 검사에 걸린 까닭을 보이지 않는다.</summary>
    internal HashSet<string> Touched { get; } = new(StringComparer.Ordinal);
}

/// <summary>A2UI 블록 하나: 만드는 중이거나, 화면(들)이거나, 앞 화면을 고쳤다는 줄이거나, 그리지 못한 까닭.</summary>
public sealed partial class ChatA2uiBlock(IA2uiHost host, LiteralVault? vault, IChatSqlActions? sqlActions) : ObservableObject
{
    private A2uiSurface? _updated;

    [ObservableProperty]
    private bool _isPending = true;

    [ObservableProperty]
    private IReadOnlyList<ChatA2uiScreen> _screens = [];

    /// <summary>앞에서 만든 화면을 이 블록이 고쳤다.</summary>
    [ObservableProperty]
    private bool _hasUpdated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ErrorTitle), nameof(ErrorDetail))]
    private A2uiError? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorTitle))]
    private bool _isTruncated;

    [ObservableProperty]
    private string _raw = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RawToggleText))]
    private bool _showRaw;

    public IA2uiHost Host { get; } = host;

    public bool HasError => Error is not null;

    public string ErrorTitle => A2uiText.L(IsTruncated ? A2uiText.Truncated : A2uiText.Failed);

    /// <summary>까닭은 AI 에게 돌려보내는 글(영어)과 같다: 사용자가 고칠 일이 아니라 작게 보인다.</summary>
    public string ErrorDetail => Error is { } error ? error.Message + (error.Path is { Length: > 1 } path ? " (" + path + ")" : string.Empty) : string.Empty;

    public string RawToggleText => A2uiText.L(ShowRaw ? A2uiText.HideRaw : A2uiText.ShowRaw);

    internal void Show(A2uiBlock block, bool truncated)
    {
        Raw = vault?.RestoreForDisplay(block.Raw) ?? block.Raw;
        Screens = [.. block.Created.Where(s => !s.IsClosed).Select(s => new ChatA2uiScreen(s, Host, vault, sqlActions))];
        _updated = block.Updated.Count > 0 ? block.Updated[^1] : null;
        HasUpdated = _updated is not null;
        IsTruncated = truncated && block.Error is not null;
        Error = block.Error;
        IsPending = false;
    }

    [RelayCommand]
    private void ToggleRaw() => ShowRaw = !ShowRaw;

    [RelayCommand]
    private void Reveal()
    {
        if (_updated is { } surface)
        {
            Host.Reveal(surface);
        }
    }

    [RelayCommand]
    private void AskFix()
    {
        if (Error is { } error && Host.CanSend)
        {
            Host.Send(A2uiOutbound.Error(error, A2uiText.L(A2uiText.FixRequest)));
        }
    }
}
