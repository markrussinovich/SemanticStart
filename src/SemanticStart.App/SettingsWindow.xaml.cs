using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SemanticStart.Core.Indexing;
using Forms = System.Windows.Forms;
using Size = System.Windows.Size;

namespace SemanticStart.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettingsService _settingsService;
    private readonly SemanticSearchService _searchService;
    private readonly ActivationManager _activationManager;
    private readonly IndexRebuildCoordinator _rebuilds;
    private readonly double _preferredWidth;
    private readonly double _preferredHeight;
    private AppSettings _settings;
    private bool _loading;
    private bool _setupMode;
    private bool _capturingHotKey;
    private bool _updatingWorkArea;
    private Rect _workArea = Rect.Empty;

    public event Action<AppSettings>? SettingsSaved;

    public SettingsWindow(
        AppSettingsService settingsService,
        SemanticSearchService searchService,
        ActivationManager activationManager,
        IndexRebuildCoordinator rebuilds,
        bool setupMode = false)
    {
        InitializeComponent();
        _preferredWidth = Width;
        _preferredHeight = Height;
        ThemeService.Refresh();
        ThemeService.ApplyWindowChrome(this);
        _settingsService = settingsService;
        _searchService = searchService;
        _activationManager = activationManager;
        _rebuilds = rebuilds;
        _settings = settingsService.Load();
        VersionText.Text = $"SemanticStart {ProductVersion}";
        LoadControls();
        Loaded += (_, _) => RefreshTaskbarPin();
        Activated += (_, _) => RefreshTaskbarPin();
        if (setupMode)
            EnterSetupMode();

        // The window can open while a rebuild is already running - the tray starts one, and so does
        // first run - so it adopts the current state rather than assuming it is idle.
        _rebuilds.StateChanged += OnRebuildStateChanged;
        ApplyRebuildState(_rebuilds.State);

        _ = RefreshIndexStatsAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        UpdateWorkArea(keepVisible: true);
        LocationChanged += (_, _) => UpdateWorkArea(keepVisible: false);
        SizeChanged += (_, _) => UpdateWorkArea(keepVisible: true);
        StateChanged += (_, _) => UpdateWorkArea(keepVisible: true);
        DpiChanged += (_, _) => QueueWorkAreaUpdate();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => QueueWorkAreaUpdate();

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.Desktop)
            QueueWorkAreaUpdate();
    }

    private void QueueWorkAreaUpdate() => Dispatcher.BeginInvoke(() => UpdateWorkArea(keepVisible: true));

    private void UpdateWorkArea(bool keepVisible)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || WindowState != WindowState.Normal || _updatingWorkArea)
            return;

        var bounds = Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var workArea = new Rect(bounds.Left / dpi.DpiScaleX, bounds.Top / dpi.DpiScaleY,
            bounds.Width / dpi.DpiScaleX, bounds.Height / dpi.DpiScaleY);

        bool workAreaChanged = workArea != _workArea;
        if (!keepVisible && !workAreaChanged)
            return;

        // Applying the limits and repositioning can raise more size and location events.
        _updatingWorkArea = true;
        try
        {
            if (workAreaChanged)
            {
                _workArea = workArea;
                LimitToWorkArea(workArea.Size);
            }

            // A display or scaling change can leave the window outside the work area.
            var left = Math.Clamp(Left, workArea.Left, workArea.Right - Math.Min(Width, workArea.Width));
            var top = Math.Clamp(Top, workArea.Top, workArea.Bottom - Math.Min(ActualHeight, workArea.Height));
            if (left != Left)
                Left = left;
            if (top != Top)
                Top = top;
        }
        finally
        {
            _updatingWorkArea = false;
        }
    }

    internal void LimitToWorkArea(Size size)
    {
        Width = Math.Min(_preferredWidth, Math.Max(1, size.Width - 40));
        bool narrow = Width < 560;
        SettingsTabs.TabStripPlacement = narrow ? Dock.Top : Dock.Left;
        // Wrapped text and the top tab strip need more height on narrow displays.
        Height = Math.Min(narrow ? 600 : _preferredHeight, Math.Max(1, size.Height));
    }

    /// <summary>
    /// Informational version stamped by the build, with any source-control suffix
    /// (for example "1.0.0+abc1234") trimmed off.
    /// </summary>
    private static string ProductVersion
    {
        get
        {
            var assembly = typeof(SettingsWindow).Assembly;
            var informational = assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;

            var version = informational ?? assembly.GetName().Version?.ToString() ?? "unknown";
            var plus = version.IndexOf('+');
            return plus >= 0 ? version[..plus] : version;
        }
    }

    /// <summary>
    /// Starts a rebuild and leaves it running whether or not this window survives.
    /// </summary>
    public Task RebuildIndexAsync(bool force)
    {
        if (_setupMode)
        {
            if (!ApplySettings(ReadSettings() with { SetupCompleted = true }, keepEditsOnFailure: true))
                return Task.CompletedTask;

            ExitSetupMode();
        }

        SettingsTabs.SelectedItem = IndexTab;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => ProgressText.BringIntoView());
        return _rebuilds.StartAsync(_settings, force);
    }

    /// <summary>
    /// First run shows the whole settings page rather than a separate setup dialog, because the
    /// build that follows opens this page for its progress anyway. Nothing is built until the user
    /// chooses Build index, and closing first keeps setup pending for the next launch.
    /// </summary>
    private void EnterSetupMode()
    {
        _setupMode = true;
        Title = "Set up SemanticStart";
        SetupBanner.Visibility = Visibility.Visible;
        RebuildButton.Visibility = Visibility.Collapsed;
        BuildIndexButton.Visibility = Visibility.Visible;
        CloseButton.Content = "Cancel";

        // Recommended defaults for a new install. Online lookup already defaults on; starting at
        // sign-in is what makes the hotkey work without remembering to launch anything.
        _loading = true;
        LoginBox.IsChecked = true;
        _loading = false;
    }

    private void ExitSetupMode()
    {
        _setupMode = false;
        Title = "SemanticStart Settings";
        SetupBanner.Visibility = Visibility.Collapsed;
        RebuildButton.Visibility = Visibility.Visible;
        BuildIndexButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = "Close";
    }

    /// <summary>Whether the window is showing first-run setup. Exposed for tests.</summary>
    internal bool IsSetupMode => _setupMode;

    private void OnRebuildStateChanged(object? sender, IndexRebuildState state) =>
        Dispatcher.BeginInvoke(() => ApplyRebuildState(state));

    private void ApplyRebuildState(IndexRebuildState state)
    {
        ProgressBar.Value = state.Fraction;
        ProgressText.Text = state.Message;
        RebuildButton.IsEnabled = !state.IsRunning;

        // Says the one thing the user cannot find out by looking: that the work is not tied to this
        // window. Without it the only safe-looking option is to sit and wait for a job that takes
        // minutes.
        BackgroundNote.Visibility = state.IsRunning ? Visibility.Visible : Visibility.Collapsed;

        // The stats block claims the index is empty while a build is filling it, and tells the user
        // to press a button that is disabled. Re-render so it describes what is actually happening.
        RenderIndexStats(_lastStats);

        if (state.Outcome is not null || state.Message.StartsWith("Searchable:", StringComparison.Ordinal))
            _ = RefreshIndexStatsAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        // Deliberately does not cancel the rebuild. Closing a window is not a request to throw away
        // several minutes of indexing.
        _rebuilds.StateChanged -= OnRebuildStateChanged;

        ResumeHotKeyAfterCapture();

        base.OnClosed(e);
    }

    private void LoadControls()
    {
        _loading = true;
        HotKeyBox.HotKey = _settings.HotKey;
        BackgroundRefreshBox.IsChecked = _settings.BackgroundRefresh;
        OnlineBox.IsChecked = _settings.AllowOnlineEnrichment;
        LoginBox.IsChecked = _settings.LaunchAtLogin;
        LimitSlider.Value = _settings.ResultLimit;
        DebounceSlider.Value = _settings.SearchDebounceMilliseconds;
        _loading = false;

        UpdateHotKeyStatus();
    }

    /// <summary>
    /// What to say when the index holds nothing. Telling the user to rebuild while a rebuild is
    /// running contradicts the progress bar directly below and points at a disabled button.
    /// </summary>
    internal static string EmptyIndexMessage(bool rebuilding, bool setup = false) => rebuilding
        ? "Index is empty. The build below is populating it."
        : setup
            ? "Index is empty. Choose Build index to create it."
            : "Index is empty. Rebuild to populate it.";

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading && IsLoaded && !_setupMode)
            ApplySettings(ReadSettings(control: sender));
    }

    private void Setting_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Setting_Changed(sender, e);

    /// <summary>The chord currently shown in the hotkey field. Exposed so a test can read what the user sees.</summary>
    internal string HotKeyDisplayText => HotKeyBox.HotKey;

    /// <summary>
    /// Shows the hotkey that is genuinely in force. These can differ for two reasons now: the
    /// captured chord may not be usable at all, or it may be valid but already owned by another
    /// app, in which case registration falls back to a free one. Both need saying, because in each
    /// case pressing what was captured does nothing.
    /// </summary>
    private void UpdateHotKeyStatus()
    {
        if (!HotKeySpec.TryParse(HotKeyBox.HotKey, out _, out var error))
        {
            HotKeyStatus.Text = error;
            return;
        }

        if (_setupMode && !string.Equals(HotKeyBox.HotKey, _settings.HotKey, StringComparison.OrdinalIgnoreCase))
        {
            HotKeyStatus.Text = $"{HotKeyBox.HotKey} will be applied when you build the index.";
            return;
        }

        var active = _activationManager.ActiveHotKey;

        HotKeyStatus.Text = active switch
        {
            null => "No hotkey is active. Every candidate is already claimed by another app; pick a different one, or open SemanticStart from the tray icon.",
            _ when !string.Equals(active, _settings.HotKey, StringComparison.OrdinalIgnoreCase) =>
                $"{_settings.HotKey} is already used by another app, so {active} is active instead.",
            _ => $"{active} is active.",
        };
    }

    private void HotKeyBox_HotKeyChanged(object? sender, EventArgs e)
    {
        if (_setupMode)
            UpdateHotKeyStatus();
        else if (IsLoaded)
            ApplySettings(ReadSettings(control: HotKeyBox));
    }

    /// <summary>
    /// Reports a press that cannot be a hotkey, at the keystroke rather than later when the
    /// shortcut silently does not work.
    /// </summary>
    private void HotKeyBox_HotKeyRejected(object? sender, string reason) => HotKeyStatus.Text = reason;

    /// <summary>
    /// Hands the keyboard to the recorder. The currently assigned chord is the one a user is most
    /// likely to press while editing, and the OS delivers a registered hotkey to us as an
    /// activation rather than as key input, so without releasing it the overlay would pop up over
    /// this window and the field would never see the press.
    /// </summary>
    private void HotKeyBox_RecordingStarted(object? sender, EventArgs e)
    {
        _capturingHotKey = true;
        _activationManager.SuspendForCapture();
        HotKeyStatus.Text = "Press the shortcut you want. Esc keeps the current one.";
    }

    private void HotKeyBox_RecordingStopped(object? sender, EventArgs e)
    {
        ResumeHotKeyAfterCapture();
        UpdateHotKeyStatus();
    }

    private void ResumeHotKeyAfterCapture()
    {
        if (!_capturingHotKey)
            return;

        _capturingHotKey = false;
        _activationManager.ResumeAfterCapture();
    }

    private AppSettings ReadSettings(object? control = null)
    {
        // Setup commits all choices; a live edit only commits the control the user changed.
        bool Includes(object field) => control is null || ReferenceEquals(control, field);
        return _settings with
        {
            HotKey = Includes(HotKeyBox) && HotKeySpec.TryParse(HotKeyBox.HotKey, out var spec, out _) && spec is not null
                ? spec.Normalized : _settings.HotKey,
            BackgroundRefresh = Includes(BackgroundRefreshBox) ? BackgroundRefreshBox.IsChecked == true : _settings.BackgroundRefresh,
            AllowOnlineEnrichment = Includes(OnlineBox) ? OnlineBox.IsChecked == true : _settings.AllowOnlineEnrichment,
            LaunchAtLogin = Includes(LoginBox) ? LoginBox.IsChecked == true : _settings.LaunchAtLogin,
            ResultLimit = Includes(LimitSlider) ? (int)Math.Round(LimitSlider.Value) : _settings.ResultLimit,
            SearchDebounceMilliseconds = Includes(DebounceSlider)
                ? (int)Math.Round(DebounceSlider.Value) : _settings.SearchDebounceMilliseconds,
        };
    }

    private bool ApplySettings(AppSettings updated, bool keepEditsOnFailure = false)
    {
        if (updated == _settings)
            return true;

        if (!_settingsService.SaveOptions(updated, updateLaunchAtLogin: updated.LaunchAtLogin != _settings.LaunchAtLogin))
        {
            if (!keepEditsOnFailure)
                LoadControls();
            SaveError.Text = "Couldn't save the change. Try again.";
            SaveError.Visibility = Visibility.Visible;
            return false;
        }

        SaveError.Visibility = Visibility.Collapsed;
        bool hotKeyChanged = updated.HotKey != _settings.HotKey;
        _settings = updated;
        if (hotKeyChanged)
            _activationManager.ApplySettings(_settings);
        SettingsSaved?.Invoke(_settings);
        HotKeyBox.HotKey = _settings.HotKey;
        UpdateHotKeyStatus();
        return true;
    }

    /// <summary>Whether the "indexing runs in the background" note is showing.</summary>
    internal bool IsBackgroundNoteVisible => BackgroundNote.Visibility == Visibility.Visible;

    /// <summary>
    /// What the stats block ended up showing, as (line count, bolded value count). Exposed so a
    /// test can confirm the counts really are on separate lines, really are bold, and really are
    /// right-aligned in a column of their own, which is the whole point of building this as a grid
    /// instead of a formatted string.
    /// </summary>
    internal (int Lines, int BoldValues) IndexStatsShape
    {
        get
        {
            if (IndexStatsGrid.Visibility != Visibility.Visible)
                return (IndexStatsText.Text.Length > 0 ? 1 : 0, 0);

            var values = IndexStatsGrid.Children
                .OfType<TextBlock>()
                .Where(t => Grid.GetColumn(t) == 1)
                .ToList();

            var bold = values.Count(t =>
                t.FontWeight == FontWeights.SemiBold
                && t.HorizontalAlignment == System.Windows.HorizontalAlignment.Right);

            // Rows, not RowDefinitions: the grid also holds a rule row separating the totals from
            // the categories above them, and that is not a statistic.
            return (values.Count, bold);
        }
    }

    /// <summary>
    /// Whether a rule separates the summary rows from the category rows above them.
    /// </summary>
    internal bool IndexStatsHasSummaryRule =>
        IndexStatsGrid.Children.OfType<Border>().Any(b => Grid.GetColumnSpan(b) == 2);

    private IndexStats? _lastStats;

    private async Task RefreshIndexStatsAsync()
    {
        try
        {
            var stats = await _searchService.GetIndexStatsAsync(CancellationToken.None);
            RenderIndexStats(stats);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to read index stats");
            _lastStats = null;
            IndexStatsGrid.Children.Clear();
            IndexStatsGrid.RowDefinitions.Clear();
            IndexStatsGrid.Visibility = Visibility.Collapsed;
            IndexStatsText.Visibility = Visibility.Visible;
            IndexStatsText.Inlines.Clear();
            IndexStatsText.Text = "Index statistics unavailable.";
        }
    }

    /// <summary>
    /// Lists what the index holds, one category per line with the count in bold.
    ///
    /// Laid out as a two-column grid rather than as lines of text because the counts are the part
    /// worth scanning for. Labels vary in width, so counts set as "Label: 238" start at a
    /// different horizontal position on every row and cannot be compared without reading each one;
    /// giving them their own right-aligned column lines the digits up, which is what makes the
    /// block answer "how much of my machine did it actually find" at a glance.
    ///
    /// The single-line states - empty index, read failure - stay in the TextBlock above, since
    /// they are a sentence rather than a table.
    ///
    /// Separated from the read above so it can be exercised with known numbers.
    /// </summary>
    internal void RenderIndexStats(IndexStats? stats)
    {
        _lastStats = stats;
        IndexStatsText.Inlines.Clear();
        IndexStatsGrid.Children.Clear();
        IndexStatsGrid.RowDefinitions.Clear();

        if (stats is null || stats.Total == 0)
        {
            IndexStatsGrid.Visibility = Visibility.Collapsed;
            IndexStatsText.Visibility = Visibility.Visible;

            // "Rebuild to populate it" while a rebuild is running contradicts the progress bar
            // directly below it and points at a button that is disabled for the duration.
            IndexStatsText.Text = stats is null
                ? "Reading index..."
                : EmptyIndexMessage(_rebuilds.IsRunning, _setupMode);

            // The idle status reads "Ready", which next to an empty index looks like a finished build.
            if (stats is not null && ReferenceEquals(_rebuilds.State, IndexRebuildState.Idle))
                ProgressText.Text = "Not built yet";
            return;
        }

        var rows = new List<(string Label, string Value)>
        {
            ("Applications", stats.Apps.ToString("N0")),
            ("System utilities", stats.SystemTools.ToString("N0")),
            ("Windows settings", stats.WindowsSettings.ToString("N0")),
        };

        if (stats.Other > 0)
            rows.Add(("Other", stats.Other.ToString("N0")));

        // Total entries and Size on disk summarise the rows above rather than sitting alongside
        // them, so a rule separates the two groups instead of letting the total read as one more
        // category that happens to be much larger.
        var summaryStart = rows.Count;
        rows.Add(("Total entries", stats.Total.ToString("N0")));
        rows.Add(("Size on disk", stats.SizeDisplay));

        IndexStatsText.Visibility = Visibility.Collapsed;
        IndexStatsGrid.Visibility = Visibility.Visible;

        var caption = (Style)FindResource("Caption");
        var row = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            if (i == summaryStart)
            {
                IndexStatsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var rule = new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 5, 0, 5),
                    Background = (System.Windows.Media.Brush)FindResource("DividerBrush"),
                };

                Grid.SetRow(rule, row);
                Grid.SetColumn(rule, 0);
                Grid.SetColumnSpan(rule, 2);
                IndexStatsGrid.Children.Add(rule);
                row++;
            }

            IndexStatsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new TextBlock
            {
                Style = caption,
                Text = rows[i].Label,
                Margin = new Thickness(0, 0, 12, 0),
            };

            var value = new TextBlock
            {
                Style = caption,
                Text = rows[i].Value,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            };

            Grid.SetRow(label, row);
            Grid.SetColumn(label, 0);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);

            IndexStatsGrid.Children.Add(label);
            IndexStatsGrid.Children.Add(value);
            row++;
        }
    }

    private async void RebuildButton_Click(object sender, RoutedEventArgs e) => await RebuildIndexAsync(force: true);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Pins from the tray menu and reveals the result in Settings.
    /// </summary>
    internal void PinToTaskbar()
    {
        SettingsTabs.SelectedItem = GeneralTab;
        ChangeTaskbarPin(pinned: true);
    }

    private void PinBox_Click(object sender, RoutedEventArgs e) => ChangeTaskbarPin(PinBox.IsChecked == true);

    private void ChangeTaskbarPin(bool pinned)
    {
        var result = TaskbarPin.SetPinned(pinned);
        RefreshTaskbarPin(result.Message);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => PinStatus.BringIntoView());
    }

    private void RefreshTaskbarPin(string? feedback = null)
    {
        var state = TaskbarPin.GetState();
        PinBox.IsChecked = state.IsPinned;
        PinBox.IsEnabled = state.CanChange;
        PinStatus.Text = feedback ?? state.Message;
        PinStatus.Visibility = string.IsNullOrEmpty(PinStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TaskbarSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open taskbar settings");
        }
    }
}
