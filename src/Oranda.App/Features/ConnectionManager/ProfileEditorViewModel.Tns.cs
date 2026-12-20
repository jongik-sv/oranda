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

// ProfileEditorViewModel 의 일부: TNS 디렉터리·별칭과 Easy Connect 입력에서 채우는 값.
public sealed partial class ProfileEditorViewModel
{
    /// <summary>
    /// TNS 디렉터리가 바뀌면 tnsnames.ora 의 별칭을 읽어 별칭 칸 제안으로 둔다. 편집 중이면(불러오는 중이 아니면) 미리 채운다:
    /// 호스트·접속 문자열이 비어 있으면 접속 방식을 「TNS 별칭」 으로 바꾸고, 별칭이 하나뿐이고 칸이 비어 있으면 그 별칭을 넣는다.
    /// </summary>
    partial void OnTnsAdminChanged(string value)
    {
        var file = TnsResolver.FindTnsNames(value.Trim());
        IReadOnlyList<string> aliases = [];
        if (file is not null)
        {
            try
            {
                aliases = [.. WalletImporter.ReadAliases(File.ReadAllText(file)).Order(StringComparer.OrdinalIgnoreCase)];
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        TnsAliases = aliases;
        if (!_loading && aliases.Count > 0)
        {
            if (Mode != ConnectionMode.TnsAlias && IsBlank(Host) && IsBlank(EasyConnect))
            {
                Mode = ConnectionMode.TnsAlias;
            }

            if (IsBlank(TnsAlias) && aliases.Count == 1)
            {
                TnsAlias = aliases[0];
            }
        }

        UpdateTnsAliasDetail();
    }

    /// <summary>
    /// tnsnames.ora 항목을 통째로(<c>별칭 = (DESCRIPTION=…)</c>) 붙여 넣으면 이름이 비었거나 앞서 별칭으로 채운 이름일 때 그 별칭을 이름으로 제안한다.
    /// 저장·접속은 별칭을 뗀 기술자를 쓴다(<see cref="ConnectStringText"/>).
    /// </summary>
    partial void OnEasyConnectChanged(string value)
    {
        if (!_loading && ConnectStringText.Parse(value).Alias is { } alias && (IsBlank(Name) || Name == _nameFromAlias))
        {
            Name = alias;
            _nameFromAlias = Name;
        }
    }

    /// <summary>별칭을 고르면 접속 요약을 보이고, 이름이 비었거나 앞서 별칭으로 채운 이름이면 이름도 별칭으로 채운다.</summary>
    partial void OnTnsAliasChanged(string value)
    {
        if (!_loading && !IsBlank(value) && (IsBlank(Name) || Name == _nameFromAlias))
        {
            Name = value.Trim();
            _nameFromAlias = Name;
        }

        UpdateTnsAliasDetail();
    }

    private void UpdateTnsAliasDetail()
    {
        var dir = TnsAdmin.Trim();
        if (dir.Length == 0)
        {
            TnsAliasDetail = string.Empty;
        }
        else if (TnsResolver.FindTnsNames(dir) is null)
        {
            TnsAliasDetail = UiText.Get("Connection.tns.noFile", "이 폴더에 tnsnames.ora 가 없습니다.");
        }
        else if (IsBlank(TnsAlias))
        {
            TnsAliasDetail = UiText.Get("Connection.tns.count", "tnsnames.ora 별칭 {0}개")
                .Replace("{0}", TnsAliases.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
        }
        else if (TnsResolver.TryResolve(dir, TnsAlias, out var descriptor))
        {
            TnsAliasDetail = TnsResolver.Summarize(descriptor) is { } summary ? "→ " + summary : string.Empty;
        }
        else
        {
            TnsAliasDetail = UiText.Get("Connection.tns.unknown", "tnsnames.ora 에 이 별칭이 없습니다.");
        }
    }
}
