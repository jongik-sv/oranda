using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.ConnectionManager;

// 소유: TSK-03-04. 접속 관리자 사용성 개선(찾기·묶기·정렬, 행 동작·단축키, 접속 시험, 연결 문자열, 편집 상태, 배치) 시험.
// 서비스·가짜 저장소는 ConnectionManagerTests.cs 의 ServiceFixture 를 같이 쓴다.

/// <summary>접속 시험 가짜 도구: 받은 프로필·비밀번호를 적어 두고 <see cref="Behavior"/> 대로 답한다(기본은 26ai 성공). <see cref="FakeConnectionProbe"/> 가 위임한다.</summary>
internal sealed class StubConnectionTester
{
    public Func<ConnectionProfile, string, CancellationToken, Task<ServerProbeResult>> Behavior { get; set; } =
        (_, _, _) => Task.FromResult(ServerProbeResult.Ok("23.26.0.0.0"));

    public List<(ConnectionProfile Profile, string Password)> Calls { get; } = [];

    public Task<ServerProbeResult> ProbeAsync(ConnectionProfile profile, string password, CancellationToken ct)
    {
        Calls.Add((profile, password));
        return Behavior(profile, password, ct);
    }

    /// <summary>서버 오류 번호가 붙은 실패 결과(Oracle).</summary>
    public static ServerProbeResult Fail(int number, string message) =>
        ServerProbeResult.Fail(new Oranda.Core.Execution.DbError($"ORA-{number:00000}", message) { Number = number, Dbms = Dbms.Oracle }, message);
}

