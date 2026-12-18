using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Security;
using Oranda.Core.Sessions;
using Oranda.Core.Storage;
using Oranda.Language.Errors;
using Oranda.Platform.Storage;

namespace Oranda.App.Features.ConnectionManager;

public sealed partial class ConnectionService
{
    /// <summary>비밀번호 저장 키 형식(data-model 5.1).</summary>
    public static string CredentialRefFor(Guid profileId) => "oranda:conn:" + profileId.ToString("D").ToLowerInvariant();

    public Task<StoredDocument<ConnectionsDocument>> LoadAsync(CancellationToken ct) => _store.LoadAsync(ct);

    public async Task<ConnectionProfile> SaveProfileAsync(ConnectionProfile profile, string? password, bool savePassword, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var id = profile.Id == Guid.Empty ? Guid.NewGuid() : profile.Id;
        var previousRef = profile.CredentialRef;
        var next = profile with
        {
            Id = id,
            CredentialRef = savePassword ? (profile.CredentialRef ?? CredentialRefFor(id)) : null,
        };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (doc.IsReadOnly)
            {
                throw new ConnectionValidationException("connections.json 이(가) 읽기 전용이라 저장하지 않는다. " + doc.Notice);
            }

            var list = doc.Value.Profiles.ToList();
            var index = list.FindIndex(p => p.Id == id);
            if (index >= 0)
            {
                // 편집기가 모르는 값(마지막 접속 시각)은 이어 받는다. 폴더를 바꾸면 직접 정렬 자리는 맨 뒤로(null).
                next = next with
                {
                    LastConnectedAt = next.LastConnectedAt ?? list[index].LastConnectedAt,
                    SortIndex = ConnectionFolders.PathEquals(ConnectionFolders.Normalize(next.Group), ConnectionFolders.Normalize(list[index].Group)) ? list[index].SortIndex : null,
                };
                list[index] = next;
            }
            else
            {
                list.Add(next);
            }

            // 검증(비밀 문자열·이름 중복)을 통과해야 비밀번호도 저장한다.
            await _store.SaveAsync(doc.Value with { Profiles = list }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (!savePassword)
        {
            if (previousRef is not null)
            {
                await _credentials.DeleteAsync(previousRef).ConfigureAwait(false);
            }
        }
        else if (!string.IsNullOrEmpty(password))
        {
            await _credentials.SaveAsync(next.CredentialRef!, Encoding.UTF8.GetBytes(password)).ConfigureAwait(false);
        }

        // 잠금 밖에서 알린다: 받는 쪽이 다시 저장소를 읽어도 막히지 않게.
        _events.Publish(new ConnectionProfileSaved(next));
        return next;
    }

    public async Task DeleteProfileAsync(Guid id, CancellationToken ct)
    {
        ConnectionProfile? removed;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
            removed = doc.Value.Profiles.FirstOrDefault(p => p.Id == id);
            if (removed is null)
            {
                return;
            }

            if (doc.IsReadOnly)
            {
                throw new ConnectionValidationException("connections.json 이(가) 읽기 전용이라 지우지 않는다.");
            }

            await _store.SaveAsync(doc.Value with { Profiles = [.. doc.Value.Profiles.Where(p => p.Id != id)] }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (removed.CredentialRef is not null)
        {
            await _credentials.DeleteAsync(removed.CredentialRef).ConfigureAwait(false);
        }

        DeleteOwnWalletFolder(removed);
    }

    public async Task<bool> HasStoredPasswordAsync(ConnectionProfile profile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ct.ThrowIfCancellationRequested();
        return !string.IsNullOrEmpty(await LoadStoredAsync(profile).ConfigureAwait(false));
    }

    public async Task<ConnectionProfile> ImportWalletAsync(string zipPath, string? walletAlias, CancellationToken ct)
    {
        var info = WalletImporter.Inspect(zipPath);
        if (!info.HasAutoLoginWallet)
        {
            throw new WalletFormatException("자동 로그인 지갑(cwallet.sso)이 없는 지갑은 지원하지 않는다.");
        }

        var chosen = walletAlias ?? info.DefaultAlias ?? throw new WalletFormatException("접속 별칭이 없다.");
        if (!info.Aliases.Contains(chosen, StringComparer.OrdinalIgnoreCase))
        {
            throw new WalletFormatException($"지갑에 '{chosen}' 별칭이 없다.");
        }

        var id = Guid.NewGuid();
        var folder = WalletFolder(id);
        WalletImporter.Extract(zipPath, folder);

        var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
        var name = UniqueName(info.SuggestedName, doc.Value.Profiles.Select(p => p.Name));
        var profile = new ConnectionProfile(name, "ADMIN", chosen, TnsAdmin: folder, WalletLocation: folder, Id: id, Group: "ADB");
        return await SaveProfileAsync(profile, null, savePassword: false, ct).ConfigureAwait(false);
    }

    public async Task UpdateFoldersAsync(Func<ConnectionsDocument, ConnectionsDocument> edit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(edit);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (doc.IsReadOnly)
            {
                throw new ConnectionValidationException("connections.json 이(가) 읽기 전용이라 폴더를 바꾸지 않는다. " + doc.Notice);
            }

            await _store.SaveAsync(edit(doc.Value), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ConnectionProfile> DuplicateProfileAsync(Guid id, CancellationToken ct)
    {
        var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
        var original = doc.Value.Profiles.FirstOrDefault(p => p.Id == id)
            ?? throw new ConnectionValidationException("복제할 접속이 없다(이미 지워졌을 수 있다).");

        var copyId = Guid.NewGuid();
        var copy = original with
        {
            Id = copyId,
            Name = UniqueName(original.Name + " (사본)", doc.Value.Profiles.Select(p => p.Name)),
            CredentialRef = null,
            LastConnectedAt = null,
        };

        var ownWallet = WalletFolder(original.Id);
        if (SamePath(original.WalletLocation, ownWallet) && Directory.Exists(ownWallet))
        {
            var target = WalletFolder(copyId);
            CopyWalletFolder(ownWallet, target);
            copy = copy with
            {
                WalletLocation = target,
                TnsAdmin = SamePath(original.TnsAdmin, ownWallet) ? target : original.TnsAdmin,
            };
        }

        return await SaveProfileAsync(copy, null, savePassword: false, ct).ConfigureAwait(false);
    }

    internal string WalletFolder(Guid id) => Path.Combine(_paths.DataDirectory, "wallets", id.ToString("D").ToLowerInvariant());

    private async Task<string?> LoadStoredAsync(ConnectionProfile profile) =>
        (await TryLoadStoredAsync(profile).ConfigureAwait(false)).Secret;

    /// <summary>
    /// 저장된 비밀번호. 없으면 null. 저장소를 읽지 못하면(키체인 접근을 거부함 등) null 과 그 이유를 돌려준다:
    /// 예외를 그대로 올리면 접속 명령이 처리되지 않은 예외로 앱을 끝내므로, 비밀번호를 묻는 쪽으로 넘긴다.
    /// </summary>
    private async Task<(string? Secret, string? Problem)> TryLoadStoredAsync(ConnectionProfile profile)
    {
        if (profile.CredentialRef is null)
        {
            return (null, null);
        }

        byte[]? bytes;
        try
        {
            bytes = await _credentials.LoadAsync(profile.CredentialRef).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, "저장된 비밀번호를 읽지 못했습니다(" + ex.Message + ").");
        }

        if (bytes is null)
        {
            return (null, null);
        }

        var text = Encoding.UTF8.GetString(bytes);
        Array.Clear(bytes);
        return (text, null);
    }

    private static bool SamePath(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a)
        && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>풀어 놓은 지갑 파일을 새 폴더로 복사하고 sqlnet.ora 의 지갑 위치를 새 폴더로 고쳐 쓴다.</summary>
    private static void CopyWalletFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            var destination = Path.Combine(target, name);
            if (string.Equals(name, "sqlnet.ora", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(destination, WalletImporter.RewriteWalletDirectory(File.ReadAllText(file), target));
            }
            else
            {
                File.Copy(file, destination, overwrite: true);
            }
        }
    }

    private void DeleteOwnWalletFolder(ConnectionProfile removed)
    {
        // 우리가 풀어 놓은 폴더(데이터 폴더 아래 wallets/{id})만 지운다. 사용자가 고른 폴더는 건드리지 않는다.
        var own = Path.GetFullPath(WalletFolder(removed.Id)).TrimEnd('\\', '/');
        if (removed.WalletLocation is { Length: > 0 } wallet
            && string.Equals(Path.GetFullPath(wallet).TrimEnd('\\', '/'), own, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(own))
        {
            try
            {
                Directory.Delete(own, recursive: true);
            }
            catch (IOException)
            {
                // 지우지 못해도 프로필 삭제는 끝났다.
            }
            catch (UnauthorizedAccessException)
            {
                // 같은 이유.
            }
        }
    }

    private async Task RecordConnectedAsync(ConnectionProfile profile, CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var doc = await _store.LoadAsync(ct).ConfigureAwait(false);
                if (doc.IsReadOnly || doc.Value.Profiles.All(p => p.Id != profile.Id))
                {
                    return;
                }

                var now = DateTimeOffset.UtcNow;
                await _store.SaveAsync(
                    doc.Value with { Profiles = [.. doc.Value.Profiles.Select(p => p.Id == profile.Id ? p with { LastConnectedAt = now } : p)] },
                    ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is ConnectionValidationException or IOException or UnauthorizedAccessException)
        {
            // 최근 접속 시각을 못 적어도 접속은 성공이다.
        }
    }

    private static string UniqueName(string wanted, IEnumerable<string> existing)
    {
        var names = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(wanted))
        {
            return wanted;
        }

        for (var i = 2; ; i++)
        {
            var candidate = $"{wanted} ({i})";
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
