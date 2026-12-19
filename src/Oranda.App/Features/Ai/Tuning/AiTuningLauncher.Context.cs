using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Execution;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>일반 대화·튜닝의 접속 정보: 보이는 세션의 접속을 저장소의 최신 값으로 읽고, 닫힌 접속에 묶인 탭을 살핀다.</summary>
public sealed partial class AiTuningLauncher
{
    /// <summary>
    /// 일반 대화의 접속 정보: 보이는 세션의 접속을 저장소의 최신 값으로 읽어 이름·환경·허용 수준을 만든다. 접속이 없으면 문맥은 null(DB 도구 없이 답한다)이고
    /// 가리는 대화인지는 전역 가림 설정을 따르되, 활성 탭이 닫힌 운영 접속(또는 환경을 알 수 없는 접속)에 묶여 있으면 설정과 관계없이 가리는 대화다. 접속이 있는데 저장소를 읽을 수 없거나 저장소에서 사라졌으면 접속을 믿지 않고(문맥 null) 가리는 대화로 본다.
    /// 접속이 있으면 도구 실행 범위가 쓸 <c>_profile</c> 도 이 접속으로 맞춘다.
    /// 보이는 접속이 없는데 활성 SQL 탭이 접속하지 않은 운영 아닌 접속에 묶여 있으면 그 접속을 <see cref="AiGeneralScope.Bound"/> 에 싣는다(위키로 보내기만 쓴다).
    /// 일반 대화가 보는 값(문맥·가림·접속 id·닫힌 묶임)은 그대로라 일반 대화·도구의 동작은 바뀌지 않는다.
    /// </summary>
    internal async Task<AiGeneralScope> GeneralContextAsync(CancellationToken ct)
    {
        _profile = null;
        var globalMask = MaskLiteralsSetting();
        var shownProfile = services.GetService(typeof(IEventBus)) is IEventBus bus ? ExecutionState.For(bus).ShownProfile : null;
        if (shownProfile is not { } shown)
        {
            // 접속하지 않은 접속에 묶인 탭(앱을 다시 연 직후 등): 일반 대화는 지금처럼 「연결 없음」 으로 보고(가림 = 전역 설정, 운영이면 늘 가림이고 닫힘),
            // 그 접속은 위키로 보내기만 쓰게 따로 싣는다(사용자 문제 제보 2026-12-11: DB·스키마 「모름」, 접속 없음의 위키). 닫아야 하는 접속은 id 만.
            var (unsafeBinding, missingId, bound) = await ShownMissingAsync(ct).ConfigureAwait(true);
            // 닫아야 하는 묶임(운영, 환경을 알 수 없음)은 접속이 닫혀 있어도 가리는 대화다: 가림 설정이 꺼져 있다고 입력한 글과 이미지가 확인 없이 나가면 안 된다.
            return new AiGeneralScope(null, globalMask || unsafeBinding, UnsafeBinding: unsafeBinding, Bound: missingId is not { } boundId ? null : bound is null
                ? new AiBoundConnection(boundId, null, true, null, null, AiAccessLevel.Off) // 닫아야 하는 접속: 위키 고르기에만 쓴다
                : new AiBoundConnection(
                    boundId,
                    new AiContext(bound.Name, bound.Environment, AiAccessLevel.Off),
                    AiAccessPolicy.MaskLiterals(bound, globalMask, localAi: false),
                    bound.Dbms,
                    SchemaOf(bound),
                    AiAccessPolicy.Effective(bound))); // Context 의 「끔」 은 도구를 닫는 자리값: 실제 수준은 따로 싣는다
        }

        var sqlDocumentActive = SqlDocumentActive();
        if (await LatestProfileAsync(shown, ct, failClosed: true).ConfigureAwait(true) is not { } latest)
        {
            return new AiGeneralScope(null, Masking: true, shown.Id, sqlDocumentActive); // 알 수 없으면 가리는 대화로(닫힌 쪽)
        }

        _profile = latest;
        return new AiGeneralScope(
            new AiContext(latest.Name, latest.Environment, AiAccessPolicy.Effective(latest)),
            AiAccessPolicy.MaskLiterals(latest, globalMask, localAi: false), // 「로컬 AI」 판단은 보낼 곳을 읽는 흐름이 한다
            latest.Id,
            sqlDocumentActive,
            UnsafeBinding: await UnsafeBindingAsync(ct).ConfigureAwait(true), // 보이는 접속이 있어도 접속을 기다리는 PL/SQL 문서는 닫는다
            Dbms: latest.Dbms,
            Schema: SchemaOf(latest)); // 위키 프롬프트의 DB·접속 스키마
    }

