using Avalonia.Threading;
using AvaloniaEdit.CodeCompletion;
using Oranda.App.Features.Completion;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Language;
using Oranda.Core.Metadata;
using Oranda.Language.Completion;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Completion;

/// <summary>FK 조인 완성(docs/idea.md §3): 편집기 목록 맨 앞의 FK 조인 후보와, 고르면 테이블·별칭·ON 조건이 들어가는지.</summary>
public sealed partial class CompletionTests
{
    private static FakeMetadataProvider JoinMeta()
    {
        var dept = new DbObjectRef("SCOTT", "DEPT", "TABLE");
        var m = new FakeMetadataProvider();
        m.Objects.AddRange([Emp, dept]);
        m.Tables[Emp] = new TableInfo(Emp, [new ColumnInfo("EMPNO", 1, "NUMBER"), new ColumnInfo("DEPTNO", 2, "NUMBER")])
        {
            Constraints =
            [
                new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"]),
                new ConstraintInfo("FK_EMP_DEPT", ConstraintKind.ForeignKey, ["DEPTNO"])
                    { ReferencedTable = dept, ReferencedConstraint = "PK_DEPT", ReferencedColumns = ["DEPTNO"] },
            ],
        };
        m.Tables[dept] = new TableInfo(dept, [new ColumnInfo("DEPTNO", 1, "NUMBER")])
        {
            Constraints = [new ConstraintInfo("PK_DEPT", ConstraintKind.PrimaryKey, ["DEPTNO"])],
        };
        return m;
    }

    [Fact]
    public Task Join_completion_lists_fk_tables_first_and_inserts_the_on_condition() => HeadlessHost.Run(async () =>
    {
        const string sql = "SELECT * FROM emp e JOIN ";
        var (window, view, _) = Show(sql, sql.Length);
        var provider = new CompletionProvider(JoinMeta());
        var c = new CompletionController { ProviderResolver = () => provider, SessionResolver = _ => new Session() };

        Assert.True(await c.ShowCompletionAsync(view.TextEditorControl.TextArea, null, automatic: false));
        var w = Assert.IsType<CompletionWindow>(c.CurrentWindow);
        var first = Assert.IsType<CompletionData>(w.CompletionList.CompletionData[0]);
        Assert.Equal(CompletionItemKind.Join, first.Item.Kind);
        Assert.Equal("DEPT D ON E.DEPTNO = D.DEPTNO", first.Text);
        Assert.Equal("FK: EMP.DEPTNO → DEPT", first.Item.Detail);
        Assert.Equal("FK 조인", CompletionData.KindText(CompletionItemKind.Join));
        Assert.Equal("key", CompletionData.IconKey(CompletionItemKind.Join));
        Assert.True(first.Priority > w.CompletionList.CompletionData.Where(d => d != first).Max(d => d.Priority));

        Dispatcher.UIThread.RunJobs();
        Assert.Same(first, w.CompletionList.SelectedItem); // 첫 후보가 골라져 있다
        w.CompletionList.RequestInsertion(EventArgs.Empty);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(sql + "DEPT D ON E.DEPTNO = D.DEPTNO", view.TextEditorControl.Text);
        c.CloseCompletion();
        window.Close();
    });
}
