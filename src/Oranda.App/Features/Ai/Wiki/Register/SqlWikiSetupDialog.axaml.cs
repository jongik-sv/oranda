using Avalonia.Controls;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창(⓪-1 준비 · ⓪-2 설정). 결과, 취소·닫기면 null(이미 파일을 만들었으면 그 결과).</summary>
public partial class SqlWikiSetupDialog : Window
{
    public SqlWikiSetupDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SqlWikiSetupViewModel model)
            {
                model.CloseRequested += (_, result) => Close(result);
            }
        };
        Opened += (_, _) => this.FindControl<TextBox>("AreaNameBox")?.Focus();
        Closed += (_, _) => (DataContext as SqlWikiSetupViewModel)?.StopWork();
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다. 창 닫기 단추로 닫아도 이미 만든 결과는 돌려준다.</summary>
    public static async Task<SqlWikiSetupResult?> ShowAsync(Window owner, SqlWikiSetupViewModel model)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(model);
        var result = await new SqlWikiSetupDialog { DataContext = model }.ShowDialog<SqlWikiSetupResult?>(owner).ConfigureAwait(true);
        return result ?? model.Result;
    }
}
