using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Localization;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant;

/// <summary>
/// <see cref="AppRequestRoute"/> 가 아는 이름을 앱에서 모은다: 등록된 명령·도구 창의 제목과 채팅이 바꿀 수 있는 설정의 이름·흔히 쓰는 말.
/// 화면 언어와 상관없이 한국어 제목을 쓴다(부탁하는 말을 한국어로 읽는다). 셸이 아직 없으면 설정 이름만 안다.
/// </summary>
internal static class AppRequestNames
{
    public static AppRequestRoute CreateRoute(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var commands = (services.GetService(typeof(ICommandRegistry)) as ICommandRegistry)?.Commands ?? [];
        var panels = (services.GetService(typeof(IToolPanelRegistry)) as IToolPanelRegistry)?.Panels ?? [];
        return new AppRequestRoute(
            [
                .. commands.Select(c => Korean("Cmd." + c.Id)).OfType<string>(),
                .. panels.Where(p => !p.DevBuildOnly).Select(p => Korean("Panel." + p.Id)).OfType<string>(),
            ],
            [.. SettingCatalog.All.SelectMany(s => s.Words.Prepend(s.Label))],
            [.. SettingCatalog.All.SelectMany(s => s.Choices ?? []).SelectMany(c => c.Words.Append(c.Label).Append(c.Value))]);
    }

    private static string? Korean(string key) => StringCatalog.Get("ko", key);
}
