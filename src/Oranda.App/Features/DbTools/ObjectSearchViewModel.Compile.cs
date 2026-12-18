using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ObjectDetail;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Shell;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;
using Oranda.Core.Schema;
using Oranda.Core.Sessions;
using Oranda.Language.Errors;
using Oranda.Core.Shell;
using Oranda.Core.Grid;

namespace Oranda.App.Features.DbTools;

public sealed partial class ObjectSearchViewModel
{
    /// <summary>
    /// 스키마의 INVALID 객체를 모두 컴파일한다. 객체마다 <c>ALTER … COMPILE</c> 을 실행 엔진으로 보내고, 의존 순서 때문에 남는 것은
    /// 진전이 없을 때까지(최대 <see cref="MaxCompilePasses"/> 번) 다시 한다. 끝나면 서버에서 INVALID 를 다시 읽어 결과를 낸다.
    /// </summary>
    public async Task CompileInvalidAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin || ResolveExec() is not { } exec)
        {
            StatusText = Session is null ? "접속이 없다" : "컴파일에 필요한 서비스가 없다";
            return;
        }

        if (!CanChange)
        {
            StatusText = "읽기 전용 접속에서는 컴파일할 수 없다";
            return;
        }

        if (ResolveStatements() is not { } statements)
        {
            StatusText = NoStatementsText;
            return;
        }

        var owner = string.IsNullOrWhiteSpace(Owner) ? DbToolsSupport.DefaultOwner(session) : Owner.Trim().ToUpperInvariant();
        var query = new ObjectSearchQuery { Owner = owner, InvalidOnly = true, Limit = 0 };
        IsBusy = true;
        CompileResults.Clear();
        try
        {
            var initial = await InvalidTargetsAsync(admin, session, query, ct);
            if (initial.Count == 0)
            {
                StatusText = "INVALID 객체가 없다";
                return;
            }

            var failures = new Dictionary<DbObjectRef, string>();
            var stopped = false;
            string? stopMessage = null;
            var pending = initial;
            for (var pass = 1; pass <= MaxCompilePasses && pending.Count > 0 && !stopped; pass++)
            {
                foreach (var obj in pending)
                {
                    ct.ThrowIfCancellationRequested();
                    var stmt = statements.Compile(obj);
                    if (stmt is null)
                    {
                        continue;
                    }

                    var outcome = await DbToolsSupport.RunAsync(exec, session, stmt, ct);
                    if (outcome.Succeeded)
                    {
                        failures.Remove(obj);
                        continue;
                    }

                    failures[obj] = outcome.Message ?? "실패";

                    // 거부·취소면 더 보내지 않는다(같은 이유로 계속 막힌다).
                    if (outcome.Status is ExecutionStatus.Denied or ExecutionStatus.Cancelled)
                    {
                        stopped = true;
                        stopMessage = outcome.Message;
                        break;
                    }
                }

                var remaining = await InvalidTargetsAsync(admin, session, query, ct);
                var progressed = remaining.Count < pending.Count;
                pending = remaining;
                if (!progressed)
                {
                    break;
                }
            }

            var stillInvalid = (await InvalidTargetsAsync(admin, session, query, ct)).ToHashSet();
            foreach (var obj in initial)
            {
                CompileResults.Add(Classify(obj, stillInvalid.Contains(obj), failures.GetValueOrDefault(obj) ?? (stopped ? stopMessage : null), statements));
            }

            var ok = CompileResults.Count(r => r.Outcome == CompileOutcome.Compiled);
            StatusText = $"INVALID {initial.Count}개 중 {ok}개 컴파일됨, {initial.Count - ok}개 남음";
        }
        catch (OperationCanceledException)
        {
            StatusText = "취소했다";
        }
        catch (Exception ex)
        {
            StatusText = "컴파일하지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 컴파일 대상 INVALID 객체: 객체 검색(Java 제외) + 그 스키마의 INVALID JAVA SOURCE·JAVA CLASS(소스 먼저, TSK-14-23).
    /// Java 쪽은 메타데이터 제공자가 서버에 JVM 이 없으면 빈 목록을 준다. 읽지 못하면 Java 없이 간다.
    /// </summary>
    private async Task<List<DbObjectRef>> InvalidTargetsAsync(ISchemaAdminProvider admin, ISession session, ObjectSearchQuery query, CancellationToken ct)
    {
        var list = (await admin.SearchObjectsAsync(session, query, ct)).Select(r => r.Ref).ToList();
        if (query.Owner is null || (Metadata ?? _services?.GetService(typeof(IMetadataProvider)) as IMetadataProvider) is not { } meta)
        {
            return list;
        }

        try
        {
            var java = await meta.ListJavaObjectsAsync(session, new ObjectQuery
            {
                Owner = query.Owner,
                ObjectTypes = ["JAVA SOURCE", "JAVA CLASS"],
                InvalidOnly = true,
            }, ct);
            list.AddRange(java.Select(j => j.Ref)
                .Where(r => r.ObjectType is "JAVA SOURCE" or "JAVA CLASS" && !list.Contains(r))
                .OrderBy(r => r.ObjectType == "JAVA SOURCE" ? 0 : 1));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Java 목록을 못 읽어도 PL/SQL 쪽 컴파일은 그대로 한다.
        catch
#pragma warning restore CA1031
        {
        }

        return list;
    }

    internal static CompileResultItem Classify(DbObjectRef obj, bool stillInvalid, string? failure, ISchemaStatements statements)
    {
        if (statements.Compile(obj) is null)
        {
            return new CompileResultItem(obj, CompileOutcome.Skipped, "컴파일할 수 없는 유형");
        }

        if (!stillInvalid)
        {
            return new CompileResultItem(obj, CompileOutcome.Compiled, null);
        }

        // 컴파일 오류가 있으면 서버는 「오류가 있는 채로 컴파일됨」(ORA-24344)을 알린다 — 실패가 아니라 INVALID 로 남은 것이다.
        return failure is not null && !DbErrorClassification.HasInMessage(failure, DbErrorKind.CompiledWithErrors)
            ? new CompileResultItem(obj, CompileOutcome.Failed, failure)
            : new CompileResultItem(obj, CompileOutcome.StillInvalid, obj.ObjectType.StartsWith("JAVA ", StringComparison.Ordinal)
                ? "컴파일 오류가 있다(객체 상세의 「컴파일 오류」 구역에서 확인)"
                : "컴파일 오류가 있다(PL/SQL 소스 편집기·컴파일 오류 창에서 확인)");
    }
}
