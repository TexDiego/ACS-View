using ACS_View.ViewModels;
#if WINDOWS
using WindowsXaml = Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
#endif

namespace ACS_View.Views;

public partial class VetorialControl : ContentPage
{
	public VetorialControl(VetorialControlViewModel viewModel)
	{
		BindingContext = viewModel;
        InitializeComponent();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VetorialControlViewModel.Items)) UpdateContext(0);
        };
	}
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        InputFocusGuard.ClearTextInputFocus(this);
        await ((VetorialControlViewModel)BindingContext).LoadAsync();
    }
    protected override void OnDisappearing()
    {
        ((VetorialControlViewModel)BindingContext).CancelPendingSearch();
        InputFocusGuard.ClearTextInputFocus(this);
        base.OnDisappearing();
    }

    private void CollectionView_Scrolled(object sender, ItemsViewScrolledEventArgs e)
    {
        UpdateContext(e.FirstVisibleItemIndex);
#if ANDROID
        // MAUI accumulates scroll deltas on Android. A jump can leave that offset stale.
        if (VectorControlCollectionView.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView recycler)
        {
            BackToTopButton.IsVisible = recycler.CanScrollVertically(-1);
            return;
        }
#endif
        BackToTopButton.IsVisible = e.VerticalOffset > 0;
    }

    private void UpdateContext(int index)
    {
        var items = ((VetorialControlViewModel)BindingContext).Items;
        // When headers are at the top, show the context of the first residence below them.
        index = Math.Max(index, 0);
        while (index < items.Count - 1 && items[index].Kind != ACS_View.Application.DTOs.VectorRowKind.Residence)
            index++;
        string sector = "", block = "";
        for (var i = Math.Min(Math.Max(index, 0), items.Count - 1); i >= 0; i--)
        {
            if (items[i].Kind == ACS_View.Application.DTOs.VectorRowKind.Block && block.Length == 0)
                block = items[i].Title;
            if (items[i].Kind == ACS_View.Application.DTOs.VectorRowKind.Sector)
            {
                sector = items[i].Title;
                break;
            }
        }
        CurrentSectorLabel.Text = sector;
        CurrentBlockLabel.Text = block;
    }

    private void BackToTopButton_Clicked(object sender, EventArgs e)
    {
#if WINDOWS
        if (VectorControlCollectionView.Handler?.PlatformView is WindowsXaml.FrameworkElement list &&
            FindScrollViewer(list) is { } scrollViewer)
        {
            // An active scroll can settle at its current offset before WinUI accepts the jump.
            void FinishAtTop(object? sender, WindowsXaml.Controls.ScrollViewerViewChangedEventArgs args)
            {
                if (args.IsIntermediate)
                {
                    return;
                }

                scrollViewer.ViewChanged -= FinishAtTop;
                if (scrollViewer.VerticalOffset > 0)
                {
                    scrollViewer.DispatcherQueue.TryEnqueue(() => scrollViewer.ChangeView(null, 0, null, disableAnimation: true));
                }
            }

            scrollViewer.ViewChanged += FinishAtTop;
            if (scrollViewer.Content is WindowsXaml.UIElement content)
            {
                content.CancelDirectManipulations();
            }

            scrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }
#elif ANDROID
        if (VectorControlCollectionView.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView recycler)
        {
            recycler.StopScroll();
        }
#endif
        VectorControlCollectionView.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
        BackToTopButton.IsVisible = false;
    }

#if WINDOWS
    private static WindowsXaml.Controls.ScrollViewer? FindScrollViewer(WindowsXaml.DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var scrollViewer = child as WindowsXaml.Controls.ScrollViewer ?? FindScrollViewer(child);
            if (scrollViewer is not null)
            {
                return scrollViewer;
            }
        }

        return null;
    }
#endif
}
