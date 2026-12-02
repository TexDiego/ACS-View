using System.Collections;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ACS_View.Views;
using GridLength = Microsoft.UI.Xaml.GridLength;
using GridUnitType = Microsoft.UI.Xaml.GridUnitType;
using ColumnDefinition = Microsoft.UI.Xaml.Controls.ColumnDefinition;
using NativeSize = global::Windows.Foundation.Size;
using NativeRect = global::Windows.Foundation.Rect;

namespace ACS_View.Platforms.Windows;

/// <summary>Native layout and user invocation; MAUI keeps ownership of its item source.</summary>
internal sealed class DesktopShellNavigation(AppShell shell) : IDisposable
{
    private NavigationView? navigation;
    private INotifyCollectionChanged? observableSource;
    private readonly Dictionary<object, ShellSection> sections = new(ReferenceEqualityComparer.Instance);
    private ItemsRepeater? repeater;
    private Microsoft.UI.Xaml.Controls.Layout? originalLayout;
    private ColumnDefinition? itemsColumn;
    private ColumnDefinition? spacerColumn;
    private GridLength originalItemsWidth;
    private GridLength originalSpacerWidth;
    private long templateCallback;
    private ScrollViewer? scrollViewer;
    private Microsoft.UI.Xaml.HorizontalAlignment originalContentAlignment;
    private bool queued;
    private bool disposed;

    public void Refresh()
    {
        if (disposed) return;
        var next = shell.CurrentItem?.Handler?.PlatformView as NavigationView;
        if (ReferenceEquals(next, navigation)) { MapSections(); return; }
        Detach();
        if (next is null) return;
        navigation = next;
        observableSource = next.MenuItemsSource as INotifyCollectionChanged;
        if (observableSource is not null) observableSource.CollectionChanged += SourceChanged;
        next.ItemInvoked += ItemInvoked;
        templateCallback = next.RegisterPropertyChangedCallback(Control.TemplateProperty, (_, _) => AwaitTemplate());
        next.Loaded += Loaded;
        next.ActualThemeChanged += ThemeChanged;
        next.LayoutUpdated += FirstLayout;
        ApplyLayout();
    }

