using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SemanticStart.App;
using SemanticStart.Core.Model;
using Xunit;

namespace SemanticStart.Tests;

/// <summary>
/// Constructs and renders the settings window for real. Compiling XAML proves element and property
/// names resolve, but not that the window loads: a missing x:Name, a handler signature that does
/// not match its event, or code-behind touching a control before it exists all fail only when the
/// window is actually opened, which on this app means after a rebuild and a trip to the tray icon.
///
/// Everything runs in a single test on a single STA thread with a single Application, because WPF
/// allows exactly one Application per process and will not let it be replaced once it has shut
/// down. Splitting these assertions across xunit tests produced failures that looked like product
/// faults ("Cannot create more than one System.Windows.Application instance", "The Application
/// object is being shut down") but were purely artifacts of the harness.
/// </summary>
public class SettingsWindowSmokeTests
{
    [Fact]
    public void SettingsWindowRendersWithTheSavedHotKeyAndReadableIndexStats()
    {
        Exception? failure = null;
        string? hotKeyText = null;
        var backgroundNoteVisibleWhenIdle = true;
        (int Lines, int BoldValues) statsShape = default;
        var statsHasSummaryRule = false;

        var thread = new Thread(() =>
        {
            try
            {
                // The window's styles live in Theme.xaml, and only an Application registers them
                // process-wide. Loading the dictionary into a bare Application exercises the real
                // resource lookups without constructing SemanticStart's own App: WPF runs
                // OnStartup on the first Show even though nobody called Run, and that sequence
                // registers a global hotkey and a tray icon and - because the app is
                // single-instance - hands over and shuts down whenever a copy is already running.
                // This test used to pass or fail depending on whether the developer had
                // SemanticStart open, because that shutdown closed the window under test and took
                // every application resource with it.
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/SemanticStart.App;component/Theme.xaml"),
                });

                var settings = new AppSettings();
                var settingsService = new AppSettingsService();
                var searchService = new SemanticSearchService(settings);
                var activation = new ActivationManager(Dispatcher.CurrentDispatcher, () => { }, settings);

                AppSettings? rebuiltWith = null;
                var rebuilds = new IndexRebuildCoordinator((options, _, _, _) =>
                {
                    rebuiltWith = options;
                    return Task.CompletedTask;
                }, () => 0);

                SettingsWindow ShowWindow(bool setupMode = false)
                {
                    // Templates are applied on show. Render without stealing focus.
                    var shown = new SettingsWindow(settingsService, searchService, activation, rebuilds, setupMode)
                    {
                        Opacity = 0,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                    };
                    shown.Show();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    return shown;
                }

                var window = ShowWindow();

                hotKeyText = window.HotKeyDisplayText;

                // Known numbers rather than the machine's real index: this asserts the block's
                // shape, and a test that depends on how many apps happen to be installed asserts
                // nothing repeatable.
                window.RenderIndexStats(new IndexStats(
                    Total: 553, Apps: 300, SystemTools: 150, WindowsSettings: 100, Other: 3,
                    SizeBytes: 12_345_678));
                statsShape = window.IndexStatsShape;
                statsHasSummaryRule = window.IndexStatsHasSummaryRule;

                ((CheckBox)window.FindName("OnlineBox")).IsChecked = false;
                ((Slider)window.FindName("LimitSlider")).Value = 12;
                Assert.True(settingsService.SaveOverlayHeight(488));
                ((Slider)window.FindName("DebounceSlider")).Value = 0;
                var saved = new AppSettingsService().Load();
                Assert.False(saved.AllowOnlineEnrichment);
                Assert.Equal(12, saved.ResultLimit);
                Assert.Equal(0, saved.SearchDebounceMilliseconds);
                Assert.Equal(488d, saved.OverlayHeightDip);
                Assert.False(((Button)window.FindName("BuildIndexButton")).IsVisible);

                // Nothing is rebuilding, so the note about closing the window must stay hidden.
                backgroundNoteVisibleWhenIdle = window.IsBackgroundNoteVisible;

                VerifySettingsTabsFitWithoutScrolling(window);
                VerifySettingsFitSmallWorkArea(window);
                Click(window, "CloseButton");
                Assert.False(window.IsVisible);
                Assert.Equal(saved, settingsService.Load());

                var setupWindow = ShowWindow(setupMode: true);
                Assert.True(setupWindow.IsSetupMode && setupWindow.Title.Contains("Set up"));
                Assert.True(((Button)setupWindow.FindName("BuildIndexButton")).IsVisible);
                VerifySettingsTabsFitWithoutScrolling(setupWindow);
                VerifySettingsFitSmallWorkArea(setupWindow);
                ((CheckBox)setupWindow.FindName("OnlineBox")).IsChecked = true;
                Click(setupWindow, "CloseButton");
                Assert.Equal(saved, settingsService.Load());
                Assert.Null(rebuiltWith);

                setupWindow = ShowWindow(setupMode: true);
                ((CheckBox)setupWindow.FindName("OnlineBox")).IsChecked = true;
                // Exercise setup persistence without modifying the machine's startup registration.
                ((CheckBox)setupWindow.FindName("LoginBox")).IsChecked = saved.LaunchAtLogin;
                Click(setupWindow, "BuildIndexButton");
                Assert.False(setupWindow.IsSetupMode);
                Assert.Same(setupWindow.FindName("IndexTab"), ((TabControl)setupWindow.FindName("SettingsTabs")).SelectedItem);
                Assert.NotNull(rebuiltWith);
                Assert.True(rebuiltWith.SetupCompleted && rebuiltWith.AllowOnlineEnrichment);
                Assert.Equal(rebuiltWith, settingsService.Load());
                setupWindow.Close();

                VerifyOverlayCards(searchService, settings, new AppSettingsService().Load().OverlayHeightDip);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The settings window timed out.");
        Assert.Null(failure);

        Assert.False(
            string.IsNullOrWhiteSpace(hotKeyText),
            "The hotkey field was blank after rendering, so the active chord is invisible to the user.");
        Assert.Equal(new AppSettings().HotKey, hotKeyText);

        // Six categories, six rows, and on every one a bold value in its own right-aligned column.
        // The counts are the reason to read this block, so a run-on line, an unbolded number, or a
        // count that starts wherever its label happened to end is a regression.
        Assert.Equal((6, 6), statsShape);

        // Total entries and Size on disk summarise the categories above them; without a rule the
        // total reads as one more category that happens to be far larger than the rest.
        Assert.True(statsHasSummaryRule, "Nothing separated the totals from the per-category counts.");

        Assert.False(backgroundNoteVisibleWhenIdle, "The 'indexing runs in the background' note showed with no rebuild running.");
    }

    private static void Click(Window window, string name) =>
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void VerifySettingsTabsFitWithoutScrolling(SettingsWindow window)
    {
        var tabs = (TabControl)window.FindName("SettingsTabs");
        foreach (var workArea in new[] { new Size(580, 750), new Size(800, 750) })
        {
            window.LimitToWorkArea(workArea);
            window.UpdateLayout();
            var initialSize = window.RenderSize;
            foreach (TabItem tab in tabs.Items)
            {
                tabs.SelectedItem = tab;
                window.UpdateLayout();
                var scroll = (ScrollViewer)tab.Content;
                Assert.True(scroll.ViewportHeight > 0 && scroll.ScrollableHeight == 0,
                    $"{tab.Header} required {scroll.ScrollableHeight} DIPs of scrolling in a {workArea.Width} x {workArea.Height} DIP work area (window {window.ActualHeight}, viewport {scroll.ViewportHeight}).");
                Assert.True(window.ActualHeight <= (workArea.Width >= 800 ? 580 : workArea.Height));
                Assert.Equal(initialSize, window.RenderSize);
                var card = scroll.Content is StackPanel stack ? (Border)stack.Children.Cast<UIElement>().First(child => child.IsVisible)
                    : (Border)scroll.Content;
                var close = (Button)window.FindName("CloseButton");
                Assert.InRange(Math.Abs(RightEdge(card, window) - RightEdge(close, window)), 0, 1);
                if (tab == window.FindName("SearchTab"))
                {
                    Assert.True(card.ActualHeight + card.Margin.Bottom < scroll.ViewportHeight,
                        "The Search card should end after its controls, leaving the window background below.");
                    VerifySearchSliderAlignment(window);
                }
            }
        }
        tabs.SelectedIndex = 0;
        window.LimitToWorkArea(new Size(1280, 900));
        window.UpdateLayout();

        var general = (TabItem)tabs.Items[0];
        var search = (TabItem)tabs.Items[1];
        var generalBounds = general.TransformToAncestor(tabs).TransformBounds(new Rect(general.RenderSize));
        var searchBounds = search.TransformToAncestor(tabs).TransformBounds(new Rect(search.RenderSize));
        var content = (ScrollViewer)general.Content;
        var contentOrigin = content.TranslatePoint(new Point(), tabs);
        Assert.True(generalBounds.Bottom <= searchBounds.Top && generalBounds.Right <= contentOrigin.X,
            "The section headers should stack vertically to the left of the selected page.");
    }

    private static double RightEdge(FrameworkElement element, Window window) =>
        element.TranslatePoint(new Point(element.ActualWidth, 0), window).X;

    private static void VerifySearchSliderAlignment(SettingsWindow window)
    {
        var limit = (Slider)window.FindName("LimitSlider");
        var debounce = (Slider)window.FindName("DebounceSlider");
        Assert.InRange(Math.Abs(limit.TranslatePoint(new Point(), window).X - debounce.TranslatePoint(new Point(), window).X), 0, 1);
        Assert.InRange(Math.Abs(RightEdge(limit, window) - RightEdge(debounce, window)), 0, 1);
    }

    private static void VerifySettingsFitSmallWorkArea(SettingsWindow window)
    {
        // Approximate an 800x600 screen at 200% scaling with the taskbar taking up some space.
        var workArea = new Size(400, 276);
        var originalWidth = window.ActualWidth;
        var originalHeight = window.ActualHeight;
        window.LimitToWorkArea(workArea);
        var tabs = (TabControl)window.FindName("SettingsTabs");
        tabs.SelectedItem = window.FindName("SearchTab");
        window.UpdateLayout();

        Assert.Equal(Dock.Top, tabs.TabStripPlacement);
        Assert.True(window.ActualWidth <= workArea.Width && window.ActualHeight <= workArea.Height,
            $"Settings exceeded the work area: {window.ActualWidth} x {window.ActualHeight}.");

        var debounce = (Slider)window.FindName("DebounceSlider");
        Assert.True(debounce.IsVisible && debounce.ActualWidth >= 48, "The Search tab should show a usable typing-delay slider.");
        VerifySearchSliderAlignment(window);
        Assert.False(((CheckBox)window.FindName("OnlineBox")).IsVisible);

        tabs.SelectedItem = window.FindName("IndexTab");
        window.UpdateLayout();
        Assert.False(debounce.IsVisible);
        var scroll = (ScrollViewer)window.FindName("IndexScroller");
        Assert.True(scroll.ViewportHeight > 0 && scroll.ScrollableHeight > 0,
            "The Indexing tab should scroll on a short display.");
        scroll.ScrollToEnd();
        window.UpdateLayout();
        Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset);

        var close = (Button)window.FindName("CloseButton");
        var actions = (StackPanel)close.Parent;
        var footerBounds = actions.TransformToAncestor(window).TransformBounds(new Rect(actions.RenderSize));
        Assert.True(new Rect(window.RenderSize).Contains(footerBounds),
            "The footer actions should stay within the window while the settings body scrolls.");

        window.LimitToWorkArea(new Size(1280, 900));
        tabs.SelectedIndex = 0;
        window.UpdateLayout();
        Assert.True(window.ActualWidth >= originalWidth, "Settings stayed narrow on a wider display.");
        Assert.True(window.ActualHeight >= originalHeight, "Settings stayed compressed on a taller display.");
    }

