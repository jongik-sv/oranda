using Avalonia;
using System;
using Velopack;

namespace Oranda.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // 위 규칙의 예외: Velopack 은 Main 첫 줄이어야 한다(TSK-10-06). 설치·제거 훅으로 실행되면 처리하고 프로세스를 끝내며,
        // 설치하지 않은 실행에서는 훅·업데이트 없이 돌아온다(Velopack 진단 로그 몇 줄은 남긴다). vpk pack 은 이 호출이 없으면 패키징을 멈춘다.
        // 시작 때 내려받아 둔 업데이트를 자동 적용하는 기본값(켜짐)은 끈다: 적용은 사용자가 고른 시점(종료할 때·지금 다시 시작)에만 하고,
        // 못 끝낸 업데이트는 상태 표시줄 「업데이트 x.y.z 준비됨」으로 보인다(Velopack.xml 1590행 SetAutoApplyOnStartup).
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

        var builder = BuildAvaloniaApp();
        PerfMarks.Mark("appbuilder");
        builder.StartWithClassicDesktopLifetime(args);

        // 업데이트 적용은 앱이 완전히 끝난 뒤에 예약한다(종료 확인을 통과했을 때만 값이 있다). 갱신기는 60초만 기다린다.
        Features.Update.UpdateService.Current?.CompleteExit();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        if (OperatingSystem.IsMacOS())
        {
            builder = builder.With(new AvaloniaNativePlatformOptions { RenderingMode = MacRendering(Environment.GetEnvironmentVariable("ORANDA_MAC_RENDERING")) });
        }
#if DEBUG
        builder = builder.WithDeveloperTools();
#endif
        return builder;
    }

    /// <summary>
    /// macOS 그리기 방식: 기본은 OpenGL → Metal → Software. Metal 에서는 다시 그릴 때마다(캐럿 깜박임·선택·마우스 올리기) 창 전체가
    /// 연해졌다 진해지는 일이 있어(사용자 제보 2026-12-11, Avalonia 의 CAMetalLayer 에 색 공간 지정이 없다) OpenGL 을 먼저 쓴다.
    /// 환경 변수 ORANDA_MAC_RENDERING(metal·opengl·software)으로 바꿀 수 있다.
    /// </summary>
    internal static AvaloniaNativeRenderingMode[] MacRendering(string? value) =>
        MacRenderingOverride(value) ?? [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software];

    /// <summary>ORANDA_MAC_RENDERING 값(metal·opengl·software)이 고른 그리기 방식. 비었거나 모르는 값이면 null(기본 순서를 쓴다).
    /// 캐럿이 깜박일 때 창 전체가 연해졌다 진해지는 증상이 그리기 방식 탓인지 가르는 데 쓴다.</summary>
    internal static AvaloniaNativeRenderingMode[]? MacRenderingOverride(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "metal" => [AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software],
        "opengl" => [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software],
        "software" => [AvaloniaNativeRenderingMode.Software],
        _ => null,
    };
}
