using System.Runtime.CompilerServices;
using Oranda.Platform.Ai.Cli;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>시험 프로세스에서는 로그인 셸을 띄우지 않는다(앱 구성으로 만든 AI 드라이버·시작 때 미리 읽기도 현재 PATH 를 쓴다).</summary>
internal static class LoginShellPathTestSetup
{
#pragma warning disable CA2255 // 시험 어셈블리 전체에 필요한 한 번짜리 초기화
    [ModuleInitializer]
    internal static void Init() => LoginShellPath.Disabled = true;
#pragma warning restore CA2255
}
