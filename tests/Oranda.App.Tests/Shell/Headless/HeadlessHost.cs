using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Oranda.App.Shell.Composition;
using Oranda.App.Views;

namespace Oranda.App.Tests.Shell.Headless;

/// <summary>Headless 시험용 앱 구성(TRD 11). 실제 <see cref="Oranda.App.App"/> 의 스타일·리소스를 그대로 쓴다.</summary>
public static class HeadlessAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<Oranda.App.App>();

        // 화면 PNG 를 뽑을 때만(ORANDA_RENDER_DIR 가 있을 때) Skia 로 실제 픽셀을 그린다. 평소 시험은 그리지 않는 헤드리스 그리기를 쓴다.
        return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORANDA_RENDER_DIR"))
            ? builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            : builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>한 시험 프로세스에서 Avalonia UI 스레드 하나를 공유한다. 본문은 모두 UI 스레드에서 돈다.</summary>
public static class HeadlessHost
{
    // 기본 격리(PerTest)는 Dispatch 마다 Application·Dispatcher 를 새로 만든다. 그 설정 틈에 병렬로 도는 다른 시험이 Dispatcher.UIThread 를
    // 먼저 건드리면 새 디스패처를 그 스레드가 소유해 VerifyAccess 가 간헐로 실패한다. 앱 하나를 계속 쓰면 설정이 한 번뿐이다.
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(
        () => HeadlessUnitTestSession.StartNew(typeof(HeadlessAppBuilder), AvaloniaTestIsolationLevel.PerAssembly));

    /// <summary>세션을 띄우고 첫 Dispatch 까지 기다린다(시험 프레임워크가 시험 전에 한 번 부른다).</summary>
    internal static void WarmUp() => Session.Value.Dispatch(() => { }, CancellationToken.None).GetAwaiter().GetResult();

    public static Task Run(Func<Task> body) =>
        Session.Value.Dispatch(
            async () =>
            {
                ResetLanguage();
                await body();
                return true;
            },
            CancellationToken.None);

    public static Task Run(Action body) =>
        Session.Value.Dispatch(
            () =>
            {
                ResetLanguage();
                body();
            },
            CancellationToken.None);

    /// <summary>
    /// 모든 Headless 시험 본문 앞에서 UI 스레드에 남은 늦은 작업(앞 셸의 ApplyLanguage 등)을 비우고 화면 글자 조회를 새 한국어로 다시 묶는다.
    /// LiteralTranslator 는 프로세스에 하나라, 앞 시험의 셸이 늦게 받은 언어 알림이 영어로 바꿔 놓으면 한국어를 단정하는 시험이 부하 때 간헐로 실패한다.
    /// 영어를 쓰는 시험은 본문 안에서 스스로 묶으므로 영향이 없다.
    /// </summary>
    private static void ResetLanguage()
    {
        Dispatcher.UIThread.RunJobs();
        Oranda.App.Features.Localization.LiteralTranslator.Install(new Oranda.App.Shell.ShellText(language: "ko"));
    }

    /// <summary>UI 스레드의 대기 작업을 <paramref name="rounds"/> 번 비운다. UI 스레드에서만 부른다(아니면 소유 스레드 예외).</summary>
    public static void Pump(int rounds = 1)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary><see cref="Pump"/> 와 같되, 지금 스레드가 UI 스레드가 아니면 아무것도 하지 않는다(본문이 <see cref="Run(Func{Task})"/> 밖일 수 있는 시험용).</summary>
    public static void PumpIfOnUiThread()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>창 배치를 갱신하고 대기 작업을 비우기를 <paramref name="rounds"/> 번 되풀이한다(배치가 몇 단계에 걸쳐 끝나는 화면용).</summary>
    public static void Settle(Avalonia.Controls.Window window, int rounds = 4)
    {
        for (var i = 0; i < rounds; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>
    /// 조건이 될 때까지 기다린다(시간 제한은 부하 큰 PC 용으로 넉넉히, 정상 경로는 바로 끝난다). UI 스레드에서 불렀을 때만 UI 작업을 직접 처리한다.
    /// 시험 본문이 <see cref="Run(Func{Task})"/> 밖(xunit 스레드)이면 RunJobs 가 소유 스레드 예외를 내므로 조건만 기다린다.
    /// </summary>
    public static async Task WaitUntil(Func<bool> condition, int timeoutMs = 30000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("조건이 시간 안에 참이 되지 않았다.");
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.RunJobs();
            }

            await Task.Delay(10);
        }
    }
}

