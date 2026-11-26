using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace WiiUDownloader;

public sealed partial class MainWindow : Window
{
    private readonly Backend _backend = new();
    private readonly Config _config = Store.LoadConfig();
    private readonly ObservableCollection<QueueItem> _queue = [];
    private readonly SemaphoreSlim _sizeFetches = new(4);
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private List<Title> _titles = [];
    private Dictionary<string, Title> _byTid = [];
    private int _category = 4;
    private string _sortKey = "";
    private bool _sortDescending;
    private bool _running;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new((int)(1200 * scale), (int)(760 * scale)));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(960 * scale);
            presenter.PreferredMinimumHeight = (int)(560 * scale);
        }

        ApplyTheme();
        DecryptCheck.IsChecked = _config.DecryptContents;
        DeleteCheck.IsChecked = _config.DecryptContents && _config.DeleteEncryptedContents;
        DeleteCheck.IsEnabled = _config.DecryptContents;
        foreach (var box in RegionBoxes) box.IsChecked = (_config.SelectedRegion & RegionOf(box)) != 0;

        QueueList.ItemsSource = _queue;
        _queue.CollectionChanged += (_, _) => RefreshQueueSummary();
        RefreshQueueSummary();

        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshTitles(); };
        _backend.Event += e => DispatcherQueue.TryEnqueue(() => OnBackendEvent(e));
        Closed += (_, _) => _backend.Dispose();

        _ = LoadTitles();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    private CheckBox[] RegionBoxes => [EuropeCheck, UsaCheck, JapanCheck];

    private static int RegionOf(CheckBox box) => int.Parse((string)box.Tag);

    private void ApplyTheme()
    {
        Root.RequestedTheme = _config.DarkMode ? ElementTheme.Dark : ElementTheme.Light;
        AppWindow.TitleBar.PreferredTheme = _config.DarkMode
            ? Microsoft.UI.Windowing.TitleBarTheme.Dark
            : Microsoft.UI.Windowing.TitleBarTheme.Light;
    }

    private async Task LoadTitles()
    {
        try
        {
            _titles = await _backend.Call<List<Title>>("titles");
            _byTid = _titles.DistinctBy(t => t.Tid).ToDictionary(t => t.Tid);
            foreach (var saved in Store.LoadQueue())
                AddToQueue([Lookup(saved.Tid)], saved.Version);
            RefreshTitles();
        }
        catch (Exception e)
        {
            await Alert("Unable to load the title list", e.Message);
        }
        finally
        {
            Loading.IsActive = false;
        }
    }

    private Title Lookup(string tid) =>
        _byTid.TryGetValue(tid, out var title) ? title : new Title { Tid = tid, Name = tid, Kind = "Unknown" };

    // ---- title list ----

    private void RefreshTitles()
    {
        var query = SearchBox.Text.Trim();
        var region = _config.SelectedRegion;
        IEnumerable<Title> shown = _titles.Where(t =>
            (_category == 4 || t.Category == _category)
            && (t.Region & region) != 0
            && Search.Matches(query, t));

        Func<Title, string>? key = _sortKey switch
        {
            "tid" => t => t.Tid,
            "region" => t => t.RegionText,
            "kind" => t => t.Kind,
            "name" => t => t.Name,
            _ => null,
        };
        if (key is not null)
            shown = _sortDescending
                ? shown.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
                : shown.OrderBy(key, StringComparer.OrdinalIgnoreCase);

        TitleList.ItemsSource = shown.ToList();
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        var key = (string)((HyperlinkButton)sender).Tag;
        _sortDescending = key == _sortKey && !_sortDescending;
        _sortKey = key;
        foreach (var (header, id, label) in new[]
                 {
                     (HeaderTid, "tid", "Title ID"), (HeaderRegion, "region", "Region"),
                     (HeaderKind, "kind", "Kind"), (HeaderName, "name", "Name"),
                 })
            header.Content = id == key ? $"{label} {(_sortDescending ? "↓" : "↑")}" : label;
        RefreshTitles();
    }

    private void Categories_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is not string tag) return;
        _category = int.Parse(tag);
        if (TitleList is not null) RefreshTitles();
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void FocusSearch_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void Region_Click(object sender, RoutedEventArgs e)
    {
        var mask = RegionBoxes.Where(b => b.IsChecked == true).Sum(RegionOf);
        if (mask == 0)
        {
            ((CheckBox)sender).IsChecked = true;
            return;
        }
        _config.SelectedRegion = mask;
        Store.SaveConfig(_config);
        RefreshTitles();
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        var decrypt = DecryptCheck.IsChecked == true;
        DeleteCheck.IsEnabled = decrypt;
        if (!decrypt) DeleteCheck.IsChecked = false;
        _config.DecryptContents = decrypt;
        _config.DeleteEncryptedContents = DeleteCheck.IsChecked == true;
        Store.SaveConfig(_config);
    }

    private List<Title> SelectedTitles() => TitleList.SelectedItems.OfType<Title>().ToList();

    private async void TitleList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Title title) await ToggleQueued([title]);
    }

    private async void TitleList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Space) || SelectedTitles() is not { Count: > 0 } selected) return;
        e.Handled = true;
        await ToggleQueued(selected);
    }

    private void TitleList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        // The keyboard raises this on the row container, the mouse on an element inside it.
        var source = e.OriginalSource as FrameworkElement;
        if (((source as ListViewItem)?.Content ?? source?.DataContext) is not Title title) return;
        e.Handled = true;
        // The menu must act on the highlighted rows, so a click outside them moves the selection.
        if (!TitleList.SelectedItems.Contains(title))
        {
            TitleList.SelectedItems.Clear();
            TitleList.SelectedItems.Add(title);
        }
        var selected = SelectedTitles();

        var menu = new MenuFlyout();
        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        Add(title.Queued ? "Remove from queue" : "Add to queue", () => ToggleQueued(selected), !_running);
        Add("Download specific files…", () => ShowSpecificFiles(title), !_running);
        Add("Set title version…", async () =>
        {
            if (!title.Queued) AddToQueue([title]);
            if (_queue.FirstOrDefault(q => q.Title.Tid == title.Tid) is { } queued) await ShowVersion(queued);
        }, !_running);
        Add("Copy Title ID", () =>
        {
            var data = new DataPackage();
            data.SetText(title.Tid);
            Clipboard.SetContent(data);
            return Task.CompletedTask;
        });
        if (e.TryGetPosition(TitleList, out var point)) menu.ShowAt(TitleList, point);
        else menu.ShowAt(source);
    }

    // ---- queue ----

    private async Task ToggleQueued(List<Title> titles)
    {
        if (_running) return;
        if (titles.All(t => t.Queued))
        {
            foreach (var item in _queue.Where(q => titles.Any(t => t.Tid == q.Title.Tid)).ToList())
                Remove(item);
            Store.SaveQueue(_queue);
            return;
        }

        var added = titles.Where(t => !t.Queued).ToList();
        AddToQueue(added);
        if (_config.SuggestRelatedContent) await SuggestRelated(added);
    }

    private void AddToQueue(IEnumerable<Title> titles, int version = QueueItem.Latest)
    {
        foreach (var title in titles)
        {
            if (_queue.Any(q => q.Title.Tid == title.Tid)) continue;
            var item = new QueueItem { Title = title, Version = version };
            title.Queued = true;
            _queue.Add(item);
            if (_config.GetSizeOnQueue) _ = FetchSize(item);
        }
        Store.SaveQueue(_queue);
    }

    private async Task FetchSize(QueueItem item)
    {
        item.Size = null;
        item.SizeStatus = "calculating…";
        await _sizeFetches.WaitAsync();
        var version = item.Version;
        try
        {
            if (!_queue.Contains(item)) return;
            var size = await _backend.Call<ulong>("size", new { tid = item.Title.Tid, version });
            if (version != item.Version) return;
            item.Size = size;
            item.SizeStatus = "";
        }
        catch (Exception)
        {
            item.SizeStatus = "size unavailable";
        }
        finally
        {
            _sizeFetches.Release();
            RefreshQueueSummary();
        }
    }

    private void Remove(QueueItem item)
    {
        item.Title.Queued = false;
        _queue.Remove(item);
    }

    private void RefreshQueueSummary()
    {
        var total = _queue.Aggregate(0UL, (sum, q) => sum + (q.Size ?? 0));
        QueueSummary.Text = _queue.Count == 0 ? "" : total > 0 ? $"{_queue.Count} · {Format.Bytes(total)}" : $"{_queue.Count}";
        QueueEmpty.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.IsEnabled = _queue.Count > 0 && !_running;
        ClearButton.IsEnabled = _queue.Count > 0 && !_running;
    }

    private void QueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RemoveButton.IsEnabled = QueueList.SelectedItems.Count > 0 && !_running;
        VersionButton.IsEnabled = QueueList.SelectedItems.Count == 1 && !_running;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in QueueList.SelectedItems.OfType<QueueItem>().ToList()) Remove(item);
        Store.SaveQueue(_queue);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _queue.ToList()) Remove(item);
        Store.SaveQueue(_queue);
    }

    private async void QueueVersion_Click(object sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is QueueItem item) await ShowVersion(item);
    }

    // ---- runs ----

    private void SetRunning(bool running, string title = "")
    {
        _running = running;
        RunPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        Options.IsHitTestVisible = !running;
        DecryptCheck.IsEnabled = !running;
        DeleteCheck.IsEnabled = !running && DecryptCheck.IsChecked == true;
        DecryptMenu.IsEnabled = !running;
        TicketMenu.IsEnabled = !running;
        RunTitle.Text = title;
        RunCount.Text = "";
        RunDetail.Text = "";
        RunProgress.Value = 0;
        RunProgress.IsIndeterminate = running;
        PauseButton.Content = "Pause";
        PauseButton.IsEnabled = running;
        CancelButton.IsEnabled = running;
        if (!running)
        {
            Title = AppTitleBar.Title = "WiiUDownloader";
            foreach (var item in _queue) item.State = "";
        }
        RefreshQueueSummary();
        QueueList_SelectionChanged(this, null!);
    }

    private void OnBackendEvent(JsonElement e)
    {
        if (!_running) return;
        var kind = e.GetProperty("event").GetString();
        if (kind == "title")
        {
            var tid = e.GetProperty("tid").GetString();
            var state = e.GetProperty("state").GetString()!;
            var item = _queue.FirstOrDefault(q => q.Title.Tid == tid);
            RunCount.Text = $"Title {e.GetProperty("index").GetInt32() + 1}/{e.GetProperty("total").GetInt32()}";
            if (item is null) return;
            item.State = state;
            if (e.TryGetProperty("remove", out var remove) && remove.GetBoolean())
            {
                Remove(item);
                Store.SaveQueue(_queue);
            }
            return;
        }

        var phase = e.GetProperty("phase").GetString();
        var fraction = e.GetProperty("fraction").GetDouble();
        var name = e.GetProperty("title").GetString() ?? "";
        if (name.Length > 0) RunTitle.Text = name;
        RunProgress.IsIndeterminate = phase == "preparing";
        RunProgress.Value = fraction;
        // Decryption has no safe point to pause at.
        PauseButton.IsEnabled = phase != "decrypting";
        Title = AppTitleBar.Title = name.Length > 0 ? $"WiiUDownloader — {name}" : "WiiUDownloader";

        switch (phase)
        {
            case "preparing":
                RunDetail.Text = "Preparing…";
                break;
            case "decrypting":
                RunDetail.Text = $"Decrypting ({fraction:P0})";
                break;
            default:
                var done = e.GetProperty("done").GetDouble();
                var total = e.GetProperty("total").GetDouble();
                var speed = e.GetProperty("speed").GetDouble();
                var detail = $"{Format.Bytes(done)} / {Format.Bytes(total)}";
                if (speed > 0)
                {
                    detail += $", {Format.Bytes(speed)}/s";
                    if (total > done) detail += $", ~{Format.Duration((total - done) / speed)} left";
                }
                RunDetail.Text = detail;
                break;
        }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        var paused = await _backend.Call<bool>("pause");
        PauseButton.Content = paused ? "Resume" : "Pause";
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        PauseButton.IsEnabled = CancelButton.IsEnabled = false;
        RunDetail.Text = "Cancelling…";
        await _backend.Call("cancel");
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_queue.Count == 0 || _running) return;

        var path = _config.LastSelectedPath;
        if (!_config.RememberLastPath || !Directory.Exists(path))
        {
            if (await PickFolder() is not { } picked) return;
            path = _config.LastSelectedPath = picked;
            Store.SaveConfig(_config);
        }

        var items = _queue.Select(q => new { tid = q.Title.Tid, name = q.Name, version = q.Version }).ToList();
        var decrypt = DecryptCheck.IsChecked == true;
        var decryptOutput = _config.DecryptOutputPath;

        var result = await Run("Preparing…", () => _backend.Call<RunResult>("download", new
        {
            items,
            path,
            decrypt,
            delete = DeleteCheck.IsChecked == true,
            outputPath = decryptOutput,
            continueOnError = _config.ContinueOnError,
        }));
        if (result is null) return;

        if (result.Errors.Count > 0) await ShowDownloadErrors(result.Errors);
        else if (!result.Cancelled) await ShowSuccess(items.Count, path, decrypt ? decryptOutput : "");
    }

    /// <summary>Shows the run panel around a transfer. Returns null if it failed.</summary>
    private async Task<T?> Run<T>(string title, Func<Task<T>> action) where T : class
    {
        SetRunning(true, title);
        try
        {
            var result = await action();
            SetRunning(false);
            return result;
        }
        catch (Exception e)
        {
            SetRunning(false);
            await Alert("Error", e.Message);
            return null;
        }
    }

    private async void DecryptFolders_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(AppWindow.Id);
        var paths = (await picker.PickMultipleFoldersAsync()).Select(f => f.Path).ToList();
        if (paths.Count == 0 || _running) return;

        var result = await Run($"Decrypting {paths.Count} folder(s)…", () =>
            _backend.Call<RunResult>("decrypt", new { paths, outputPath = _config.DecryptOutputPath }));
        if (result is { Errors.Count: > 0 })
            await ShowErrorList("Decryption errors", $"{result.Errors.Count} folder(s) could not be decrypted:", result.Errors);
    }

    private async void FakeTicket_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".tmd");
        if (await picker.PickSingleFileAsync() is not { } file || _running) return;

        SetRunning(true, "Generating ticket and cert…");
        try
        {
            await _backend.Call("fakeTicket", new { path = file.Path });
            SetRunning(false);
            await Alert("Success", "Generated fake ticket and cert.");
        }
        catch (Exception error)
        {
            SetRunning(false);
            await Alert("Error", error.Message);
        }
    }

    private async Task<string?> PickFolder() =>
        (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path;
}
