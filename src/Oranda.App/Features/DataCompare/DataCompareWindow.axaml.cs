using System.ComponentModel;
using Avalonia.Controls;
using Oranda.App.Features.SessionMonitor;
using Oranda.Core.Grid;

namespace Oranda.App.Features.DataCompare;

/// <summary>
/// 도구 「데이터 비교…」 창. 일은 모두 <see cref="DataCompareViewModel"/> 이 하고, 이 창은 단추를 잇고 다른 행 표(<see cref="MonitorGrid"/>)의 열을 결과마다 다시 만든다.
/// </summary>
public sealed partial class DataCompareWindow : Window
{
    private DataCompareViewModel? _vm;

    public DataCompareWindow()
    {
        InitializeComponent();
        CompareButton.Click += async (_, _) =>
        {
            if (_vm is { } vm)
            {
                await vm.CompareAsync().ConfigureAwait(true);
            }
        };
        StopButton.Click += (_, _) => _vm?.Cancel();
        ScriptButton.Click += (_, _) => _vm?.OpenScript();
        CloseButton.Click += (_, _) => Close();
        DataContextChanged += (_, _) => Bind(DataContext as DataCompareViewModel);
    }

    /// <summary>지금 표에 묶인 어댑터(시험용).</summary>
    internal MonitorGridBinder<DataCompareRowItem>? RowBinder { get; private set; }

    private void Bind(DataCompareViewModel? vm)
    {
        if (_vm is { } old)
        {
            old.PropertyChanged -= OnVmChanged;
        }

        _vm = vm;
        if (vm is null)
        {
            return;
        }

        vm.PropertyChanged += OnVmChanged;
        RebuildGrid();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DataCompareViewModel.Rows))
        {
            RebuildGrid();
        }
    }

    /// <summary>결과·갈래가 바뀌면 비교한 열로 새 어댑터를 만든다(바뀐 칸은 주의색).</summary>
    private void RebuildGrid()
    {
        if (_vm is not { } vm)
        {
            return;
        }

        var columns = vm.ColumnNames.Select((name, i) => new MonitorColumn<DataCompareRowItem>(name, ColumnDataKind.Text, r => i < r.Cells.Count ? r.Cells[i] : null))
            .ToArray();
        var binder = new MonitorGridBinder<DataCompareRowItem>(RowGrid, columns, r => r)
        {
            CellWarning = (r, col) => col < r.Changed.Count && r.Changed[col],
        };
        binder.Attach(vm.Rows);
        RowBinder = binder;
    }
}
