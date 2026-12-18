using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.ObjectDetail;

public sealed partial class ObjectDetailViewModel
{
    /// <summary>true 면 DDL 탭이 선택돼 있다.</summary>
    [ObservableProperty]
    private bool _isDdlSelected;

    [ObservableProperty]
    private string _ddlText = string.Empty;

    // DDL 옵션(SCH-04). 바뀌면 DDL 을 다시 만든다.
    [ObservableProperty]
    private bool _includeStorage;

    [ObservableProperty]
    private bool _includeSegmentAttributes;

    [ObservableProperty]
    private bool _includeTablespace;

    [ObservableProperty]
    private bool _sqlTerminator = true;

    [ObservableProperty]
    private bool _includeDependentObjects;

    public DdlOptions CurrentOptions => new()
    {
        IncludeStorage = IncludeStorage,
        IncludeSegmentAttributes = IncludeSegmentAttributes,
        IncludeTablespace = IncludeTablespace,
        SqlTerminator = SqlTerminator,
        IncludeDependentObjects = IncludeDependentObjects,
    };

    private string? DdlError { get; set; }

    partial void OnIncludeStorageChanged(bool value) => ReloadDdlOnOptionChange();

    partial void OnIncludeSegmentAttributesChanged(bool value) => ReloadDdlOnOptionChange();

    partial void OnIncludeTablespaceChanged(bool value) => ReloadDdlOnOptionChange();

    partial void OnSqlTerminatorChanged(bool value) => ReloadDdlOnOptionChange();

    partial void OnIncludeDependentObjectsChanged(bool value) => ReloadDdlOnOptionChange();

    partial void OnIsDdlSelectedChanged(bool value)
    {
        if (value && !_opening && !_ddlLoaded && !IsNewTableMode && Target is not null && _session is not null)
        {
            DdlLoad = LoadDdlAsync(); // DDL 은 그 탭을 처음 고를 때 읽는다(DL-1)
        }
    }

    /// <summary>시험용: 마지막으로 시작한 DDL 읽기.</summary>
    internal Task? DdlLoad { get; private set; }

    private void ReloadDdlOnOptionChange()
    {
        if (_opening || Target is null || _session is null)
        {
            return;
        }

        if (IsDdlSelected)
        {
            DdlLoad = LoadDdlAsync();
        }
        else
        {
            _ddlLoaded = false; // DDL 탭을 고를 때 새 옵션으로 읽는다
        }
    }

    /// <summary>옵션이 바뀐 뒤 DDL 만 다시 읽는다.</summary>
    public async Task LoadDdlAsync(CancellationToken ct = default)
    {
        if (ResolveMeta() is not { } meta)
        {
            return;
        }

        var gen = _generation;
        IsBusy = true;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _detailCts?.Token ?? CancellationToken.None);
            await LoadDdlCoreAsync(meta, gen, linked.Token);
            if (gen == _generation && DdlError is not null)
            {
                StatusText = DdlError;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (gen == _generation)
            {
                IsBusy = false;
            }
        }
    }

    private async Task LoadDdlCoreAsync(IMetadataProvider meta, int gen, CancellationToken ct)
    {
        if (_session is null || Target is null)
        {
            return;
        }

        try
        {
            var ddl = await meta.GetDdlAsync(_session, Target, CurrentOptions, ct);
            if (gen == _generation)
            {
                DdlText = ddl;
                DdlError = null;
                _ddlLoaded = true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (gen == _generation)
            {
                DdlText = string.Empty;
                DdlError = "DDL 을 읽지 못했다: " + ex.Message;
                _ddlLoaded = true; // 옵션을 바꾸거나 새로 고치면 다시 읽는다
            }
        }
    }
}
