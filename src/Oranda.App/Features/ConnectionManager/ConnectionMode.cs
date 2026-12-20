namespace Oranda.App.Features.ConnectionManager;

/// <summary>접속 방식(CONN-01). 저장 형식은 모두 <c>dataSource</c> 문자열 하나다.</summary>
public enum ConnectionMode
{
    /// <summary>호스트·포트·서비스 이름(또는 SID)을 따로 입력. 서비스 이름은 Easy Connect 문자열, SID 는 접속 기술자로 합쳐 저장.</summary>
    HostPortService,

    /// <summary>Easy Connect Plus 문자열을 그대로 입력(<c>host:port/service?옵션</c>, <c>tcps://…</c>, 접속 기술자 포함).</summary>
    EasyConnect,

    /// <summary>tnsnames.ora 별칭(+ TNS 디렉터리).</summary>
    TnsAlias,
}