    private static void VerifyOverlayCards(SemanticSearchService searchService, AppSettings settings, double? overlayHeightDip)
    {
        using var icons = new IconProvider();
        var viewModel = new OverlayViewModel(searchService, icons, settings);
        for (var i = 0; i < 2; i++)
        {
            viewModel.Results.Add(new SearchResultItem(new SearchHit
            {
                Entity = new Entity
                {
                    Id = $"theme-preview-{i}",
                    DisplayName = $"Example application {i}",
                    Kind = EntityKind.Application,
                    LaunchKind = LaunchKind.Executable,
                    LaunchTarget = "example.exe",
                    Source = "test",
                },
                Score = 1,
                Summary = "An application with an expandable description.",
                Details = "Additional information about the application and its capabilities.",
            }));
        }
        viewModel.SelectedIndex = 0;

        var overlay = new OverlayWindow(viewModel, overlayHeightDip)
        {
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
        };
        try
        {
            overlay.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            var workArea = new System.Drawing.Rectangle(-32000, -32000, 1200, 900);
            var shortWorkArea = new System.Drawing.Rectangle(workArea.X, workArea.Y, workArea.Width, 300);
            foreach (var (work, height) in new[] { (workArea, 732), (shortWorkArea, 300), (workArea, 732) })
            {
                overlay.PositionInWorkArea(work, scale: 1.5);
                overlay.UpdateLayout();
                Assert.Equal(work.Bottom - height, overlay.PointToScreen(new Point()).Y, precision: 0);
                Assert.Equal(work.Bottom, overlay.PointToScreen(new Point(0, overlay.ActualHeight)).Y, precision: 0);
            }
            overlay.UpdateLayout();

            var settingsButton = (Button)overlay.FindName("SettingsButton");
            var search = (TextBox)overlay.FindName("SearchBox");
            var settingsBounds = settingsButton.TransformToAncestor(overlay).TransformBounds(
                new Rect(settingsButton.RenderSize));
            var searchBounds = search.TransformToAncestor(overlay).TransformBounds(new Rect(search.RenderSize));
            Assert.True(settingsBounds.Left + settingsBounds.Width / 2 > overlay.ActualWidth / 2
                && settingsBounds.Bottom < searchBounds.Top,
                "The Settings button should be in the top-right header, above the search field.");

            var placeholder = (TextBlock)search.Template.FindName("Placeholder", search);
            var placeholderLeft = placeholder.TransformToAncestor(search).Transform(new Point()).X
                + placeholder.Padding.Left;
            var caretLeft = search.GetRectFromCharacterIndex(0).Left;
            Assert.InRange(Math.Abs(placeholderLeft - caretLeft), 0, 1);

            var results = (ListBox)overlay.FindName("ResultsList");
            var first = (ListBoxItem)results.ItemContainerGenerator.ContainerFromIndex(0);
            var second = (ListBoxItem)results.ItemContainerGenerator.ContainerFromIndex(1);
            var card = (Border)first.Template.FindName("Bd", first);
            var separator = (Border)first.Template.FindName("Rule", first);
            Assert.NotNull(card.Effect);
            Assert.Equal(Visibility.Hidden, separator.Visibility);

            // The new soft card still needs a distinct keyboard-navigation state.
            viewModel.IsResultsActive = true;
            Assert.Same(overlay.FindResource("FocusStrokeBrush"), card.BorderBrush);
            viewModel.SelectedIndex = 1;
            Assert.Null(card.Effect);
            Assert.Equal(Visibility.Visible, separator.Visibility);
            Assert.NotNull(((Border)second.Template.FindName("Bd", second)).Effect);

            var collapsedHeight = second.ActualHeight;
            viewModel.Results[1].IsExpanded = true;
            overlay.UpdateLayout();
            Assert.True(second.ActualHeight > collapsedHeight, "Expanded details were clipped by the card layout.");

            // Exercise the shadow and all dynamic resources through WPF's renderer.
            var image = new RenderTargetBitmap((int)overlay.ActualWidth, (int)overlay.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            image.Render(overlay);
        }
        finally
        {
            overlay.Close();
        }
    }

    /// <summary>
    /// The empty-index line used to tell the user to rebuild while a rebuild was already running,
    /// next to a live progress bar and a disabled Rebuild button.
    /// </summary>
    [Fact]
    public void TheEmptyIndexLineDoesNotAskForARebuildWhileOneIsRunning()
    {
        Assert.Equal("Index is empty. Rebuild to populate it.", SettingsWindow.EmptyIndexMessage(rebuilding: false));

        var running = SettingsWindow.EmptyIndexMessage(rebuilding: true);
        Assert.DoesNotContain("Rebuild to populate", running, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("populating", running, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Build index", SettingsWindow.EmptyIndexMessage(rebuilding: false, setup: true));
    }
}
