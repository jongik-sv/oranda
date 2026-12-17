namespace Oranda.Core.Ai;

/// <summary>
/// 사용자가 손으로 적는 모델 이름(<c>opus</c>, <c>claude-sonnet-5-5</c>, <c>us.anthropic.…:0</c>, <c>…[1m]</c>). 실행 인자(<c>--model</c>)로 가므로
/// 옵션으로 읽힐 수 있는 <c>-</c> 로 시작하는 글과 공백·제어 글자가 든 글은 받지 않는다.
/// </summary>
public static class AiModelName
{
    /// <summary>모델 이름의 최대 길이(Bedrock ARN 을 담을 만큼).</summary>
    public const int MaxLength = 200;

    /// <summary>앞뒤 공백을 뺀 이름. 비었거나 쓸 수 없으면 null.</summary>
    public static string? Clean(string? text) =>
        text?.Trim() is { Length: > 0 } name && IsValid(name) ? name : null;

    /// <summary>모델 이름으로 쓸 수 있는가: 글자·숫자로 시작하고 글자·숫자·<c>. _ : / [ ] @ -</c> 만.</summary>
    public static bool IsValid(string? name) =>
        name is { Length: > 0 and <= MaxLength }
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '/' or '[' or ']' or '@' or '-');
}
