using System.Windows;
using Quillio.App.ViewModels;

namespace Quillio.App;

/// <summary>Diálogo de confirmação ao fechar o aplicativo com várias abas abertas.</summary>
public partial class CloseWindowDialog : Window
{
    public CloseWindowDialog(int tabCount)
    {
        InitializeComponent();
        HeadingText.Text = $"Há {tabCount} abas abertas no Quillio.";
    }

    public CloseWindowChoice Choice { get; private set; } = CloseWindowChoice.Cancel;

    public static CloseWindowChoice Show(Window owner, int tabCount)
    {
        var dialog = new CloseWindowDialog(tabCount) { Owner = owner };
        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void CloseAll_Click(object sender, RoutedEventArgs e)
    {
        Choice = CloseWindowChoice.CloseAllTabs;
        DialogResult = true;
    }

    private void CloseActive_Click(object sender, RoutedEventArgs e)
    {
        Choice = CloseWindowChoice.CloseActiveTab;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = CloseWindowChoice.Cancel;
        DialogResult = false;
    }
}
