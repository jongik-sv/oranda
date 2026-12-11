using System.Runtime.CompilerServices;
using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Tests.Ai.Cli;

/// <summary>시험 프로세스에서는 로그인 셸을 띄우지 않는다(기본 생성자로 만든 드라이버도 현재 PATH 를 쓴다).</summary>
internal static class LoginShellPathTestSetup
{
#pragma warning disable CA2255 // 시험 어셈블리 전체에 필요한 한 번짜리 초기화
    [ModuleInitializer]
    internal static void Init() => LoginShellPath.Disabled = true;
#pragma warning restore CA2255
}
