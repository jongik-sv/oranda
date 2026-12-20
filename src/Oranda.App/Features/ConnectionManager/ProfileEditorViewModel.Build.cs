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

// ProfileEditorViewModel 의 일부: 폼 값 검증·프로필 만들기와 프로필을 폼에 채우기.
public sealed partial class ProfileEditorViewModel
{
    /// <summary>검증을 거쳐 프로필로 만든다. 문제가 있으면 null 과 문제 목록.</summary>
    public ConnectionProfile? TryBuild(out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        var dataSource = BuildDataSource(list);

        string? color = null;
        if (Environment != ConnectionEnvironment.Production && !string.IsNullOrWhiteSpace(ColorText))
        {
            var text = ColorText.Trim();
            if (!LabelColorRules.TryParse(text, out _, out _, out _))
            {
                list.Add("색은 #RRGGBB 형식으로 입력하세요(예: #3366CC).");
            }
            else if (LabelColorRules.IsRedFamily(text))
            {
                list.Add(LabelColorRules.RedReservedMessage);
            }
            else
            {
                color = text.ToUpperInvariant();
            }
        }

        if (!double.IsFinite((double)ConnectTimeoutSeconds) || ConnectTimeoutSeconds < 1 || ConnectTimeoutSeconds > 3600)
        {
            list.Add("접속 제한 시간은 1~3600 초입니다.");
        }

        if (KeepAliveSeconds < 0 || KeepAliveSeconds > 86400)
        {
            list.Add("연결 유지 간격은 0(끔) 또는 60 초 이상입니다.");
        }

        var nls = new NlsSettings
        {
            DateFormat = NullIfBlank(NlsDateFormat),
            TimestampFormat = NullIfBlank(NlsTimestampFormat),
            Language = NullIfBlank(NlsLanguage),
            Territory = NullIfBlank(NlsTerritory),
            Sort = NullIfBlank(NlsSort),
        };

        var tnsAdmin = IsTnsMode ? NullIfBlank(TnsAdmin) : null;
        var ai = AiAccess.Result;
        if (!AiVisible && AiAccess.NeedsNameConfirmation)
        {
            // 영역이 숨겨져 이름을 다시 입력할 수 없다: 올라가는 수준을 저장하지 않고 환경의 기본값(운영은 끔)으로 둔다.
            ai = ai with { AiAccess = null };
        }
        else if (!AiAccess.CanSave)
        {
            list.Add("AI 허용 수준을 올리려면 「AI」 쪽에서 접속 이름을 다시 입력하세요.");
        }

        var profile = Original with
        {
            Name = Name.Trim(),
            User = User.Trim(),
            DataSource = dataSource,
            Auth = Auth,
            TnsAdmin = tnsAdmin,
            WalletLocation = UsesWalletFolder ? NullIfBlank(WalletLocation) : null,
            ConnectTimeoutSeconds = (int)ConnectTimeoutSeconds,
            Environment = Environment,
            ReadOnly = ReadOnly,
            LicensePack = LicensePack,
            KeepAliveSeconds = (int)KeepAliveSeconds,
            Nls = nls == new NlsSettings() ? null : nls,
            ProxyUser = NullIfBlank(ProxyUser),
            Color = color,
            Group = NullIfBlank(Group),
            Comment = NullIfBlank(Comment),
            AiAccess = ai.AiAccess,
            AllowExplainPlan = ai.AllowExplainPlan,
            Dbms = Dbms,
        };

        list.AddRange(ConnectionProfileValidator.Validate(profile));
        errors = list;
        if (list.Count == 0)
        {
            RevokeAgentRunsIfAiChanged(profile);
            return profile;
        }

        return null;
    }

    /// <summary>
    /// 환경 라벨·AI 허용 수준·EXPLAIN 허용이 바뀐 접속의 진행 중인 AI 요청을 폐기한다. 요청은 시작 때의 접속 사본으로 판단하므로 바뀐 설정이 따라가지 않는다.
    /// 저장하지 않고 접속 시험만 해도 폐기될 수 있다(안전한 쪽으로 틀린다).
    /// </summary>
    private void RevokeAgentRunsIfAiChanged(ConnectionProfile profile)
    {
        if (!IsNew
            && (profile.Environment != Original.Environment || profile.AiAccess != Original.AiAccess || profile.AllowExplainPlan != Original.AllowExplainPlan))
        {
            AppAgentSessionSource.Current?.RevokeProfile(Original.Id);
        }
    }


    private void Load(ConnectionProfile p)
    {
        Dbms = p.Dbms;
        Name = p.Name;
        Group = p.Group ?? string.Empty;
        Comment = p.Comment ?? string.Empty;
        Environment = p.Environment;
        ColorText = p.Color ?? string.Empty;
        User = p.User;
        Auth = p.Auth;
        ProxyUser = p.ProxyUser ?? string.Empty;
        ReadOnly = p.ReadOnly;
        LicensePack = p.LicensePack;
        ConnectTimeoutSeconds = p.ConnectTimeoutSeconds;
        KeepAliveSeconds = p.KeepAliveSeconds;
        TnsAdmin = p.TnsAdmin ?? string.Empty;
        WalletLocation = p.WalletLocation ?? string.Empty;
        SavePassword = p.CredentialRef is not null;
        NlsDateFormat = p.Nls?.DateFormat ?? string.Empty;
        NlsTimestampFormat = p.Nls?.TimestampFormat ?? string.Empty;
        NlsLanguage = p.Nls?.Language ?? string.Empty;
        NlsTerritory = p.Nls?.Territory ?? string.Empty;
        NlsSort = p.Nls?.Sort ?? string.Empty;

        Mode = DataSourceComposer.Detect(p.DataSource);
        switch (Mode)
        {
            case ConnectionMode.HostPortService:
                if (DataSourceComposer.TryParseBasic(p.DataSource, out var tls, out var host, out var port, out var service, out var sid))
                {
                    UseTls = tls;
                    UseSid = sid;
                    Host = host;
                    Port = port;
                    Service = service;
                }

                break;
            case ConnectionMode.EasyConnect:
                EasyConnect = p.DataSource;
                break;
            default:
                TnsAlias = p.DataSource;
                break;
        }
    }

    private string BuildDataSource(List<string> errors)
    {
        switch (Mode)
        {
            case ConnectionMode.HostPortService:
                if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(Service))
                {
                    errors.Add("호스트와 서비스 이름을 입력하세요.");
                    return string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(Port) && (!int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out var p) || p is < 1 or > 65535))
                {
                    errors.Add("포트는 1~65535 사이 숫자입니다.");
                    return string.Empty;
                }

                return DataSourceComposer.Compose(UseTls, Host, Port, Service, UseSid);
            case ConnectionMode.EasyConnect:
                if (string.IsNullOrWhiteSpace(EasyConnect))
                {
                    errors.Add("접속 문자열을 입력하세요.");
                }
                else if (EasyConnectError is { Length: > 0 } parens)
                {
                    errors.Add(parens);
                }

                // 사람이 적은 여러 줄 모양 그대로 저장한다(다시 열면 같은 모양). 접속·시험 때만 한 줄로 정리한다.
                return EasyConnect.Trim();
            default:
                if (string.IsNullOrWhiteSpace(TnsAlias))
                {
                    errors.Add("TNS 별칭을 입력하세요.");
                }

                return TnsAlias.Trim();
        }
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
