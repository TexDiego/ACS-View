using ACS_View.Application.Interfaces;
using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class ImportHistoryPage : ContentPage, ITabReselectionGuard
{
    private readonly ImportHistoryViewModel viewModel;

    public ImportHistoryPage(ImportHistoryViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    public bool CanLeaveForTabReselection => true;
    public bool RequiresTabReselectionConfirmation => false;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await viewModel.LoadAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Histórico", $"Não foi possível carregar: {ex.Message}", "Voltar");
        }
    }

    private async void OnImportSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ImportHistoryItem item) return;
        ((CollectionView)sender).SelectedItem = null;

        try
        {
            if (item.Entry.ImportType == "Visits")
            {
                await DisplayAlertAsync("Importação de visitas", viewModel.FormatVisitReport(item.Entry), "Fechar");
                return;
            }

            await Navigation.PushAsync(new ImportReportPage(new ImportReportViewModel(item.Entry)));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Histórico", $"Não foi possível abrir o relatório: {ex.Message}", "Voltar");
        }
    }
}
