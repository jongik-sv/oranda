namespace Oranda.Core.Ai.Wiki;

/// <summary>위키 실행 자식이 받는 Python 인코딩 변수 하나.</summary>
/// <param name="Name">변수 이름.</param>
/// <param name="Value">자식이 받는 값.</param>
/// <param name="Inherited">참이면 사용자가 정해 둔 값을 그대로 물려준 것이고, 거짓이면 Oranda 가 넣은 값이다.</param>
public readonly record struct WikiRunVariable(string Name, string Value, bool Inherited);

/// <summary>
/// 위키 실행 자식(claude 와, 스킬이 부르는 Python 도구)의 Python 입출력 인코딩.
/// 문제 보고서(2026-12-21): Windows 에서 콘솔 인코딩이 cp949 라 Python 도구가 한글을 출력하다 UnicodeEncodeError 로 죽었다.
/// 부모(Oranda) 환경에 값이 없는 변수만 UTF-8 값을 넣고, 사용자가 정한 값은 덮지 않는다.
/// 다른 OS 에서는 이미 UTF-8 이라 넣어도 바뀌는 것이 없으므로 OS 를 가리지 않는다.
/// </summary>
public static class WikiRunEncoding
{
    /// <summary>Python UTF-8 모드(표준 입출력·파일 기본 인코딩을 UTF-8 로).</summary>
    public const string Utf8Mode = "PYTHONUTF8";

    /// <summary>Python 표준 입출력 인코딩.</summary>
    public const string IoEncoding = "PYTHONIOENCODING";

    /// <summary>넣는 변수와 값(이 순서로 보인다).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Defaults { get; } =
    [
        new(Utf8Mode, "1"),
        new(IoEncoding, "utf-8"),
    ];

    /// <summary>
    /// 자식이 받을 값을 정한다. 부모 값이 있으면(빈 글이 아니면) 그 값을 물려주고, 없으면 <see cref="Defaults"/> 의 값을 넣는다.
    /// </summary>
    /// <param name="inherited">부모 환경 변수 조회(보통 <see cref="Environment.GetEnvironmentVariable(string)"/>, 시험은 가짜를 넣는다).</param>
    public static IReadOnlyList<WikiRunVariable> Resolve(Func<string, string?> inherited)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        return
        [
            .. Defaults.Select(d => inherited(d.Key) is { Length: > 0 } own
                ? new WikiRunVariable(d.Key, own, Inherited: true)
                : new WikiRunVariable(d.Key, d.Value, Inherited: false)),
        ];
    }
}
