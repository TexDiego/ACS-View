using ACS_View.ViewModels;

namespace ACS_View.Views;

public partial class VisitImportPage : ContentPage
{
    public VisitImportPage(VisitImportViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VisitImportViewModel.Issues))
                ReviewRows.SelectedItems.Clear();
        };
    }

    private void ReviewRowsSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (BindingContext is VisitImportViewModel viewModel)
            viewModel.UpdateSelection(args.CurrentSelection);
    }
}
