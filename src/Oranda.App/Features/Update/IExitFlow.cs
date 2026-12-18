namespace Oranda.App.Features.Update;

/// <summary>
/// 메인 창의 기존 닫기 흐름(저장 안 한 탭·미커밋 트랜잭션 확인, 전용 세션 정리, 레이아웃·작업 공간 저장)을 업데이트가 빌려 쓰는 입구.
/// 적용은 반드시 이 흐름을 모두 통과한 뒤에만 일어난다.
/// </summary>
public interface IExitFlow
{
    /// <summary>모든 종료 확인을 통과한 뒤, 창이 닫히기 직전에 부를 처리기를 등록한다(어떤 경로의 종료든 부른다).</summary>
    void OnExit(Action handler);

    /// <summary>창 닫기를 요청한다. 닫기 흐름을 통과해 앱이 끝나게 되면 true, 사용자가 취소하면 false.</summary>
    Task<bool> RequestExitAsync();
}
