using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Ai.Agent;
using Oranda.App.Features.Ai.Settings;
using Oranda.App.Features.Localization;
using Oranda.App.ViewModels;
using Oranda.Core.Connection;
using Oranda.Platform.Storage;

namespace Oranda.App.Features.ConnectionManager;

// ProfileEditorViewModel 의 일부: 드라이버 상태 띠와 Tibero 읽기 전용 안내.
public sealed partial class ProfileEditorViewModel
{
    // ---- 드라이버 상태 띠(DU3): Tibero 프로필인데 드라이버를 쓸 수 없으면 띠를 보이고 [접속]·[시험] 을 끈다 ----

    private Func<Dbms, IDbmsDriverStatus?>? _driverStatus;

    /// <summary>띠 문구(<see cref="DriverBandRules"/>). 띠가 없으면 빈 글자.</summary>
    public string DriverBandText { get; private set; } = string.Empty;

    /// <summary>드라이버 상태 띠를 보인다.</summary>
    public bool ShowDriverBand => DriverBandText.Length > 0;

    /// <summary>드라이버를 쓸 수 없어 [접속]·[시험] 이 꺼진다(띠가 보일 때와 같다).</summary>
    public bool DriverBlocked => ShowDriverBand;

    /// <summary>[접속] 단추의 도움말: 꺼진 이유(띠 문구). 꺼지지 않았으면 null.</summary>
    public string? DriverBlockReason => ShowDriverBand ? DriverBandText : null;

    /// <summary>띠의 [드라이버 지정…] 단추 글자(띠가 없으면 빈 글자).</summary>
    public string DriverBandButtonText => ShowDriverBand ? UiText.Get("Connection.driver.band.assign", "드라이버 지정…") : string.Empty;

    /// <summary>
    /// 드라이버 상태를 읽는 길(DBMS → <see cref="IDbmsDriverStatus"/>, 구현이 없으면 null)을 정하고 띠를 다시 계산한다.
    /// 길이 없으면(null) 띠는 늘 없다. 접속 관리자가 편집기를 만들 때 서비스의 길을 넣는다.
    /// </summary>
    public void AttachDriverStatus(Func<Dbms, IDbmsDriverStatus?>? source)
    {
        _driverStatus = source;
        RefreshDriverStatus();
    }

    /// <summary>
    /// 드라이버 상태를 다시 읽어 띠를 맞춘다(DBMS 를 바꿀 때, 설정에서 경로를 바꾸고 접속 창으로 돌아올 때).
    /// 이미 열려 있는 Tibero 세션과는 상관없다 — 편집기의 접속·시험만 막는다.
    /// </summary>
    public void RefreshDriverStatus()
    {
        var text = DriverBandRules.Message(Dbms, _driverStatus) ?? string.Empty;
        if (text == DriverBandText)
        {
            return;
        }

        DriverBandText = text;
        foreach (var name in new[] { nameof(DriverBandText), nameof(ShowDriverBand), nameof(DriverBlocked), nameof(DriverBlockReason), nameof(DriverBandButtonText) })
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(name));
        }
    }

    // ---- 읽기 전용 안내(Tibero): Tibero 서버는 읽기 전용 트랜잭션에서 쓰기를 막지 않아 앱의 문장 관문만 막는다 ----

    /// <summary>
    /// Tibero 프로필에서 읽기 전용을 켰을 때 읽기 전용 칸 아래에 보이는 안내: 서버가 쓰기를 막지 않으니 확실히 막으려면 SELECT 권한만 있는 계정을 쓰라는 말.
    /// 켜지 않았거나 Oracle(서버가 막는다)이면 보이지 않는다.
    /// </summary>
    public bool ShowReadOnlyServerNote => ReadOnly && Dbms == Dbms.Tibero;

    /// <summary>읽기 전용 안내 문구(<see cref="ShowReadOnlyServerNote"/> 일 때만 보인다). 언어는 문구 표를 따른다.</summary>
    public string ReadOnlyServerNoteText => !ShowReadOnlyServerNote
        ? string.Empty
        : UiText.Get(
            "Connection.readOnly.tiberoNote",
            "Tibero 는 서버가 읽기 전용 트랜잭션에서 쓰기를 막지 않습니다. 앱이 쓰기 문장을 막지만, 확실히 막으려면 SELECT 권한만 있는 계정을 쓰세요.");

    partial void OnReadOnlyChanged(bool value) => RaiseReadOnlyNote();

    private void RaiseReadOnlyNote()
    {
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowReadOnlyServerNote)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ReadOnlyServerNoteText)));
    }
}