// 폼 높이를 픽셀로 단정하는 시험이 있다. 앱 리소스(글자 크기=UiScale)는 프로세스에 하나라서 병렬로 도는 설정·테마 시험이 그 값을 바꾸면 높이가 달라진다.
// 병렬 시험이 모두 끝난 뒤 따로 돌게 한다(앱 정적 상태를 쓰는 시험 묶음).
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class ConnectionManagerUxTests
{
    private static readonly DateTimeOffset Yesterday = DateTimeOffset.UtcNow.AddDays(-1);

    /// <summary>찾기·정렬 시험용 접속 넷: 그룹 둘(고객사·ADB), 그룹 없음 둘.</summary>
    private static async Task<ConnectionManagerViewModel> SeedAsync(ServiceFixture fx)
    {
        var s = fx.Service;
        var ct = CancellationToken.None;
        await s.SaveProfileAsync(new ConnectionProfile("ft-dev", "ft", "localhost:1522/FREEPDB1", LastConnectedAt: Yesterday), "pw", true, ct);
        await s.SaveProfileAsync(new ConnectionProfile("zeta", "hr", "db1.example.com:1521/HRPDB", LastConnectedAt: DateTimeOffset.UtcNow), null, false, ct);
        await s.SaveProfileAsync(new ConnectionProfile("운영DB", "scott", "prod.example.com:1521/ORCL", Environment: ConnectionEnvironment.Production, Group: "고객사"), null, false, ct);
        await s.SaveProfileAsync(new ConnectionProfile("sales", "admin", "SALES_HIGH", TnsAdmin: "/w", Group: "ADB"), null, false, ct);
        var vm = new ConnectionManagerViewModel(s);
        await vm.LoadAsync();
        return vm;
    }

    private static List<string> Titles(ConnectionManagerViewModel vm) =>
        [.. vm.AllNodes().Select(n => n.IsFolder ? "[" + n.Title + "]" : n.Title)];

    // ---------- 1. 찾기·묶기·정렬·마지막 접속 ----------

    [Fact]
    public async Task Groups_become_folders_on_top_and_ungrouped_profiles_stay_at_the_bottom()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);

        Assert.Equal(["[ADB]", "sales", "[고객사]", "운영DB", "ft-dev", "zeta"], Titles(vm));
        Assert.Equal("(1)", vm.Tree[0].Subtitle);
        Assert.All(vm.Tree.Where(n => n.IsFolder), f => Assert.True(f.IsExpanded));
    }

    [Theory]
    [InlineData("freepdb", "ft-dev")]
    [InlineData("SALES_high", "sales")]
    [InlineData("고객", "운영DB")]
    [InlineData("SCOTT", "운영DB")]
    [InlineData("db1.EXAMPLE", "zeta")]
    [InlineData("1522", "ft-dev")]
    public async Task Search_filters_by_name_user_host_service_alias_and_group_ignoring_case(string search, string expected)
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);

        vm.SearchText = search;

        var hit = Assert.Single(vm.AllNodes(), n => !n.IsFolder);
        Assert.Equal(expected, hit.Title);

        vm.SearchText = string.Empty;
        Assert.Equal(4, vm.AllNodes().Count(n => !n.IsFolder));
    }

    [Fact]
    public async Task Collapsed_folder_stays_collapsed_across_rebuilds_but_opens_while_searching()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);

        vm.Tree.Single(n => n.Title == "고객사").IsExpanded = false;
        vm.SortOrder = ConnectionSortOrder.RecentlyConnected;
        Assert.False(vm.Tree.Single(n => n.Title == "고객사").IsExpanded);

        vm.SearchText = "scott";
        Assert.True(vm.Tree.Single(n => n.Title == "고객사").IsExpanded);

        vm.SearchText = string.Empty;
        Assert.False(vm.Tree.Single(n => n.Title == "고객사").IsExpanded);
        Assert.True(vm.Tree.Single(n => n.Title == "ADB").IsExpanded);
    }

    [Fact]
    public async Task Sort_by_recent_connection_puts_latest_first_and_never_connected_last()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        Assert.Equal(["ft-dev", "zeta"], vm.Tree.Where(n => !n.IsFolder).Select(n => n.Title));

        vm.SortOrder = ConnectionSortOrder.RecentlyConnected;

        Assert.Equal(["zeta", "ft-dev"], vm.Tree.Where(n => !n.IsFolder).Select(n => n.Title));
        var zeta = vm.Tree.Single(n => n.Title == "zeta");
        Assert.Matches(@"^\d\d:\d\d$", zeta.LastConnectedText);
        Assert.NotNull(zeta.LastConnectedTip);
        Assert.Empty(vm.AllNodes().Single(n => n.Title == "sales").LastConnectedText);
    }

    [Fact]
    public void Last_connected_text_is_short_for_today_this_year_and_older()
    {
        var now = new DateTimeOffset(2026, 10, 20, 15, 0, 0, TimeSpan.FromHours(9));
        Assert.Equal("09:05", ConnectionTreeNode.FormatWhen(new DateTimeOffset(2026, 10, 20, 0, 5, 0, TimeSpan.Zero), now));
        Assert.Equal("03-02", ConnectionTreeNode.FormatWhen(new DateTimeOffset(2026, 3, 2, 3, 0, 0, TimeSpan.FromHours(9)), now));
        Assert.Equal("2025-12-31", ConnectionTreeNode.FormatWhen(new DateTimeOffset(2025, 12, 31, 3, 0, 0, TimeSpan.FromHours(9)), now));
    }

    [Fact]
    public async Task Successful_connect_records_last_connected_time_shown_after_reload()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        vm.AskPassword = _ => Task.FromResult<string?>("pw");
        vm.Selected = vm.AllNodes().Single(n => n.Title == "sales");
        Assert.Empty(vm.Selected!.LastConnectedText);

        var outcome = await vm.ConnectWithPromptsAsync(vm.Selected.Profile!);
        Assert.True(outcome?.IsConnected);

        await vm.LoadAsync();
        Assert.NotEmpty(vm.AllNodes().Single(n => n.Title == "sales").LastConnectedText);
    }

    // ---------- 2. 행 동작(복제·가져오기·연결 문자열 복사)과 단축키 ----------

    [Fact]
    public async Task Duplicate_appends_copy_suffix_keeps_original_password_and_copies_none()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        var original = vm.AllNodes().Single(n => n.Title == "ft-dev").Profile!;
        var storedBefore = fx.Credentials.Items.Count;
        vm.Selected = vm.AllNodes().Single(n => n.Title == "ft-dev");

        await vm.DuplicateCommand.ExecuteAsync(null);

        var copy = vm.Selected!.Profile!;
        Assert.Equal("ft-dev (사본)", copy.Name);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Null(copy.CredentialRef);
        Assert.Null(copy.LastConnectedAt);
        Assert.Equal(original.DataSource, copy.DataSource);
        Assert.Equal(storedBefore, fx.Credentials.Items.Count);
        Assert.Equal("pw", fx.Credentials.Text(original.CredentialRef!));
        Assert.Same(vm.Selected.Profile, vm.Editor!.Original);
        Assert.False(vm.Editor.SavePassword);
        Assert.DoesNotContain("pw", fx.ConnectionsJson, StringComparison.Ordinal);

        vm.Selected = vm.AllNodes().Single(n => n.Title == "ft-dev");
        await vm.DuplicateCommand.ExecuteAsync(null);
        Assert.Equal("ft-dev (사본) (2)", vm.Selected!.Title);
    }

    [Fact]
    public async Task Duplicating_an_imported_wallet_copies_the_wallet_folder_so_deleting_the_original_keeps_the_copy_working()
    {
        using var fx = new ServiceFixture();
        var zip = Path.Combine(fx.Directory, "Wallet_ADB.zip");
        using (var fs = File.Create(zip))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Add(string entry, string text)
            {
                using var w = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
                w.Write(text);
            }

            Add("tnsnames.ora", "adb_high = (description=(address=(protocol=tcps)(port=1522)(host=h))(connect_data=(service_name=s)))\n");
            Add("sqlnet.ora", "WALLET_LOCATION = (SOURCE = (METHOD = file) (METHOD_DATA = (DIRECTORY=\"?/network/admin\")))\n");
            Add("cwallet.sso", "sso");
        }

        var original = await fx.Service.ImportWalletAsync(zip, null, CancellationToken.None);
        var copy = await fx.Service.DuplicateProfileAsync(original.Id, CancellationToken.None);

        Assert.NotEqual(original.WalletLocation, copy.WalletLocation);
        Assert.Equal(copy.WalletLocation, copy.TnsAdmin);
        Assert.True(File.Exists(Path.Combine(copy.WalletLocation!, "cwallet.sso")));
        Assert.Contains(copy.WalletLocation!, File.ReadAllText(Path.Combine(copy.WalletLocation!, "sqlnet.ora")), StringComparison.OrdinalIgnoreCase);

        await fx.Service.DeleteProfileAsync(original.Id, CancellationToken.None);
        Assert.False(Directory.Exists(original.WalletLocation));
        Assert.True(File.Exists(Path.Combine(copy.WalletLocation!, "tnsnames.ora")));
    }

    [Fact]
    public async Task Import_button_reuses_the_import_flow_and_reloads_the_list()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        Assert.False(vm.ImportCommand.CanExecute(null));

        vm.ImportConnections = async () =>
        {
            await fx.Service.SaveProfileAsync(new ConnectionProfile("imported", "u", "h:1521/s"), null, false, CancellationToken.None);
            return true;
        };
        Assert.True(vm.ImportCommand.CanExecute(null));

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Contains(vm.AllNodes(), n => n.Title == "imported");
    }

    [Fact]
    public async Task Copy_connection_string_puts_user_at_target_on_the_clipboard_without_password()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        var copied = new List<string>();
        vm.CopyText = text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        };
        vm.Selected = vm.AllNodes().Single(n => n.Title == "ft-dev");
        vm.Editor!.Password = "secret-typed";

        await vm.CopyConnectionStringCommand.ExecuteAsync(null);

        Assert.Equal(["ft@localhost:1522/FREEPDB1"], copied);
        Assert.False(vm.StatusIsError);
        Assert.DoesNotContain(copied, t => t.Contains("pw", StringComparison.Ordinal) || t.Contains("secret", StringComparison.Ordinal));
    }

    private static TreeViewItem ItemFor(TreeView tree, ConnectionTreeNode node)
    {
        tree.UpdateLayout();
        return (TreeViewItem)tree.TreeContainerFromItem(node)!;
    }

    [Fact]
    public async Task Enter_on_a_row_connects_once_and_closes_the_window()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        await HeadlessHost.Run(async () =>
        {
            var window = new ConnectionManagerWindow { DataContext = vm, Width = 900, Height = 640 };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            var tree = window.FindControl<TreeView>("ConnectionTree")!;
            var node = vm.AllNodes().Single(n => n.Title == "ft-dev");
            vm.Selected = node;
            Dispatcher.UIThread.RunJobs();
            ItemFor(tree, node).Focus();

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

            await HeadlessHost.WaitUntil(() => closed);
            Assert.Single(fx.Sessions.Calls);
            Assert.Equal("pw", fx.Sessions.Calls[0].Password);
        });
    }

    [Fact]
    public async Task Delete_key_asks_then_deletes_and_f2_focuses_the_name_box_and_escape_closes()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        var asked = new List<string>();
        vm.Confirm = message =>
        {
            asked.Add(message);
            return Task.FromResult(true);
        };
        await HeadlessHost.Run(async () =>
        {
            var window = new ConnectionManagerWindow { DataContext = vm, Width = 900, Height = 640 };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            var tree = window.FindControl<TreeView>("ConnectionTree")!;

            var node = vm.AllNodes().Single(n => n.Title == "zeta");
            vm.Selected = node;
            Dispatcher.UIThread.RunJobs();
            ItemFor(tree, node).Focus();
            window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            Dispatcher.UIThread.RunJobs();
            var nameBox = window.FindControl<ProfileEditorView>("EditorView")!.FindControl<TextBox>("NameBox")!;
            Assert.True(nameBox.IsFocused);

            // 이름 칸의 Delete 는 글자 지우기다(접속을 지우지 않는다).
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(asked);

            ItemFor(tree, node).Focus();
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            await HeadlessHost.WaitUntil(() => vm.AllNodes().All(n => n.Title != "zeta"));
            Assert.Contains("zeta", Assert.Single(asked), StringComparison.Ordinal);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await HeadlessHost.WaitUntil(() => closed);
            Assert.Empty(fx.Sessions.Calls);
        });
    }

    [Fact]
    public async Task Context_menu_offers_connect_duplicate_delete_and_copy_connect_string()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        await HeadlessHost.Run(() =>
        {
            var window = new ConnectionManagerWindow { DataContext = vm, Width = 900, Height = 640 };
            window.Show();
            var tree = window.FindControl<TreeView>("ConnectionTree")!;
            var menu = tree.ContextMenu!;
            menu.Open(tree);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(
                ["접속", "복제", "삭제", "새 폴더", "폴더 이름 바꾸기", "폴더로 이동…", "연결 문자열 복사"],
                menu.Items.OfType<MenuItem>().Select(m => (string)m.Header!));

            // 고른 줄이 없으면 「새 폴더」 만 쓸 수 있다.
            Assert.Equal(["새 폴더"], menu.Items.OfType<MenuItem>().Where(m => m.IsEffectivelyEnabled).Select(m => (string)m.Header!));

            // 접속을 고르면 폴더 이름 바꾸기만 꺼진다(폴더로 이동은 폴더 선택 창을 지정해야 켜진다).
            vm.AskFolder = (_, _) => Task.FromResult<FolderChoice?>(null);
            vm.Selected = vm.AllNodes().Single(n => n.Title == "ft-dev");
            Dispatcher.UIThread.RunJobs();
            Assert.All(menu.Items.OfType<MenuItem>().Where(m => m.Name != "MenuRenameFolder"), m => Assert.True(m.IsEffectivelyEnabled));
            Assert.False(menu.Items.OfType<MenuItem>().Single(m => m.Name == "MenuRenameFolder").IsEffectivelyEnabled);
            Assert.Same(vm.DuplicateCommand, menu.Items.OfType<MenuItem>().Single(m => m.Name == "MenuDuplicate").Command);
            Assert.True(window.FindControl<Button>("DuplicateButton")!.IsEffectivelyEnabled);
            menu.Close();
            window.Close();
        });
    }

    // ---------- 3. 접속 시험 ----------

    private static async Task<ConnectionManagerViewModel> SelectAsync(ServiceFixture fx, string name)
    {
        var vm = await SeedAsync(fx);
        vm.Selected = vm.AllNodes().Single(n => n.Title == name);
        return vm;
    }

    [Fact]
    public async Task Test_uses_unsaved_form_values_and_stored_password_and_shows_version_and_time_without_touching_sessions()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var before = fx.ConnectionsJson;
        vm.Editor!.Host = "otherhost";

        await vm.TestCommand.ExecuteAsync(null);

        var call = Assert.Single(fx.Tester.Calls);
        Assert.Equal("otherhost:1522/FREEPDB1", call.Profile.DataSource);
        Assert.Equal("pw", call.Password);
        Assert.False(vm.StatusIsError);
        Assert.Matches(@"^접속 시험 성공: 서버 23\.26\.0\.0\.0\(26ai\), \d+ ms 걸림\.$", vm.Status);
        Assert.True(vm.LastTestOutcome!.Succeeded);

        // 앱 접속·세션·저장 파일·마지막 접속 시각은 그대로다.
        Assert.Empty(fx.Sessions.Calls);
        Assert.Null(fx.Service.ActiveSession);
        Assert.Null(fx.Service.LastProfile);
        Assert.Equal(before, fx.ConnectionsJson);
        Assert.Equal("otherhost", vm.Editor!.Host);
    }

    [Theory]
    [InlineData(1017, "ORA-01017: invalid credential or not authorized; logon denied\nhttps://docs.oracle.com/error-help/db/ora-01017/", "ORA-01017: invalid credential or not authorized; logon denied")]
    [InlineData(12541, "Cannot connect. No listener at host otherhost port 1522.", "ORA-12541: Cannot connect. No listener at host otherhost port 1522.")]
    public async Task Failed_test_shows_ora_number_and_message_in_red(int number, string driverMessage, string shown)
    {
        using var fx = new ServiceFixture();
        fx.Tester.Behavior = (_, _, _) => Task.FromResult(StubConnectionTester.Fail(number, driverMessage));
        var vm = await SelectAsync(fx, "ft-dev");

        await vm.TestCommand.ExecuteAsync(null);

        Assert.True(vm.StatusIsError);
        Assert.Equal("접속 시험 실패: " + shown, vm.Status);
        Assert.Equal(number, vm.LastTestOutcome!.ErrorNumber);
        Assert.Null(fx.Service.ActiveSession);
    }

    [Fact]
    public async Task Unsupported_server_version_is_reported_as_a_failed_test()
    {
        using var fx = new ServiceFixture();
        fx.Tester.Behavior = (_, _, _) => Task.FromResult(ServerProbeResult.Unsupported("12.2.0.1.0", "12c 는 지원하지 않는다"));
        var vm = await SelectAsync(fx, "ft-dev");

        await vm.TestCommand.ExecuteAsync(null);

        Assert.True(vm.StatusIsError);
        Assert.Equal("지원하지 않는 서버 버전 12.2.0.1.0: 12c 는 지원하지 않는다", vm.Status);
    }

    [Fact]
    public async Task Test_without_stored_password_asks_and_never_saves_or_shows_the_typed_password()
    {
        using var fx = new ServiceFixture();
        fx.Tester.Behavior = (_, pw, _) => Task.FromResult(StubConnectionTester.Fail(1017, $"ORA-01017: rejected {pw}"));
        var vm = await SelectAsync(fx, "zeta");
        var asked = 0;
        vm.AskPassword = _ =>
        {
            asked++;
            return Task.FromResult<string?>("typed-secret");
        };

        await vm.TestCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal("typed-secret", Assert.Single(fx.Tester.Calls).Password);
        Assert.DoesNotContain("typed-secret", vm.Status, StringComparison.Ordinal);
        Assert.Contains("***", vm.Status, StringComparison.Ordinal);
        Assert.Empty(fx.Credentials.Items.Where(kv => fx.Credentials.Text(kv.Key) == "typed-secret"));
        Assert.DoesNotContain("typed-secret", fx.ConnectionsJson, StringComparison.Ordinal);

        // 비밀번호 칸에 적은 값이 있으면 묻지 않고 그 값을 쓴다(저장하지 않는다).
        fx.Tester.Behavior = (_, _, _) => Task.FromResult(ServerProbeResult.Ok("19.24.0.0.0"));
        vm.Editor!.Password = "field-secret";
        await vm.TestCommand.ExecuteAsync(null);
        Assert.Equal(1, asked);
        Assert.Equal("field-secret", fx.Tester.Calls[^1].Password);
        Assert.Contains("(19c)", vm.Status, StringComparison.Ordinal);
        Assert.DoesNotContain("field-secret", fx.ConnectionsJson, StringComparison.Ordinal);
        Assert.Empty(fx.Credentials.Items.Where(kv => fx.Credentials.Text(kv.Key) == "field-secret"));

        // 대화상자를 취소하면 시험하지 않는다.
        vm.Editor.Password = string.Empty;
        vm.AskPassword = _ => Task.FromResult<string?>(null);
        await vm.TestCommand.ExecuteAsync(null);
        Assert.Equal(2, fx.Tester.Calls.Count);
        Assert.Equal("접속 시험을 취소했습니다.", vm.Status);
    }

    [Fact]
    public async Task Running_test_disables_buttons_and_can_be_cancelled()
    {
        using var fx = new ServiceFixture();
        var started = new TaskCompletionSource();
        fx.Tester.Behavior = async (_, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ServerProbeResult.Ok("23.26.0.0.0");
        };
        var vm = await SelectAsync(fx, "ft-dev");

        var running = vm.TestCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(vm.TestCommand.IsRunning);
        Assert.False(vm.TestCommand.CanExecute(null));
        Assert.False(vm.ConnectCommand.CanExecute(null));
        Assert.False(vm.DeleteCommand.CanExecute(null));
        Assert.False(vm.DuplicateCommand.CanExecute(null));
        Assert.True(vm.TestCancelCommand.CanExecute(null));

        vm.TestCancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal("접속 시험을 취소했습니다.", vm.Status);
        Assert.False(vm.StatusIsError);
        Assert.True(vm.TestCommand.CanExecute(null));
        Assert.True(vm.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public async Task Test_stops_at_the_profile_connect_timeout()
    {
        using var fx = new ServiceFixture();
        fx.Tester.Behavior = async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return ServerProbeResult.Ok("23.26.0.0.0");
        };
        var vm = await SelectAsync(fx, "ft-dev");
        vm.Editor!.ConnectTimeoutSeconds = 1;

        await vm.TestCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(vm.StatusIsError);
        Assert.Equal("접속 시험이 제한 시간(1초)을 넘겨 멈췄습니다.", vm.Status);
    }

    // ---------- 4. 연결 문자열 미리보기 ----------

    [Fact]
    public void Preview_shows_ezconnect_tcps_alias_proxy_and_role_but_never_the_password()
    {
        var e = ProfileEditorViewModel.ForNew();
        e.User = "ft";
        e.Host = "localhost";
        e.Port = "1522";
        e.Service = "FREEPDB1";
        e.Password = "pw-secret";
        Assert.Equal("ft@localhost:1522/FREEPDB1", e.ConnectionStringPreview);

        e.UseTls = true;
        Assert.Equal("ft@tcps://localhost:1522/FREEPDB1", e.ConnectionStringPreview);

        e.ProxyUser = "app";
        e.Auth = AuthMode.SysDba;
        Assert.Equal("app[ft]@tcps://localhost:1522/FREEPDB1 AS SYSDBA", e.ConnectionStringPreview);

        e.ProxyUser = string.Empty;
        e.Auth = AuthMode.Default;
        e.Mode = ConnectionMode.TnsAlias;
        e.TnsAlias = "SALES_HIGH";
        Assert.Equal("ft@SALES_HIGH", e.ConnectionStringPreview);

        // 비밀이 섞인 접속 문자열(저장 때 거부되는 값)은 미리보기에도 내보내지 않는다.
        e.Mode = ConnectionMode.EasyConnect;
        e.EasyConnect = "h:1521/s?password=x";
        Assert.Empty(e.ConnectionStringPreview);
        e.User = "scott/tiger";
        e.EasyConnect = "h:1521/s";
        Assert.Empty(e.ConnectionStringPreview);

        // 주소가 모자라면 비운다.
        e.User = "ft";
        e.Mode = ConnectionMode.HostPortService;
        e.Service = string.Empty;
        Assert.Empty(e.ConnectionStringPreview);
        Assert.DoesNotContain("pw-secret", DataSourceComposer.Describe(new ConnectionProfile("n", "ft", "h/s")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copy_preview_button_copies_the_unsaved_form_string()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var copied = new List<string>();
        vm.CopyText = text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        };
        vm.Editor!.UseTls = true;
        vm.Editor.Password = "typed";

        await vm.CopyPreviewCommand.ExecuteAsync(null);

        Assert.Equal(["ft@tcps://localhost:1522/FREEPDB1"], copied);
    }

    // ---------- 5. 편집 상태·저장 확인·필수 칸 ----------

    [Fact]
    public async Task Editing_turns_on_save_and_marks_the_row_and_undoing_clears_it()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var row = vm.Selected!;
        Assert.False(vm.Editor!.IsDirty);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(row.IsModified);

        vm.Editor.Host = "otherhost";
        Assert.True(vm.Editor.IsDirty);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(row.IsModified);

        vm.Editor.Host = "localhost";
        Assert.False(vm.Editor.IsDirty);
        Assert.False(row.IsModified);

        vm.Editor.Password = "new";
        Assert.True(vm.Editor.IsDirty);
        Assert.True(await vm.SaveCurrentAsync());
        Assert.False(vm.Editor.IsDirty);
        Assert.False(vm.AllNodes().Single(n => n.Title == "ft-dev").IsModified);
        Assert.Equal("new", fx.Credentials.Text(vm.Editor.Original.CredentialRef!));

        // 찾기 글자에 걸려 목록에서 빠진 접속을 저장해도 편집기는 저장된 값으로 돌아온다.
        vm.SearchText = "zeta";
        vm.Editor.Port = "1523";
        Assert.True(await vm.SaveCurrentAsync());
        Assert.False(vm.Editor.IsDirty);
        Assert.Equal("1523", vm.Editor.Port);
        vm.SearchText = string.Empty;

        // 찾기·정렬로 트리를 다시 만들어도 편집 중인 값과 변경 표시는 남는다.
        vm.Editor.Group = "새그룹";
        vm.SearchText = "ft";
        Assert.Equal("새그룹", vm.Editor.Group);
        Assert.True(vm.AllNodes().Single(n => n.Title == "ft-dev").IsModified);
        Assert.Same(vm.AllNodes().Single(n => n.Title == "ft-dev"), vm.Selected);
    }

    [Theory]
    [InlineData(UnsavedChoice.Cancel)]
    [InlineData(UnsavedChoice.Discard)]
    [InlineData(UnsavedChoice.Save)]
    public async Task Picking_another_row_with_unsaved_edits_asks_save_discard_or_cancel(UnsavedChoice answer)
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var asked = new List<string>();
        vm.AskUnsaved = message =>
        {
            asked.Add(message);
            return Task.FromResult(answer);
        };
        vm.Editor!.Host = "edited";

        vm.Selected = vm.AllNodes().Single(n => n.Title == "zeta");
        await vm.PendingSelection;

        Assert.Equal("'ft-dev' 의 바뀐 내용을 저장할까요?", Assert.Single(asked));
        var stored = (await fx.Service.LoadAsync(CancellationToken.None)).Value.Profiles.Single(p => p.Name == "ft-dev");
        switch (answer)
        {
            case UnsavedChoice.Cancel:
                Assert.Equal("ft-dev", vm.Selected!.Title);
                Assert.Equal("edited", vm.Editor!.Host);
                Assert.True(vm.Selected.IsModified);
                Assert.Equal("localhost:1522/FREEPDB1", stored.DataSource);
                break;
            case UnsavedChoice.Discard:
                Assert.Equal("zeta", vm.Selected!.Title);
                Assert.Equal("zeta", vm.Editor!.Name);
                Assert.Equal("localhost:1522/FREEPDB1", stored.DataSource);
                Assert.DoesNotContain(vm.AllNodes(), n => n.IsModified);
                break;
            default:
                Assert.Equal("zeta", vm.Selected!.Title);
                Assert.Equal("zeta", vm.Editor!.Name);
                Assert.Equal("edited:1522/FREEPDB1", stored.DataSource);
                break;
        }
    }

    [Fact]
    public async Task New_and_duplicate_ask_before_dropping_unsaved_edits()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var asked = 0;
        vm.AskUnsaved = _ =>
        {
            asked++;
            return Task.FromResult(UnsavedChoice.Cancel);
        };
        vm.Editor!.Name = "renamed";

        await vm.AddNewCommand.ExecuteAsync(null);
        await vm.DuplicateCommand.ExecuteAsync(null);

        Assert.Equal(2, asked);
        Assert.Equal("renamed", vm.Editor!.Name);
        Assert.Equal(4, vm.AllNodes().Count(n => !n.IsFolder));
    }

    [Fact]
    public async Task Choosing_tibero_on_an_untouched_new_profile_shows_no_required_marks_like_oracle()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        await vm.AddNewCommand.ExecuteAsync(null);
        var e = vm.Editor!;

        e.Dbms = Dbms.Tibero;

        Assert.True(e.IsDirty); // DBMS 변경은 변경으로 남는다(저장 켜짐)
        Assert.False(e.ShowRequired);
        Assert.False(e.NameMissing);
        Assert.False(e.UserMissing);
        Assert.False(e.HostMissing);
        Assert.False(e.ServiceMissing);

        e.Dbms = Dbms.Oracle;
        Assert.False(e.ShowRequired);

        // 무엇이든 입력하면 Oracle 과 똑같이 표시가 뜬다.
        e.Dbms = Dbms.Tibero;
        e.Name = "tb";
        Assert.True(e.ShowRequired);
        Assert.True(e.UserMissing);
        Assert.True(e.HostMissing);
    }

    [Fact]
    public async Task Missing_required_fields_are_flagged_and_disable_connect_and_test()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        await vm.AddNewCommand.ExecuteAsync(null);
        var e = vm.Editor!;

        // 새 접속은 무엇이든 입력하기 전까지 빨간 표시를 늘어놓지 않지만 단추는 꺼져 있다.
        Assert.False(e.ShowRequired);
        Assert.False(e.NameMissing);
        Assert.False(e.HasRequiredFields);
        Assert.False(vm.ConnectCommand.CanExecute(null));
        Assert.False(vm.TestCommand.CanExecute(null));

        e.Name = "new";
        Assert.True(e.ShowRequired);
        Assert.False(e.NameMissing);
        Assert.True(e.UserMissing);
        Assert.True(e.HostMissing);
        Assert.True(e.ServiceMissing);
        Assert.False(e.TnsAliasMissing);

        e.User = "u";
        e.Host = "h";
        e.Service = "s";
        Assert.True(e.HasRequiredFields);
        Assert.True(vm.ConnectCommand.CanExecute(null));
        Assert.True(vm.TestCommand.CanExecute(null));

        e.Mode = ConnectionMode.TnsAlias;
        Assert.True(e.TnsAliasMissing);
        Assert.False(e.HostMissing);
        Assert.False(vm.ConnectCommand.CanExecute(null));
        e.TnsAlias = "SALES";
        Assert.True(vm.TestCommand.CanExecute(null));

        e.Mode = ConnectionMode.EasyConnect;
        Assert.True(e.EasyConnectMissing);
        Assert.False(vm.TestCommand.CanExecute(null));

        // 저장된 접속은 처음부터 표시한다(이름을 지우면 바로 빨강).
        vm.AskUnsaved = _ => Task.FromResult(UnsavedChoice.Discard);
        vm.Selected = vm.AllNodes().Single(n => n.Title == "zeta");
        await vm.PendingSelection;
        vm.Editor!.Name = " ";
        Assert.True(vm.Editor.NameMissing);
        Assert.False(vm.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public async Task Connect_saves_a_new_profile_first_and_uses_the_typed_password_even_when_not_saving_it()
    {
        using var fx = new ServiceFixture();
        var vm = await SeedAsync(fx);
        var closed = false;
        vm.CloseRequested += (_, _) => closed = true;
        vm.AskPassword = _ => throw new InvalidOperationException("묻지 않아야 한다");
        await vm.AddNewCommand.ExecuteAsync(null);
        var e = vm.Editor!;
        e.Name = "brand-new";
        e.User = "u";
        e.Host = "h";
        e.Service = "s";
        e.SavePassword = false;
        e.Password = "once";

        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.True(closed);
        Assert.Equal("once", Assert.Single(fx.Sessions.Calls).Password);
        Assert.Contains((await fx.Service.LoadAsync(CancellationToken.None)).Value.Profiles, p => p.Name == "brand-new" && p.CredentialRef is null);
        Assert.DoesNotContain(fx.Credentials.Items.Keys, k => fx.Credentials.Text(k) == "once");
    }

    [Fact]
    public async Task Closing_with_unsaved_edits_asks_and_cancel_keeps_the_window_open()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        var answers = new Queue<UnsavedChoice>([UnsavedChoice.Cancel, UnsavedChoice.Discard]);
        var asked = 0;
        vm.AskUnsaved = _ =>
        {
            asked++;
            return Task.FromResult(answers.Dequeue());
        };
        await HeadlessHost.Run(async () =>
        {
            var window = new ConnectionManagerWindow { DataContext = vm, Width = 900, Height = 640 };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            vm.Editor!.User = "changed";

            window.Close();
            await HeadlessHost.WaitUntil(() => asked == 1);
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed);
            Assert.True(window.IsVisible);

            vm.CloseCommand.Execute(null);
            await HeadlessHost.WaitUntil(() => closed);
            Assert.Equal(2, asked);
            Assert.Equal("ft", (await fx.Service.LoadAsync(CancellationToken.None)).Value.Profiles.Single(p => p.Name == "ft-dev").User);
        });
    }

    // ---------- 6. 배치(구역·GridSplitter·스크롤 없음) ----------

    [Fact]
    public async Task Form_is_split_into_sections_fits_900x640_without_scrolling_and_flags_missing_fields_in_red()
    {
        using var fx = new ServiceFixture();
        var vm = await SelectAsync(fx, "ft-dev");
        await HeadlessHost.Run(() =>
        {
            var window = new ConnectionManagerWindow { DataContext = vm, Width = 900, Height = 640 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var editor = window.FindControl<ProfileEditorView>("EditorView")!;
            var headers = editor.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("section"))
                .Select(b => ((TextBlock)b.Child!).Text).ToList();
            Assert.Equal(["일반", "접속", "인증"], headers);
            Assert.False(editor.FindControl<Expander>("AdvancedExpander")!.IsExpanded);
            Assert.NotNull(window.FindControl<GridSplitter>("ListSplitter"));
            Assert.Equal("ft@localhost:1522/FREEPDB1", window.FindControl<TextBox>("PreviewBox")!.Text);
            Assert.True(window.FindControl<TextBox>("PreviewBox")!.IsReadOnly);

            // 고급 설정을 접은 기본 상태에서는 오른쪽 폼에 스크롤이 생기지 않는다(세 접속 방식 모두).
            var scroll = window.FindControl<ScrollViewer>("EditorScroll")!;
            foreach (var mode in new[] { ConnectionMode.HostPortService, ConnectionMode.EasyConnect, ConnectionMode.TnsAlias })
            {
                vm.Editor!.Mode = mode;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 0.5, $"{mode}: 폼 높이 {scroll.Extent.Height} > 보이는 높이 {scroll.Viewport.Height}");
            }

            // 목록 툴바 단추 넷이 왼쪽 칸 안에 들어간다.
            var toolbar = window.FindControl<Button>("ImportButton")!;
            var right = toolbar.TranslatePoint(new Avalonia.Point(toolbar.Bounds.Width, 0), window.FindControl<TreeView>("ConnectionTree")!)!.Value.X;
            Assert.True(right <= window.FindControl<TreeView>("ConnectionTree")!.Bounds.Width + 0.5, $"툴바 끝 {right}");

            // 필수 칸이 비면 라벨과 칸 테두리가 빨강이다.
            vm.Editor!.Mode = ConnectionMode.HostPortService;
            vm.Editor.Name = string.Empty;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var nameBox = editor.FindControl<TextBox>("NameBox")!;
            Assert.Contains("missing", nameBox.Classes);
            // 빨간 테두리 스타일이 겨냥하는 템플릿 부품이 실제로 있다(시험 앱에는 테마 색 리소스가 없어 색 값은 보지 않는다).
            Assert.Contains(nameBox.GetVisualDescendants().OfType<Border>(), b => b.Name == "PART_BorderElement");
            Assert.Contains(editor.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "이름" && t.Classes.Contains("error"));
            Assert.False(window.FindControl<Button>("ConnectButton")!.IsEffectivelyEnabled);
            Assert.False(window.FindControl<Button>("TestButton")!.IsEffectivelyEnabled);
            Assert.True(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
            window.Close();
        });
    }
}
