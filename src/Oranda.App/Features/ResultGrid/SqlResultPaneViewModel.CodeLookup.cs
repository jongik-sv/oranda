using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.ResultGrid;

// SqlResultPaneViewModel 의 일부: 코드 값 풀이(idea §2.4, 결과 탭 줄의 「코드 값 풀이」 단추).
public sealed partial class SqlResultPaneViewModel
{
    /// <summary>
    /// 새 편집기 결과가 시작할 때의 코드 값 풀이 상태를 읽는 함수. 인자는 운영 접속인가 — 운영 접속은 따로 기억한다
    /// (설정 <c>grid.codeLookupEnabled</c>·<c>grid.codeLookupOnProduction</c>). 시작 때 설정 서비스가 채운다. 비어 있으면 운영이 아닌 접속만 켬.
    /// </summary>
    public static Func<bool, bool>? CodeLookupDefaultProvider { get; set; }

    /// <summary>단추로 바꾼 상태를 설정에 저장하는 함수(운영 접속인가, 켬). 시작 때 설정 서비스가 채운다.</summary>
    public static Func<bool, bool, Task>? CodeLookupDefaultSaver { get; set; }

    private bool _codeLookupEnabled;
    private bool _codeLookupProduction;
    private ISession? _codeSession;
    private ICodeNameSource? _codeSource;
    private CancellationTokenSource? _codeCts;
    private CodeLookupRun? _codeRun;

    /// <summary>이 결과 영역에서 코드 값 풀이를 쓸 수 있다(결과를 만든 세션을 아는 편집기 결과 탭).</summary>
    public bool CodeLookupAvailable => _codeSession is not null && _codeSource is not null;

    /// <summary>
    /// 외래키 열 옆에 부모 테이블의 이름을 흐리게 덧붙인다(<c>10 (영업부)</c>). 복사·내보내기에는 들어가지 않는다.
    /// 같은 영역에서 결과를 바꿔도(거르기·서버 정렬) 이어지고, 새 문장의 결과는 마지막으로 고른 상태로 시작한다(운영 접속은 따로, 기본 꺼짐).
    /// </summary>
    public bool CodeLookupEnabled => _codeLookupEnabled;

    /// <summary>이 결과를 만든 세션(코드 값 풀이에 쓴다). 모르면 null. 외래키 따라가기로 연 새 탭이 이어받는다.</summary>
    public ISession? CodeLookupSession => _codeSession;

    /// <summary>지금 하고 있는 풀이 일(시험이 기다린다).</summary>
    internal Task CodeLookupWork => _codeRun?.Work ?? Task.CompletedTask;

    /// <summary>
    /// 편집기 결과 탭이 결과를 만든 세션과 풀이 서버 쪽을 알려 준다(결과를 넣기 전에 부른다). 시작 상태는 마지막으로 고른 상태(운영 접속은 따로).
    /// 세션이나 서버 쪽이 없으면 이 영역은 풀이하지 않는다(단추가 꺼진다).
    /// </summary>
    public void UseCodeLookup(ISession? session, ICodeNameSource? source)
    {
        _codeSession = session;
        _codeSource = source;
        _codeLookupProduction = session?.Profile.Environment == ConnectionEnvironment.Production;
        _codeLookupEnabled = CodeLookupAvailable && (CodeLookupDefaultProvider?.Invoke(_codeLookupProduction) ?? !_codeLookupProduction);
        OnPropertyChanged(nameof(CodeLookupAvailable));
        OnPropertyChanged(nameof(CodeLookupEnabled));
    }

    /// <summary>코드 값 풀이를 켜거나 끈다(결과 탭 줄 단추). 켜면 이미 받은 행부터 풀이하고, 끄면 덧붙인 이름을 지운다. 바꾼 상태는 설정에 남긴다.</summary>
    public async Task SetCodeLookupEnabledAsync(bool enabled)
    {
        if (!CodeLookupAvailable || _codeLookupEnabled == enabled)
        {
            return;
        }

        _codeLookupEnabled = enabled;
        OnPropertyChanged(nameof(CodeLookupEnabled));
        if (enabled)
        {
            StartCodeLookup();
        }
        else
        {
            StopCodeLookup(clear: true);
        }

        if (CodeLookupDefaultSaver is { } save)
        {
            try
            {
                await save(_codeLookupProduction, enabled).ConfigureAwait(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 저장하지 못해도 이 결과의 상태는 바뀌었다. 설정은 앞의 값 그대로라 새로 여는 결과부터는 이전 상태다.
            }
        }
    }

    /// <summary>지금 결과로 풀이를 시작한다(새 결과를 붙인 뒤·켰을 때). 질의 문장이 만든 결과만 한다.</summary>
    private void StartCodeLookup()
    {
        StopCodeLookup(clear: false);
        if (!_codeLookupEnabled || _model is not { HasResult: true } m || _codeSession is not { } session || _codeSource is not { } source
            || Statement is not { Kind: StatementKind.Query } query)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _codeCts = cts;
        _codeRun = new CodeLookupRun(m, source, session, query, cts.Token);
        _codeRun.Start();
    }

    /// <summary>도는 풀이를 멈춘다. <paramref name="clear"/> 면 덧붙인 이름도 지운다(결과를 바꿀 때는 모델이 함께 사라진다).</summary>
    private void StopCodeLookup(bool clear)
    {
        _codeRun?.Stop();
        _codeRun = null;
        if (_codeCts is { } cts)
        {
            _codeCts = null;
            cts.Cancel(); // Dispose 하지 않는다: 뒤에서 도는 질의·기다림이 아직 토큰을 볼 수 있다(타이머 없는 CTS 는 정리할 자원이 없다)
        }

        if (clear)
        {
            _model?.SetCodeNames(null);
        }
    }
}
