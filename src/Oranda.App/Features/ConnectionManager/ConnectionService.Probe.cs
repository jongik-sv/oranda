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
    public async Task<PasswordChangeOutcome> ChangePasswordAsync(ConnectionProfile profile, string? oldPassword, string newPassword, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrEmpty(newPassword))
        {
            return new PasswordChangeOutcome(false, "새 비밀번호를 입력하세요.");
        }

        var old = string.IsNullOrEmpty(oldPassword) ? await LoadStoredAsync(profile).ConfigureAwait(false) : oldPassword;
        if (string.IsNullOrEmpty(old))
        {
            return new PasswordChangeOutcome(false, "현재 비밀번호를 입력하세요.");
        }

        if (DbmsServices.For<IConnectionProbe>(_services, profile) is not { } probe)
        {
            return new PasswordChangeOutcome(false, NoDriverText(profile));
        }

        try
        {
            // 저장된 프로필 그대로 넘긴다(프록시 사용자 처리 등 드라이버용 변환은 구현이 한다).
            await probe.ChangePasswordAsync(profile, old, newPassword, ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            // 이 DBMS 는 비밀번호 변경을 지원하지 않는다(Tibero). 개발자용 예외 문구 대신 사용자 문구.
            return new PasswordChangeOutcome(false, $"이 DBMS({profile.Dbms})에서는 비밀번호 변경을 지원하지 않습니다.");
        }
        catch (Exception ex) when (IsDriverFailure(ex, profile))
        {
            return new PasswordChangeOutcome(false, FirstLine(ex.Message));
        }

        // 새 비밀번호는 접속 후 저장소에만 갱신한다(data-model 5.1).
        if (profile.CredentialRef is not null)
        {
            await _credentials.SaveAsync(profile.CredentialRef, Encoding.UTF8.GetBytes(newPassword)).ConfigureAwait(false);
        }

        return new PasswordChangeOutcome(true, "비밀번호를 바꿨습니다.");
    }

    public async Task<ConnectionTestOutcome> TestConnectionAsync(ConnectionProfile profile, string? password, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var secret = string.IsNullOrEmpty(password) ? await LoadStoredAsync(profile).ConfigureAwait(false) : password;
        if (string.IsNullOrEmpty(secret))
        {
            return new ConnectionTestOutcome(ConnectStatus.PasswordRequired, $"'{profile.Name}' 의 비밀번호를 입력하세요.");
        }

        if (DbmsServices.For<IConnectionProbe>(_services, profile) is not { } prober)
        {
            return new ConnectionTestOutcome(ConnectStatus.Failed, $"접속 시험 실패: {NoDriverText(profile)}");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();

        // 저장된 프로필 그대로 넘긴다(프록시 표기·tnsnames.ora 펼치기 같은 드라이버용 변환은 구현이 한다).
        var probe = await prober.ProbeAsync(profile, secret, ct).ConfigureAwait(false);
        watch.Stop();
        if (probe.Succeeded)
        {
            var version = probe.ServerVersion ?? "(알 수 없음)";
            var label = ServerLabel(version);
            // 성공이어도 구현이 안내를 실을 수 있다(예: 버전 뷰를 볼 권한이 없어 드라이버가 알려 준 버전으로 대신함).
            var notice = FirstLine(probe.Message ?? string.Empty).Replace(secret, "***", StringComparison.Ordinal);
            return new ConnectionTestOutcome(
                ConnectStatus.Connected,
                $"접속 시험 성공: 서버 {version}{(label is null ? string.Empty : $"({label})")}, {watch.Elapsed.TotalMilliseconds:0} ms 걸림.{(notice.Length == 0 ? string.Empty : " " + notice)}",
                version,
                watch.Elapsed);
        }

        // 드라이버 메시지에 비밀번호가 섞여 나오는 일은 없어야 하지만, 상태 줄로 나가기 전에 한 번 더 지운다.
        var message = FirstLine(probe.Message ?? string.Empty).Replace(secret, "***", StringComparison.Ordinal);
        int? errorNumber = probe.Error is { Number: not 0 } error ? error.Number : null;
        if (errorNumber is { } number)
        {
            // 드라이버가 번호를 따로 주고 글에는 접두(ORA-·TBR-)가 없을 수 있다: DBMS 의 표기로 앞에 붙인다.
            var shown = DbErrorCodes.Display(probe.Error!.Dbms, number);
            var family = shown[..(shown.IndexOf('-') + 1)];
            if (!message.StartsWith(family, StringComparison.OrdinalIgnoreCase))
            {
                message = $"{shown}: {message}";
            }
        }

        var status = probe.ServerVersion is null ? ConnectStatus.Failed : ConnectStatus.Unsupported;
        var prefix = status == ConnectStatus.Unsupported ? $"지원하지 않는 서버 버전 {probe.ServerVersion}" : "접속 시험 실패";
        return new ConnectionTestOutcome(status, $"{prefix}: {message}", probe.ServerVersion, watch.Elapsed, errorNumber);
    }

    /// <summary>이 DBMS 용 접속 드라이버(IConnectionProbe 구현)가 없을 때의 안내(드라이버 어셈블리가 빠진 빌드·아직 안 만든 DBMS).</summary>
    private static string NoDriverText(ConnectionProfile profile) =>
        $"이 DBMS({profile.Dbms}) 용 드라이버가 없어 접속 시험·비밀번호 변경을 할 수 없습니다.";

    /// <summary>
    /// 접속·시험이 던진 예외를 「실패 결과」로 돌려줄 드라이버 오류인가: 일반 입출력·인수 오류, 그 DBMS 드라이버의 예외
    /// (<see cref="IDbErrorClassifier.FromException"/>), 또는 글에 서버 오류 코드(ORA-·TBR-)가 있는 것.
    /// </summary>
    private bool IsDriverFailure(Exception ex, ConnectionProfile profile) =>
        ex is InvalidOperationException or ArgumentException or IOException or TimeoutException or NotSupportedException
        || DbmsServices.For<IDbErrorClassifier>(_services, profile)?.FromException(ex) is not null
        || DbErrorClassification.CodeOf(ex) is not null;

    /// <summary>서버 버전 문자열의 짧은 이름(23 이상 = 26ai, 19 = 19c, 11 = 11g). 읽을 수 없으면 null.</summary>
    internal static string? ServerLabel(string? version)
    {
        var head = version?.Split('.', 2)[0];
        return int.TryParse(head, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major)
            ? major >= 23 ? "26ai" : major < 12 ? major + "g" : major + "c"
            : null;
    }

    /// <summary>
    /// 비밀번호 만료(<see cref="DbErrorKind.PasswordExpired"/>)인가. 조립이 <see cref="DbErrorClassification.Selector"/> 를 연결했으면 그 분류로,
    /// 아니면 이 서비스의 선택기가 주는 프로필 DBMS 의 <see cref="IDbErrorClassifier"/> 로 판정한다(드라이버 예외 자체 → 글 속 오류 번호 순).
    /// </summary>
    private bool IsPasswordExpired(Exception ex, ConnectionProfile profile)
    {
        if (DbErrorClassification.Has(ex, DbErrorKind.PasswordExpired))
        {
            return true;
        }

        if (DbmsServices.For<IDbErrorClassifier>(_services, profile) is not { } classifier)
        {
            return false;
        }

        if (classifier.FromException(ex)?.Kind == DbErrorKind.PasswordExpired)
        {
            return true;
        }

        // 드라이버 예외가 감싸져 글만 남은 경우: 「ORA-28001」·「TBR-…」 의 번호 부분을 그 DBMS 분류기로 옮긴다.
        var code = DbErrorClassification.CodeOf(ex);
        return code is not null
            && int.TryParse(code.AsSpan(code.IndexOf('-') + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && classifier.Classify(number) == DbErrorKind.PasswordExpired;
    }
}