    /// <summary>위키 프롬프트의 「접속 스키마」: 접속 사용자를 대문자로. 비었으면 null.</summary>
    private static string? SchemaOf(ConnectionProfile profile) => string.IsNullOrWhiteSpace(profile.User) ? null : profile.User.Trim().ToUpperInvariant();

    /// <summary>
    /// 보이는 접속이 없는데 활성 SQL 탭이 접속이 닫힌 접속에 묶여 있고(<see cref="AiGeneralScope.UnsafeBinding"/>) 그 접속이 운영이거나 저장소에서 찾을 수 없으면(읽지 못함 포함) 참.
    /// 저장소 최신 환경 라벨을 보며, 알 수 없으면 닫는다. PL/SQL 문서가 활성이면 보이는 접속이 그 문서의 세션을 따라가므로 따로 보지 않는다(문서가 아직 세션을 갖지 못했으면 접속을 알 수 없어 닫는다).
    /// </summary>
    private async Task<bool> UnsafeBindingAsync(CancellationToken ct) => (await ShownMissingAsync(ct).ConfigureAwait(true)).Unsafe;

    /// <summary>
    /// 보이는 접속이 없을 때 활성 SQL 탭이 묶인 접속(<c>SessionRouter.ShownMissing</c>, <c>Id</c>). 닫아야 하면(<see cref="UnsafeBindingAsync"/> 와 같은 판단) <c>Unsafe</c> 가 참이고
    /// 프로필은 null, 운영 아닌 저장된 접속이면 그 프로필(위키로 보내기만 쓴다). 묶인 접속이 없으면 id 도 null.
    /// </summary>
    private async Task<(bool Unsafe, Guid? Id, ConnectionProfile? Bound)> ShownMissingAsync(CancellationToken ct)
    {
        var router = SessionRouter.Find(services);

        // 접속을 기다리는 PL/SQL 문서(세션이 아직 없다)가 활성이면 그 문서의 접속을 알 수 없다: 닫는다.
        if (router?.ConnectionDocument is { Session: null })
        {
            return (true, null, null);
        }

        var missing = router?.ShownMissing;
        if (missing is not { } id)
        {
            return (false, null, null);
        }

        if (services.GetService(typeof(IConnectionStore)) is not IConnectionStore store)
        {
            return (true, id, null);
        }

        try
        {
            var profile = (await store.LoadAsync(ct).ConfigureAwait(true)).Value.Profiles.FirstOrDefault(p => p.Id == id);
            return profile is null || profile.Environment == ConnectionEnvironment.Production ? (true, id, null) : (false, id, profile);
        }
#pragma warning disable CA1031 // 저장소를 못 읽으면 환경을 알 수 없다: 닫는다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return (true, id, null);
        }
    }

    /// <summary>
    /// 접속 저장소에 있는 이 접속의 지금 프로필. 저장소에서 사라졌으면 null. 저장소를 읽을 수 없으면 <paramref name="known"/> 을 그대로 돌려주되,
    /// <paramref name="failClosed"/> 이면(이어 말하기: 낡은 환경 라벨로 가림 검사를 지나치면 안 된다) null.
    /// </summary>
    private async Task<ConnectionProfile?> LatestProfileAsync(ConnectionProfile known, CancellationToken ct, bool failClosed = false)
    {
        if (services.GetService(typeof(IConnectionStore)) is not IConnectionStore store)
        {
            return known;
        }

        try
        {
            var document = await store.LoadAsync(ct).ConfigureAwait(true);
            return document.Value.Profiles.FirstOrDefault(p => p.Id == known.Id);
        }
#pragma warning disable CA1031 // 저장소를 못 읽어도 튜닝을 막지 않고 알고 있는 사본으로 계속한다(허용 수준은 시작 확인 창이 다시 보인다).
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return failClosed ? null : known;
        }
    }

    /// <summary>이어 말하기 때: 접속의 지금 설정으로 문맥을 다시 만든다. 접속이 사라졌으면 null.</summary>
    private async Task<AiContext?> RefreshContextAsync(AiContext old, CancellationToken ct)
    {
        if (_profile is not { } known || await LatestProfileAsync(known, ct, failClosed: true).ConfigureAwait(true) is not { } latest)
        {
            return null;
        }

        _profile = latest;
        return old with { ConnectionName = latest.Name, Environment = latest.Environment, AccessLevel = AiAccessPolicy.Effective(latest) };
    }
}
