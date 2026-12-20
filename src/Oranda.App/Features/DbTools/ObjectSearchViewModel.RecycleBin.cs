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
    /// <summary>현재 스키마의 휴지통을 읽는다.</summary>
    public async Task LoadRecycleBinAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin)
        {
            StatusText = Session is null ? "접속이 없다" : "휴지통 제공자가 없다";
            return;
        }

        try
        {
            var items = await admin.ListRecycleBinAsync(session, ct);
            RecycleBin.Clear();
            foreach (var i in items)
            {
                RecycleBin.Add(new RecycleBinRow(i));
            }

            StatusText = items.Count == 0 ? "휴지통이 비었다" : $"휴지통 {items.Count}개";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = "휴지통을 읽지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
    }

    /// <summary>항목 하나를 영구 삭제한다(이름 재입력 확인은 정책 관문이 한다). 항목을 안 주면 선택 항목.</summary>
    public Task PurgeAsync(RecycleBinItem? item = null, CancellationToken ct = default)
        => ChangeRecycleBinAsync(item ?? SelectedRecycle?.Item, static (s, i) => s.PurgeItem(i), "비웠다", ct);

    /// <summary>휴지통 전체를 비운다.</summary>
    public Task PurgeAllAsync(CancellationToken ct = default)
        => ChangeRecycleBinAsync(null, static (s, _) => s.PurgeAll(), "휴지통을 모두 비웠다", ct, allowNoItem: true);

    /// <summary>항목을 되살린다(<see cref="FlashbackName"/> 이 있으면 그 이름으로).</summary>
    public Task FlashbackAsync(RecycleBinItem? item = null, CancellationToken ct = default)
    {
        // 새 이름은 따옴표로 감싸 문장에 들어가므로 사전 이름으로 정리한다: 따옴표 없이 적은 소문자는 대문자로(소문자 표가 생기지 않게).
        var rename = string.IsNullOrWhiteSpace(FlashbackName) ? null : Oranda.Language.Editing.SelectAnalyzer.NormalizeIdentifier(FlashbackName.Trim());
        return ChangeRecycleBinAsync(item ?? SelectedRecycle?.Item, (s, i) => s.Flashback(i, rename), "되살렸다", ct);
    }

    private async Task ChangeRecycleBinAsync(RecycleBinItem? item, Func<ISchemaStatements, RecycleBinItem, SqlStatement> build, string doneText,
                                             CancellationToken ct, bool allowNoItem = false)
    {
        if (Session is not { } session || ResolveExec() is not { } exec)
        {
            StatusText = Session is null ? "접속이 없다" : "실행 엔진이 없다";
            return;
        }

        if (!CanChange)
        {
            StatusText = "읽기 전용 접속에서는 바꿀 수 없다";
            return;
        }

        if (item is null && !allowNoItem)
        {
            StatusText = "휴지통 항목을 고르세요";
            return;
        }

        if (ResolveStatements() is not { } statements)
        {
            StatusText = NoStatementsText;
            return;
        }

        IsBusy = true;
        try
        {
            var outcome = await DbToolsSupport.RunAsync(exec, session, build(statements, item!), ct);
            StatusText = outcome.Succeeded ? doneText : (outcome.Status == ExecutionStatus.Denied ? "막힘: " : "실패: ") + outcome.Message;
            if (outcome.Succeeded)
            {
                await LoadRecycleBinAsync(ct);
                StatusText = doneText;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "취소했다";
        }
        catch (Exception ex)
        {
            StatusText = "실행하지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
