using Avalonia.Controls;
using Oranda.App.Features.Ai.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Connection;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>설정 AI 모델 쪽과 접속 편집 AI 쪽(ai-ui u6): 규칙은 Core 의 AiAccessPolicy 를 따른다(운영은 계획까지, 켜려면 이름 재입력).</summary>
public class AiSettingsTests
{
    private static ConnectionProfile Profile(ConnectionEnvironment environment, AiAccessLevel? level = null, bool? explain = null) =>
        new("ERP", "APP_OWNER", "db-example", Environment: environment, AiAccess: level, AllowExplainPlan: explain);

    [Fact]
    public void Model_page_enables_the_model_list_only_for_claude_code_and_keeps_untouched_settings()
    {
        var page = new AiModelSettingsPage(new AiSettings { Driver = AiDriverKind.None, ExecutablePath = "claude-example", MaskLiterals = false });
        Assert.False(page.ModelEnabled);
        Assert.Equal("AI: 선택 안 함", page.Summary);
        Assert.Null(page.ToSettings().Model);

        page.IsClaudeCode = true;
        page.Model = "sonnet";
        Assert.True(page.ModelEnabled);
        Assert.Equal("AI: Claude Code · sonnet", page.Summary);
        var saved = page.ToSettings();
        Assert.Equal((AiDriverKind.ClaudeCode, "sonnet", "claude-example"), (saved.Driver, saved.Model, saved.ExecutablePath));
    }

    [Fact]
    public void Model_page_effort_is_the_cli_default_until_a_level_is_chosen()
    {
        var page = new AiModelSettingsPage(new AiSettings());
        Assert.Equal(["기본 (Claude Code)", "low", "medium", "high", "xhigh", "max"], page.Efforts);
        Assert.Equal(AiModelSettingsPage.DefaultEffortText, page.Effort);
        Assert.Null(page.ToSettings().Effort);

        page.Effort = "xhigh";
        Assert.Equal("xhigh", page.ToSettings().Effort);
        Assert.Equal("high", new AiModelSettingsPage(new AiSettings { Effort = "high" }).Effort);
        Assert.Equal(AiModelSettingsPage.DefaultEffortText, new AiModelSettingsPage(new AiSettings { Effort = "ultra" }).Effort); // 모르는 값은 기본
    }

    [Fact]
    public Task Model_page_effort_box_writes_the_setting() => HeadlessHost.Run(() =>
    {
        var page = new AiModelSettingsPage(new AiSettings { Effort = "low" });
        var window = new Window { Content = new AiModelSettingsView { DataContext = page } };
        window.Show();

        var box = ((AiModelSettingsView)window.Content!).FindControl<ComboBox>("EffortBox")!;
        Assert.Equal("low", box.SelectedItem);
        box.SelectedItem = "max";
        Assert.Equal("max", page.ToSettings().Effort);
        window.Close();
    });

    [Fact]
    public Task Model_page_panel_checkbox_round_trips_through_the_settings() => HeadlessHost.Run(() =>
    {
        var page = new AiModelSettingsPage(new AiSettings { ExecutablePath = "claude-example" });
        var window = new Window { Content = new AiModelSettingsView { DataContext = page } };
        window.Show();

        var check = ((AiModelSettingsView)window.Content!).FindControl<CheckBox>("A2uiCheck")!;
        Assert.True(check.IsChecked);
        Assert.True(page.ToSettings().A2ui);

        check.IsChecked = false;
        var saved = page.ToSettings();
        Assert.False(saved.A2ui);
        Assert.Equal("claude-example", saved.ExecutablePath);
        Assert.False(new AiModelSettingsPage(saved).A2ui);
        window.Close();
    });

    [Fact]
    public Task Model_page_mask_literals_checkbox_round_trips_through_the_settings() => HeadlessHost.Run(() =>
    {
        var page = new AiModelSettingsPage(new AiSettings { ExecutablePath = "claude-example", MaskLiterals = true });
        var window = new Window { Content = new AiModelSettingsView { DataContext = page } };
        window.Show();

        var check = ((AiModelSettingsView)window.Content!).FindControl<CheckBox>("MaskLiteralsCheck")!;
        Assert.True(check.IsChecked);
        Assert.True(page.ToSettings().MaskLiterals);

        check.IsChecked = false;
        var saved = page.ToSettings();
        Assert.False(saved.MaskLiterals);
        Assert.Equal("claude-example", saved.ExecutablePath);
        window.Close();
    });