/// <summary>
/// 임시 데이터 폴더로 앱 전체(조립·메인 창)를 띄우는 도구. 같은 폴더로 다시 만들면 「재시작」이다.
/// 기본은 「모든 기능 쓰기」로 띄운다(D-013 뒤 설정 없음 = SQL 개발자라 튜닝·모니터·MyBatis·PL/SQL 명령이 빠진다):
/// 폴더에 settings.json 이 없을 때만 <c>features.allFeatures = true</c> 한 줄을 써 둔다. 설정 없음(기본 Role)을 시험하려면 <c>allFeatures: false</c>.
/// </summary>
public sealed class ShellHarness : IDisposable
{
    /// <summary>「모든 기능 쓰기」만 적은 settings.json 글.</summary>
    public const string AllFeaturesSettingsJson = "{\"schemaVersion\":1,\"features\":{\"allFeatures\":true}}";

    private readonly bool _ownsDirectory;

    private readonly Oranda.App.Features.SqlEditor.SqlEditorHost _previousHost;

    private readonly StartupStatics _previousStatics = StartupStatics.Capture();

    private readonly AppearanceResources _previousAppearance = AppearanceResources.Capture();

    public ShellHarness(string? dataDirectory = null, bool show = true, bool nativeMenu = false, bool allFeatures = true)
    {
        _ownsDirectory = dataDirectory is null;
        DataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "oranda-shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        var settingsFile = Path.Combine(DataDirectory, "settings.json");
        if (allFeatures && !File.Exists(settingsFile))
        {
            File.WriteAllText(settingsFile, AllFeaturesSettingsJson);
        }
        Services = AppComposition.Create(new AppCompositionOptions { DataDirectory = DataDirectory, DevBuild = true });

        // 편집기 호스트는 프로세스 정적이다. 앞 시험이 남긴 탭·결과가 새 셸(조회 결과 창)에 보이지 않게 셸마다 새로 둔다.
        Oranda.App.Features.ExecutionPlan.PlanPanelViewModel.Instance?.Dispose(); // 계획 창 모델도 프로세스 정적이다: 앞 셸의 것이 남으면 계획 명령이 닫힌 셸의 모델에 쓴다
        _previousHost = Oranda.App.Features.SqlEditor.SqlEditorHost.Current;
        Oranda.App.Features.SqlEditor.SqlEditorHost.Current = new Oranda.App.Features.SqlEditor.SqlEditorHost();
        Window = new MainWindow { UseNativeMenu = nativeMenu };
        ((Oranda.App.App)Application.Current!).Start(Services, Window);
        if (show)
        {
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }
    }

    public string DataDirectory { get; }

    public ServiceContainer Services { get; }

    public MainWindow Window { get; }

    public T Get<T>()
        where T : class => Services.GetRequiredService<T>();

