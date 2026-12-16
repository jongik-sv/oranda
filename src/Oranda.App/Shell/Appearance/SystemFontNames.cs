using Avalonia.Media;

namespace Oranda.App.Shell.Appearance;

/// <summary>이 PC 에 깔린 글꼴 이름. 설정 창의 글꼴 칸과 채팅의 글꼴 바꾸기가 같은 목록을 본다. UI 스레드에서 부른다.</summary>
internal static class SystemFontNames
{
    public static IEnumerable<string> Get() => FontManager.Current.SystemFonts.Select(f => f.Name);
}
