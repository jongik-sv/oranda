using System.Text.Json;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Settings;

/// <summary>update.pinnedVersion·update.pinBackup(이 버전에 고정): 기본은 고정 없음이고, 저장·읽기에서 값이 그대로 남는다.</summary>
public class UpdatePinSettingTests
{
    [Fact]
    public void Default_is_not_pinned()
    {
        var update = new AppSettings().Update;

        Assert.Null(update.PinnedVersion);
        Assert.Null(update.PinBackup);
    }

    [Fact]
    public void Settings_saved_without_the_values_are_not_pinned()
    {
        var back = JsonSerializer.Deserialize("""{"update":{"checkOnStartup":true}}""", OrandaJsonContext.Default.AppSettings)!;

        Assert.Null(back.Update.PinnedVersion);
        Assert.Null(back.Update.PinBackup);
    }

    [Fact]
    public void Pin_and_backup_survive_a_save_and_load_round_trip()
    {
        var pinned = new AppSettings
        {
            Update = new UpdateSettings
            {
                CheckOnStartup = false,
                AutoDownload = false,
                PinnedVersion = "0.1.38",
                PinBackup = new UpdatePinBackup(CheckOnStartup: true, AutoDownload: false),
            },
        };

        var json = JsonSerializer.Serialize(pinned, OrandaJsonContext.Default.AppSettings);
        var back = JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!;

        Assert.Contains("\"pinnedVersion\": \"0.1.38\"", json, StringComparison.Ordinal);
        Assert.Equal("0.1.38", back.Update.PinnedVersion);
        Assert.Equal(new UpdatePinBackup(true, false), back.Update.PinBackup);
    }
}
