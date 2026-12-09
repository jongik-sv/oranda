using System.Runtime.CompilerServices;
using Oranda.Core.Catalog;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Copy;
using Oranda.Testing;

namespace Oranda.Core.Tests.Transfer.Copy;

/// <summary>
/// 사전 점검의 객체 권한 판정(<see cref="CopyCatalogQueries.ReadObjectPrivilegesAsync"/>).
/// 롤에만 SELECT 를 준 계정(Tibero all_tab_privs 는 롤 행을 주지 않는다, 2026-12-09 버그 보고)이 「원본 읽기 권한 없음」이 되지 않아야 한다.
/// </summary>
public sealed class CopyObjectPrivilegesTests
{
    private static readonly SessionAccess Reader = new("APP_READER",
        new HashSet<string>(["CONNECT", "ROLE_APP_RW"], StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(["CREATE SESSION"], StringComparer.OrdinalIgnoreCase));

    private static Task<HashSet<string>> ReadAsync(FakeBulk bulk, string anyKind = "TABLE") =>
        CopyCatalogQueries.ReadObjectPrivilegesAsync(bulk, new IdCatalog(), new FakeCodec(), new FakeSession(TestData.Profile(), TestData.Server()),
            Reader, "APP_OWNER", "T1", anyKind, readPrivilege: false, CancellationToken.None);

    [Fact]
    public async Task Privileges_granted_to_an_enabled_role_count()
    {
        var bulk = new FakeBulk { Privileges = [["ROLE_APP_RW", "SELECT"], ["ROLE_APP_RW", "INSERT"], ["OTHER_ROLE", "DELETE"]] };

        var held = await ReadAsync(bulk);

        Assert.Equal(["INSERT", "SELECT"], held.Order(StringComparer.Ordinal));
        Assert.Empty(bulk.Probes); // 딕셔너리로 SELECT 가 보이면 확인 조회를 보내지 않는다
    }

    [Fact]
    public async Task Readable_table_missing_from_the_dictionary_is_confirmed_by_a_query_that_reads_no_rows()
    {
        var bulk = new FakeBulk();

        var held = await ReadAsync(bulk);

        Assert.Contains("SELECT", held);
        Assert.Equal(["SELECT 1 FROM \"APP_OWNER\".\"T1\" WHERE 1 = 0"], bulk.Probes);
    }

    [Fact]
    public async Task Probe_failure_leaves_select_missing()
    {
        var bulk = new FakeBulk { ProbeFails = true };

        var held = await ReadAsync(bulk);

        Assert.DoesNotContain("SELECT", held);
        Assert.Single(bulk.Probes);
    }

    [Fact]
    public async Task Sequences_are_not_probed()
    {
        var bulk = new FakeBulk();

        var held = await ReadAsync(bulk, "SEQUENCE");

        Assert.Empty(held);
        Assert.Empty(bulk.Probes);
    }

    [Fact]
    public async Task Probe_quotes_names_and_doubles_inner_quotes()
    {
        var bulk = new FakeBulk();

        Assert.True(await CopyCatalogQueries.CanSelectAsync(bulk, new FakeSession(TestData.Profile(), TestData.Server()), "app", "my\"t", CancellationToken.None));
        Assert.Equal(["SELECT 1 FROM \"app\".\"my\"\"t\" WHERE 1 = 0"], bulk.Probes);
    }

    [Fact]
    public async Task Cancelling_the_probe_is_not_read_as_no_privilege()
    {
        using var cts = new CancellationTokenSource();
        var bulk = new FakeBulk { OnProbe = cts.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CopyCatalogQueries.CanSelectAsync(bulk, new FakeSession(TestData.Profile(), TestData.Server()), "APP_OWNER", "T1", cts.Token));
    }

    /// <summary>카탈로그 글 대신 id 를 그대로 글로 돌려준다.</summary>
    private sealed class IdCatalog : ISqlCatalog
    {
        public CatalogQuery Get(string id, ServerInfo server) =>
            new(new CatalogHeader(id, 11, [], CatalogLicense.None, CatalogRac.V, id + ".sql"), id);
    }

    /// <summary><c>copy.table_privs</c> 에 <see cref="Privileges"/> 로 답하고, 확인 조회(<c>SELECT 1 FROM …</c>)는 기록한 뒤 성공하거나 실패한다.</summary>
    private sealed class FakeBulk : IBulkExecutionService
    {
        public object?[][] Privileges { get; init; } = [];

        public bool ProbeFails { get; init; }

        public Action? OnProbe { get; init; }

        public List<string> Probes { get; } = [];

        public async IAsyncEnumerable<object?[]> StreamRowsAsync(ISession s, SqlStatement query, IReadOnlyDictionary<string, BindValue> binds,
                                                                 ExecutionOptions options, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            if (query.Text.StartsWith("SELECT 1 FROM ", StringComparison.Ordinal))
            {
                Probes.Add(query.Text);
                OnProbe?.Invoke();
                ct.ThrowIfCancellationRequested();
                if (ProbeFails)
                {
                    throw new InvalidOperationException("TBR-17004: Permission denied.");
                }

                yield break;
            }

            var rows = query.Text == "copy.table_privs" ? Privileges : [];
            foreach (var row in rows)
            {
                yield return row;
            }
        }

        public Task<BulkResult> ExecuteArrayAsync(ISession s, SqlStatement stmt, IReadOnlyList<BulkColumn> columns, IReadOnlyList<object?[]> rows,
                                                  ExecutionOptions options, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
