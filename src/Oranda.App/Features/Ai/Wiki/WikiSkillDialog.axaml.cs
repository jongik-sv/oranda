using Avalonia.Controls;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 스킬 고르기 창. 고른 스킬, 취소·닫기면 null.</summary>
public partial class WikiSkillDialog : Window
{
    public WikiSkillDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is WikiSkillDialogViewModel model)
            {
                model.CloseRequested += (_, skill) => Close(skill);
            }
        };
    }

    /// <summary><paramref name="owner"/> 위에 모달로 띄운다.</summary>
    public static async Task<WikiSkill?> ShowAsync(Window owner, WikiFolderScan scan)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await new WikiSkillDialog { DataContext = new WikiSkillDialogViewModel(scan) }.ShowDialog<WikiSkill?>(owner).ConfigureAwait(true);
    }
}
