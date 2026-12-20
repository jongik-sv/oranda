using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Binds;
using Oranda.App.Shell;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Core.Shell;
using Oranda.Core.Text;
using Oranda.Core.Workspaces;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.SqlEditor;

// SqlEditorViewModel 의 일부: 작업 공간 저장 형식(WorkspaceTab)으로 바꾸고 되살리기.
public sealed partial class SqlEditorViewModel
{
    // ---- 작업 공간 ----------------------------------------------------------------------

    /// <summary>
    /// 작업 공간 탭으로 만든다. 글자는 저장 안 된 문서(파일 없음 또는 변경됨)만 담는다(data-model 2.6).
    /// 이 탭의 바인드 목록(<see cref="Binds"/>, 다른 목록을 주면 그것)에서 탭이 참조하는 바인드의 값도 담는다.
    /// </summary>
    public WorkspaceTab ToWorkspaceTab(BindVariableStore? binds = null)
    {
        bool keepContent = FilePath is null || IsDirty;
        var values = (binds ?? Binds).Snapshot(ReferencedBindNames);
        return new WorkspaceTab
        {
            Id = TabId,
            Title = Title,
            FilePath = FilePath,
            Content = keepContent ? Text : null,
            IsDirty = IsDirty,
            Encoding = Encoding,
            Caret = CaretPosition,
            SelectionStart = SelectionLength > 0 ? PositionOf(SelectionStart) : null,
            ScrollLine = Surface?.FirstVisibleLine ?? ScrollLine,
            ConnectionProfileId = ConnectionProfileId,
            Binds = values is { Count: > 0 } ? values : null,
        };
    }

    /// <summary>
    /// 작업 공간 탭을 복원한다(커서만, 선택 영역은 버린다). <paramref name="fileText"/> 는 파일에서 다시 읽은 내용(없으면 null). .sql 끝의 바인드 블록은
    /// 편집기에 보이지 않게 뗀다(값은 호스트가 바인드 변수 목록에 넣는다).
    /// </summary>
    public static SqlEditorViewModel FromWorkspaceTab(WorkspaceTab tab, string? fileText)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var vm = new SqlEditorViewModel(tab.Id == Guid.Empty ? Guid.NewGuid() : tab.Id, string.Empty)
        {
            Title = tab.Title,
            FilePath = tab.FilePath,
            Encoding = tab.Encoding,
            ConnectionProfileId = tab.ConnectionProfileId,
            ScrollLine = tab.ScrollLine,
        };
        // 바인드 값은 이 탭의 목록에 넣는다: 파일 끝 블록 먼저, 작업 공간에 남긴 값이 그 위에(작업 공간·자동 저장 쪽이 더 나중 값이다).
        if (fileText is not null && SqlEditorHost.CarriesBinds(tab.FilePath))
        {
            var (body, fileBinds) = SqlFileBinds.Split(fileText);
            fileText = body;
            if (tab.Content is null)
            {
                vm.Binds.Restore(fileBinds);
            }
        }

        vm.Binds.Restore(tab.Binds);

        var text = tab.Content ?? fileText ?? string.Empty;
        // 파일이 있어야 하는데 못 읽었고 저장된 내용도 없으면 빈 문서 + 변경됨으로 두어 닫을 때 알린다.
        bool dirty = tab.IsDirty || (tab.Content is null && fileText is null && tab.FilePath is not null);
        vm.LoadText(text, dirty);
        vm.FileUnreadable = tab.Content is null && fileText is null && tab.FilePath is not null;
        // 선택 영역은 복원하지 않고 커서 위치만 되살린다. 전체 선택이 복원된 채 키 입력이 들어가
        // 복원한 내용을 덮어쓴 사고가 있었다. 저장 형식(SelectionStart)은 읽기 호환을 위해 그대로 둔다.
        vm.Select(vm.OffsetOf(tab.Caret), 0);

        return vm;
    }
}
