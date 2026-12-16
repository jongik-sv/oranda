using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Tests.Features.AiSetup.Access;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki.Register;

/// <summary>「DB 테이블 정보 포함」 의 사전 읽기: 열린 접속만, 시노님은 실제 테이블로, DB 자체의 객체와 DB 링크 너머는 빼고. 실제 DB 는 쓰지 않는다.</summary>
public sealed class WikiTableReaderTests : IAsyncDisposable
{
    private static readonly Guid Conn = Guid.NewGuid();

    private readonly FakeMetadataProvider _meta = new();
    private readonly FakeSession _session = new();
    private readonly FakeConnections _connections = new();

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private string Owner => _session.Profile.User.ToUpperInvariant();

    private WikiTableReader Reader() => new(() => _connections, () => _meta);

    private void Table(string owner, string name)
    {
        var table = new DbObjectRef(owner, name, "TABLE");
        _meta.NameSteps[(owner, name)] = NameStep.TableOrView;
        _meta.Tables[table] = new TableInfo(table, [new ColumnInfo("A", 1, "NUMBER")]);
    }

    [Fact]
    public async Task Reads_each_table_once_and_skips_system_and_remote_objects()
    {
        _connections.Open = _session;
        Table(Owner, "EMP");
        Table("HR", "DEPT");
        Table("SYS", "DUAL");
        _meta.NameSteps[("PUBLIC", "DUAL")] = new NameStep(true, "SYS", "DUAL");

        var read = await Reader().ReadAsync(Conn, ["SELECT * FROM emp, hr.dept", "SELECT * FROM EMP, DUAL", "SELECT * FROM T1@FAR", "SELECT * FROM NO_SUCH"], null, CancellationToken.None);

        Assert.Null(read.Error);
        Assert.Equal([(Owner, "EMP"), ("HR", "DEPT")], read.Tables.Select(t => (t.Table.Owner, t.Table.Name)));
        Assert.Equal(1, read.Missing);
    }

    [Fact]
    public async Task Only_an_open_session_can_be_read()
    {
        var reader = Reader();
        Assert.Equal("접속 없이 연 창이라 DB 테이블 정보를 읽을 수 없습니다", reader.BlockedReason(null));
        Assert.Equal("접속이 열려 있지 않습니다. 이 접속을 연 뒤 다시 켜세요", reader.BlockedReason(Conn));
        Assert.NotNull((await reader.ReadAsync(Conn, ["SELECT * FROM EMP"], null, CancellationToken.None)).Error);

        _connections.Open = _session;
        Assert.Null(reader.BlockedReason(Conn));
        _session.State = SessionState.Broken;
        Assert.NotNull(reader.BlockedReason(Conn));
    }

    [Fact]
    public async Task A_dictionary_error_keeps_what_was_read()
    {
        _connections.Open = _session;
        Table(Owner, "EMP");
        _meta.NameSteps[(Owner, "BAD")] = NameStep.TableOrView; // GetTableAsync 가 KeyNotFoundException 을 낸다

        var read = await Reader().ReadAsync(Conn, ["SELECT * FROM EMP, BAD"], null, CancellationToken.None);

        Assert.Single(read.Tables);
        Assert.NotNull(read.Error);
    }
}