    private void AwaitTemplate()
    {
        if (navigation is null) return;
        navigation.LayoutUpdated -= FirstLayout;
        navigation.LayoutUpdated += FirstLayout;
    }
    private void Loaded(object sender, RoutedEventArgs e) => ApplyLayout();
    private void ThemeChanged(FrameworkElement sender, object args) { ApplyLayout(); AwaitTemplate(); }
    private void FirstLayout(object? sender, object e)
    {
        if (navigation is null) return;
        navigation.LayoutUpdated -= FirstLayout;
        ApplyLayout();
    }
    private void SourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (queued || navigation is null) return;
        queued = true;
        navigation.DispatcherQueue.TryEnqueue(() =>
        {
            queued = false;
            if (!disposed) { MapSections(); repeater?.InvalidateMeasure(); }
        });
    }

    private void MapSections()
    {
        if (navigation?.MenuItemsSource is not IEnumerable source || shell.CurrentItem is null) return;
        var items = source.Cast<object>().ToArray();
        var tabs = ((IShellItemController)shell.CurrentItem).GetItems().ToArray();
        // MAUI 10.0.110 MapMenuItems/SyncItems associates each visible section
        // with one model in GetItems order. No fixed index identifies Profile.
        if (items.Length != tabs.Length) { sections.Clear(); return; }
        sections.Clear();
        for (var i = 0; i < items.Length; i++) sections.Add(items[i], tabs[i]);
    }

    private void ApplyLayout()
    {
        if (navigation is null) return;
        MapSections();
        var visuals = Descendants(navigation).OfType<FrameworkElement>().ToArray();
        var host = visuals.OfType<ItemsRepeater>().FirstOrDefault(x => x.Name == "TopNavMenuItemsHost");
        var grid = visuals.OfType<Microsoft.UI.Xaml.Controls.Grid>().FirstOrDefault(x => x.Name == "TopNavGrid");
        if (host is null || grid is null || ReferenceEquals(host, repeater)) return;
        RestoreLayout();
        DependencyObject? itemHost = host;
        while (itemHost is not null && !ReferenceEquals(VisualTreeHelper.GetParent(itemHost), grid))
            itemHost = VisualTreeHelper.GetParent(itemHost);
        if (itemHost is not FrameworkElement element) return;
        var column = Microsoft.UI.Xaml.Controls.Grid.GetColumn(element);
        var spacer = grid.ColumnDefinitions.FirstOrDefault(c => c.Width.IsStar);
        if (column >= grid.ColumnDefinitions.Count || spacer is null) return;
        scrollViewer = VisualTreeHelper.GetParent(host) as ScrollViewer;
        // The repeater is normally hosted in a ScrollContentPresenter.
        DependencyObject? ancestor = host;
        while (ancestor is not null && !ReferenceEquals(ancestor, grid) && scrollViewer is null)
        {
            ancestor = VisualTreeHelper.GetParent(ancestor);
            scrollViewer = ancestor as ScrollViewer;
        }
        if (scrollViewer is not null)
        {
            originalContentAlignment = scrollViewer.HorizontalContentAlignment;
            scrollViewer.HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch;
        }
        repeater = host;
        originalLayout = host.Layout;
        itemsColumn = grid.ColumnDefinitions[column];
        spacerColumn = spacer;
        originalItemsWidth = itemsColumn.Width;
        originalSpacerWidth = spacer.Width;
        spacer.Width = GridLength.Auto;
        itemsColumn.Width = new GridLength(1, GridUnitType.Star);
        host.Layout = new SplitTabLayout(this);
        DesktopWindowAppearance.UpdateNavigation(navigation);
    }

    private bool IsProfile(UIElement element)
    {
        if (element is not NavigationViewItemBase container || navigation is null) return false;
        var item = navigation.MenuItemFromContainer(container);
        return item is not null && sections.TryGetValue(item, out var section) &&
            section.Items.Any(content => string.Equals(content.Route, "profile", StringComparison.Ordinal));
    }

    private async void ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        var item = sender.MenuItemFromContainer(args.InvokedItemContainer);
        // WinUI ItemInvoked precedes SelectionChanged; MAUI changes the section
        // in SelectionChanged. Read the outgoing ShellSection here.
        var before = shell.CurrentItem?.CurrentItem;
        if (item is not null && sections.TryGetValue(item, out var invoked) && ReferenceEquals(before, invoked))
        {
            try { await shell.ReselectTabAsync(invoked); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Tab reselection failed: {ex}"); }
        }
    }

    public bool HasOpenPopup => navigation?.XamlRoot is { } root &&
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen &&
            (p.Child is null || !Descendants(p.Child).OfType<NavigationViewItemBase>().Any(item =>
                navigation.MenuItemFromContainer(item) is { } model && sections.ContainsKey(model))));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private void RestoreLayout()
    {
        if (repeater is not null) repeater.Layout = originalLayout;
        if (itemsColumn is not null) itemsColumn.Width = originalItemsWidth;
        if (spacerColumn is not null) spacerColumn.Width = originalSpacerWidth;
        if (scrollViewer is not null) scrollViewer.HorizontalContentAlignment = originalContentAlignment;
        scrollViewer = null;
        repeater = null;
        originalLayout = null;
        itemsColumn = spacerColumn = null;
    }
    private void Detach()
    {
        if (observableSource is not null) observableSource.CollectionChanged -= SourceChanged;
        if (navigation is not null)
        {
            navigation.ItemInvoked -= ItemInvoked;
            navigation.UnregisterPropertyChangedCallback(Control.TemplateProperty, templateCallback);
            navigation.Loaded -= Loaded;
            navigation.ActualThemeChanged -= ThemeChanged;
            navigation.LayoutUpdated -= FirstLayout;
        }
        RestoreLayout();
        navigation = null;
        observableSource = null;
        sections.Clear();
    }
    public void Dispose() { disposed = true; Detach(); }

    private sealed class SplitTabLayout(DesktopShellNavigation owner) : NonVirtualizingLayout
    {
        protected override NativeSize MeasureOverride(NonVirtualizingLayoutContext context, NativeSize availableSize)
        {
            double width = 0, height = 0;
            foreach (var child in context.Children)
            {
                child.Measure(new NativeSize(double.PositiveInfinity, availableSize.Height));
                width += child.DesiredSize.Width;
                height = Math.Max(height, child.DesiredSize.Height);
            }
            // Report the sum, so NavigationView retains its native overflow measurement.
            return new NativeSize(width, height);
        }
        protected override NativeSize ArrangeOverride(NonVirtualizingLayoutContext context, NativeSize finalSize)
        {
            double left = 0;
            foreach (var child in context.Children)
            {
                var width = child.DesiredSize.Width;
                var x = owner.IsProfile(child) ? Math.Max(left, finalSize.Width - width) : left;
                child.Arrange(new NativeRect(x, 0, width, finalSize.Height));
                if (!owner.IsProfile(child)) left += width;
            }
            return finalSize;
        }
    }
}