    public void Dispose()
    {
        Window.CloseWithoutSaving();
        Dispatcher.UIThread.RunJobs();
        (Application.Current as Oranda.App.App)?.ReleaseServices(Services);
        Services.Dispose();
        Oranda.App.Features.ExecutionPlan.PlanPanelViewModel.Instance?.Dispose();
        Oranda.App.Features.SqlEditor.SqlEditorHost.Current = _previousHost;
        _previousStatics.Restore();
        _previousAppearance.Restore();
        if (_ownsDirectory)
        {
            try
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>
/// 앱 시작 작업(<see cref="Oranda.App.Features.Diagnostics.EditorDiagnosticsStartup"/>·<see cref="Oranda.App.Features.ResultGrid.ResultGridSettingsStartup"/>)이
/// 프로세스 정적 값에 그 앱의 서비스·설정을 묶는다. 하네스가 끝난 뒤에도 남으면 뒤 시험이 닫힌 컨테이너·남의 설정을 읽는다
/// (예: 앞 시험이 저장한 「열 필터 끔」 으로 결과 영역이 시작, 닫힌 컨테이너로 점검 세션 조회). 하네스는 시작 전 값을 잡아 두고 끝날 때 되돌린다(ci-flaky F10).
/// 시작 작업에 정적 대입을 더하면 여기에도 더한다.
/// </summary>
internal sealed record StartupStatics(
    Func<Oranda.Core.Language.ILanguageService?> LanguageServiceProvider,
    Func<Oranda.Core.Language.ILintService?> LintServiceProvider,
    Func<Oranda.Core.Sessions.ISession?> LintSessionProvider,
    Func<bool> LintEnabledProvider,
    Func<int>? LocalSortMaxRowsProvider,
    Func<Oranda.Core.Grid.ResultPageCacheOptions>? CacheOptionsProvider,
    Func<bool>? ColumnFilterDefaultProvider,
    Func<bool, Task>? ColumnFilterDefaultSaver,
    Func<bool, bool>? CodeLookupDefaultProvider,
    Func<bool, bool, Task>? CodeLookupDefaultSaver,
    Oranda.App.Features.ResultGrid.ICodeNameSource? CodeNames,
    Func<string, Oranda.App.Shell.IShellText, string?>? TitleOverride)
{
    public static StartupStatics Capture() => new(
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LanguageServiceProvider,
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintServiceProvider,
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintSessionProvider,
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintEnabledProvider,
        Oranda.App.Features.ResultGrid.ResultGridModel.LocalSortMaxRowsProvider,
        Oranda.App.Features.ResultGrid.ResultGridModel.CacheOptionsProvider,
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.ColumnFilterDefaultProvider,
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.ColumnFilterDefaultSaver,
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.CodeLookupDefaultProvider,
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.CodeLookupDefaultSaver,
        Oranda.App.Features.ResultGrid.ResultGridCommands.CodeNames,
        Oranda.App.Shell.ShellText.TitleOverride);

    public void Restore()
    {
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LanguageServiceProvider = LanguageServiceProvider;
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintServiceProvider = LintServiceProvider;
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintSessionProvider = LintSessionProvider;
        Oranda.App.Features.Diagnostics.EditorDiagnostics.LintEnabledProvider = LintEnabledProvider;
        Oranda.App.Features.ResultGrid.ResultGridModel.LocalSortMaxRowsProvider = LocalSortMaxRowsProvider;
        Oranda.App.Features.ResultGrid.ResultGridModel.CacheOptionsProvider = CacheOptionsProvider;
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.ColumnFilterDefaultProvider = ColumnFilterDefaultProvider;
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.ColumnFilterDefaultSaver = ColumnFilterDefaultSaver;
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.CodeLookupDefaultProvider = CodeLookupDefaultProvider;
        Oranda.App.Features.ResultGrid.SqlResultPaneViewModel.CodeLookupDefaultSaver = CodeLookupDefaultSaver;
        Oranda.App.Features.ResultGrid.ResultGridCommands.CodeNames = CodeNames; // 실행 명령 설치가 그 앱 컨테이너로 만든 풀이기
        Oranda.App.Shell.ShellText.TitleOverride = TitleOverride;
    }
}

/// <summary>
/// 편집기·그리드 글꼴과 들여쓰기 칸 수는 앱 리소스(프로세스에 하나)다. 설정을 저장하는 시험(예: 들여쓰기 2칸)이 남긴 값을 뒤 시험의 편집기가 읽지 않게
/// 하네스가 시작 전 값을 잡아 두고 끝날 때 되돌린다(MultiCaretTests 의 Tab 시험이 1칸만 넣어 간헐로 떨어졌다).
/// </summary>
internal sealed record AppearanceResources(IReadOnlyDictionary<string, object?> Values)
{
    private static readonly string[] Keys =
    [
        Oranda.App.Shell.Appearance.ThemeService.UiFontSizeBaseKey,
        Oranda.App.Shell.Appearance.ThemeService.UiFontSizeSmallKey,
        Oranda.App.Shell.Appearance.ThemeService.TabHeaderFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.EditorFontFamilyKey,
        Oranda.App.Shell.Appearance.ThemeService.EditorFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.EditorTabSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.GridFontFamilyKey,
        Oranda.App.Shell.Appearance.ThemeService.GridFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.GridSmallFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.PaneHeaderHeightKey,
        Oranda.App.Shell.Appearance.ThemeService.DockFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.ControlFontSizeKey,
        Oranda.App.Shell.Appearance.ThemeService.ToolTipFontSizeKey,
        .. Oranda.App.Shell.Appearance.UiFont.Steps.Select(Oranda.App.Shell.Appearance.UiFont.Key),
    ];

    public static AppearanceResources Capture() =>
        new(Keys.ToDictionary(k => k, k => Application.Current!.Resources.TryGetValue(k, out var value) ? value : null));

    public void Restore()
    {
        var resources = Application.Current!.Resources;
        foreach (var (key, value) in Values)
        {
            if (value is not null && !(resources.TryGetValue(key, out var now) && Equals(now, value)))
            {
                resources[key] = value;
            }
        }
    }
}
