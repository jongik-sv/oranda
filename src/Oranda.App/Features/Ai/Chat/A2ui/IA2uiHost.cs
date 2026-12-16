using System.ComponentModel;
using Oranda.Core.Ai.A2ui;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>
/// AI 가 만든 화면이 앱에 부탁할 수 있는 일의 전부: 이어 말하기와 링크 열기. 앱 명령·SQL 실행·설정으로 가는 길은 일부러 두지 않는다.
/// </summary>
public interface IA2uiHost : INotifyPropertyChanged
{
    /// <summary>지금 이어 말할 수 있다(답하는 중이거나 보내기를 준비하는 중이 아니다). 바뀌면 알린다.</summary>
    bool CanSend { get; }

    /// <summary>「화면 보기」 를 눌렀다: 그 화면을 그리는 쪽이 보이는 자리로 옮긴다.</summary>
    event Action<A2uiSurface>? RevealRequested;

    void Send(A2uiOutbound message);

    /// <summary>http·https 주소를 브라우저로 연다. 그 밖의 주소는 열지 않고 false.</summary>
    bool OpenUrl(string url);

    void Reveal(A2uiSurface surface);
}
