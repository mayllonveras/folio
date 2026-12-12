using System.Windows;
using Quillio.App.ViewModels;

namespace Quillio.App;

/// <summary>Diálogo de confirmação com os botões Salvar / Não salvar / Cancelar.</summary>
public partial class UnsavedChangesDialog : Window
{
    public UnsavedChangesDialog(string documentName)
    {
        InitializeComponent();
        HeadingText.Text = $"Deseja salvar as alterações em \"{documentName}\"?";
    }

    public UnsavedChangesChoice Choice { get; private set; } = UnsavedChangesChoice.Cancel;

    public static UnsavedChangesChoice Show(Window owner, string documentName)
    {
        var dialog = new UnsavedChangesDialog(documentName) { Owner = owner };
        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Save;
        DialogResult = true;
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Discard;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = UnsavedChangesChoice.Cancel;
        DialogResult = false;
    }
}