    [Fact]
    public void Production_notice_matches_the_query_cap_and_is_shown_only_for_production()
    {
        var production = new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Production));
        Assert.Equal(ConnectionAiAccessViewModel.ProductionNotice, production.ProductionText);
        Assert.Contains("조회 실행", ConnectionAiAccessViewModel.ProductionNotice, StringComparison.Ordinal);
        Assert.Null(new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Development)).ProductionText);
    }

    [Fact]
    public void Model_can_be_typed_and_a_bad_name_is_not_saved()
    {
        var page = new AiModelSettingsPage(new AiSettings { Driver = AiDriverKind.ClaudeCode, Model = "claude-opus-5-5" });

        Assert.False(new AiModelSettingsPage(new AiSettings()).ShowModelError); // 처음 여는 설정에는 안내가 없다
        Assert.False(new AiModelSettingsPage(new AiSettings { Driver = AiDriverKind.None }).ShowModelError);
        page.Model = " claude-sonnet-5-5 ";
        Assert.False(page.ShowModelError);
        Assert.Equal("claude-sonnet-5-5", page.ToSettings().Model);

        page.Model = "--print";
        Assert.True(page.ShowModelError);
        Assert.Equal("claude-opus-5-5", page.ToSettings().Model); // 쓰던 모델을 그대로 둔다
        page.Model = "";
        Assert.Equal("claude-opus-5-5", page.ToSettings().Model);
    }

    [Fact]
    public void Dev_connection_shows_the_environment_default_and_reaches_query_rows_without_confirmation()
    {
        var vm = new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Development));
        Assert.Equal(AiAccessLevel.Plan, vm.Level); // 개발 기본
        Assert.True(vm.ExplainAllowed);

        vm.SelectLevelCommand.Execute(AiAccessLevel.QueryRows);
        Assert.Equal(AiAccessLevel.QueryRows, vm.Level);
        Assert.Single(vm.Levels, l => l.IsSelected);
        Assert.False(vm.NeedsNameConfirmation);
        Assert.True(vm.CanSave);
        Assert.Equal(AiAccessLevel.QueryRows, vm.Result.AiAccess);
    }

    [Fact]
    public void Production_defaults_to_query_allows_query_rows_and_asks_for_the_name_only_when_the_user_raises_it()
    {
        var vm = new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Production, AiAccessLevel.Off));
        Assert.Equal(AiAccessLevel.Off, vm.Level);
        Assert.Equal(AiAccessLevel.Query, new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Production)).Level);
        Assert.False(new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Production)).NeedsNameConfirmation);
        Assert.True(vm.ExplainAllowed); // 운영도 EXPLAIN PLAN 기본 켬
        Assert.All(vm.Levels, l => Assert.True(l.IsEnabled)); // 운영 최대 = 조회+행 값(2026-11-24)

        vm.SelectLevelCommand.Execute(AiAccessLevel.QueryRows);
        Assert.Equal(AiAccessLevel.QueryRows, vm.Level);
        Assert.True(vm.NeedsNameConfirmation);

        vm.SelectLevelCommand.Execute(AiAccessLevel.Plan);
        Assert.True(vm.NeedsNameConfirmation);
        Assert.False(vm.CanSave);
        vm.ConfirmName = "ERP";
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void Switching_a_dev_connection_to_production_keeps_the_level_and_asks_for_the_name()
    {
        var vm = new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Development, AiAccessLevel.QueryRows));
        vm.Environment = ConnectionEnvironment.Production;

        Assert.Equal(AiAccessLevel.QueryRows, vm.Level); // 운영 최대 = 조회+행 값이라 줄이지 않는다
        Assert.True(vm.NeedsNameConfirmation);
        Assert.Equal(AiAccessLevel.QueryRows, vm.Result.AiAccess);
    }

    [Fact]
    public Task Access_view_shows_five_levels_and_the_name_box_only_when_the_name_is_needed() => HeadlessHost.Run(() =>
    {
        var vm = new ConnectionAiAccessViewModel(Profile(ConnectionEnvironment.Production, AiAccessLevel.Off));
        var window = new Window { Width = 760, Content = new ConnectionAiAccessView { DataContext = vm } };
        window.Show();

        var view = (ConnectionAiAccessView)window.Content!;
        Assert.Equal(5, view.FindControl<ItemsControl>("LevelList")!.ItemCount);
        Assert.False(view.FindControl<Grid>("ConfirmRow")!.IsVisible);
        Assert.Equal("—", view.FindControl<TextBlock>("ToolsText")!.Text);

        vm.SelectLevelCommand.Execute(AiAccessLevel.Plan);
        Assert.True(view.FindControl<Grid>("ConfirmRow")!.IsVisible);
        window.Close();
    });
}
