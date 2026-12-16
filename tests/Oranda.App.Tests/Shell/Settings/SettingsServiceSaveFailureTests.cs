using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.Ai;
using Oranda.Core.Settings;
using Oranda.Core.Storage;

namespace Oranda.App.Tests.Shell.Settings;

/// <summary>저장하지 못한 값을 앱이 계속 쓰지 않는다: <see cref="SettingsService.UpdateAsync"/> 가 실패하면 <see cref="SettingsService.Current"/> 는 앞의 값이다.</summary>
public sealed class SettingsServiceSaveFailureTests
{
    /// <summary>저장하는 동안 다른 길(<see cref="SettingsService.LoadAsync"/>)이 값을 바꾼 뒤 실패하는 저장소.</summary>
    private sealed class ReloadThenFailStore(AppSettings onDisk) : ISettingsStore
    {
        public Func<Task>? DuringSave { get; set; }

        public bool ReadOnly { get; set; }

        public Task<StoredDocument<AppSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(new StoredDocument<AppSettings>(onDisk, ReadOnly));

        public async Task SaveAsync(AppSettings settings, CancellationToken ct)
        {
            if (DuringSave is { } during)
            {
                await during();
            }

            throw new IOException("disk full (test)");
        }
    }

    private static AppSettings WithTab(int size) => new() { Editor = new EditorSettings { TabSize = size } };

    [Fact]
    public async Task A_failed_save_keeps_the_value_the_app_had()
    {
        var store = new TestSettingsStore(WithTab(4));
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        store.FailSave = true;

        await Assert.ThrowsAsync<IOException>(() => settings.UpdateAsync(s => s with { Editor = s.Editor with { TabSize = 8 } }));

        Assert.Equal(4, settings.Current.Editor.TabSize);
        store.FailSave = false;
        await settings.UpdateAsync(s => s with { Editor = s.Editor with { LintEnabled = false } }); // 뒤의 저장이 실패한 값을 파일에 쓰지 않는다
        Assert.Equal(4, store.Saved.Editor.TabSize);
    }

    [Fact]
    public async Task A_failed_save_does_not_undo_a_value_that_was_read_again_meanwhile()
    {
        var store = new ReloadThenFailStore(WithTab(6));
        var settings = new SettingsService(store);
        store.DuringSave = () => settings.LoadAsync();

        await Assert.ThrowsAsync<IOException>(() => settings.UpdateAsync(s => s with { Editor = s.Editor with { TabSize = 8 } }));

        Assert.Equal(6, settings.Current.Editor.TabSize);
    }

    [Fact]
    public async Task Reading_the_ai_section_again_notices_that_the_file_became_read_only()
    {
        // 더 새 버전의 앱이 파일을 올려 쓰면 저장소는 말없이 저장하지 않는다. AI 에게 보내기 전의 다시 읽기가 그 사실도 옮긴다.
        var store = new ReloadThenFailStore(WithTab(6));
        var settings = new SettingsService(store);
        await settings.LoadAsync();
        Assert.False(settings.IsReadOnly);
        store.ReadOnly = true;

        await settings.ReloadAiAsync();

        Assert.True(settings.IsReadOnly);
    }
}
