using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace WiiUDownloader;

public sealed partial class MainWindow
{
    // WinUI allows one ContentDialog at a time and throws on a second.
    private readonly SemaphoreSlim _dialogGate = new(1);

    private ContentDialog NewDialog(string title, object content, string close = "Close") => new()
    {
        XamlRoot = Root.XamlRoot,
        RequestedTheme = Root.RequestedTheme,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        Title = title,
        Content = content,
        CloseButtonText = close,
    };

    private async Task<ContentDialogResult> Show(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private static TextBlock Text(string text, bool secondary = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = secondary ? 0.7 : 1,
    };

    private static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private Task Alert(string title, string message) => Show(NewDialog(title, Text(message)));

    private static Task OpenFolder(string path) => Launcher.LaunchFolderPathAsync(path).AsTask();

    private Task ShowSuccess(int count, string downloadPath, string decryptPath)
    {
        var separate = decryptPath.Length > 0 && decryptPath != downloadPath;
        var content = Stack(Text($"Processed {count} item(s)."), Text($"Saved to: {downloadPath}", secondary: true));
        if (separate) content.Children.Add(Text($"Decrypted to: {decryptPath}", secondary: true));

        var dialog = NewDialog("Downloads finished", content);
        dialog.PrimaryButtonText = "Open download folder";
        dialog.PrimaryButtonClick += async (_, _) => await OpenFolder(downloadPath);
        if (separate)
        {
            dialog.SecondaryButtonText = "Open decrypted folder";
            dialog.SecondaryButtonClick += async (_, _) => await OpenFolder(decryptPath);
        }
        dialog.DefaultButton = ContentDialogButton.Primary;
        return Show(dialog);
    }

    private static ScrollViewer ErrorList(IEnumerable<RunError> errors)
    {
        var list = new StackPanel { Spacing = 12 };
        foreach (var error in errors)
        {
            var name = error.Tid.Length > 0 ? $"{error.Title} [{error.Tid}]" : error.Title;
            var heading = Text(name);
            heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var entry = new StackPanel();
            entry.Children.Add(heading);
            entry.Children.Add(Text(error.ErrorType, secondary: true));
            entry.Children.Add(new TextBlock { Text = error.Error, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            list.Children.Add(entry);
        }
        return new ScrollViewer { Content = list, MaxHeight = 320 };
    }

    private Task ShowErrorList(string title, string heading, List<RunError> errors) =>
        Show(NewDialog(title, Stack(Text(heading), ErrorList(errors))));

    private async Task ShowDownloadErrors(List<RunError> errors)
    {
        var status = new HyperlinkButton
        {
            Content = "Nintendo servers might be down. View server status",
            NavigateUri = new Uri("https://www.nintendo.co.jp/netinfo/en_US/index.html"),
        };
        var dialog = NewDialog("Download errors",
            Stack(Text($"{errors.Count} title(s) failed to download:"), ErrorList(errors), status));
        dialog.PrimaryButtonText = "Queue failed titles";
        if (await Show(dialog) != ContentDialogResult.Primary) return;

        foreach (var item in _queue.ToList()) Remove(item);
        foreach (var error in errors) AddToQueue([Lookup(error.Tid)], error.Version);
    }

    private async Task SuggestRelated(List<Title> originals)
    {
        const uint game = 0x00050000, dlc = 0x0005000C, update = 0x0005000E;
        static uint High(Title t) => (uint)(Convert.ToUInt64(t.Tid, 16) >> 32);

        var taken = _queue.Select(q => q.Title.Tid).Concat(originals.Select(o => o.Tid)).ToHashSet();
        var candidates = new List<Title>();
        foreach (var original in originals)
        {
            uint[] targets = High(original) switch
            {
                game => [dlc, update],
                dlc => [game, update],
                update => [game, dlc],
                _ => [],
            };
            foreach (var target in targets)
            {
                var wanted = $"{target:x8}{original.Tid[8..]}";
                // Prefer the same region, then an overlapping one, then any.
                var match = _titles
                    .Where(t => t.Tid == wanted && !taken.Contains(t.Tid))
                    .OrderBy(t => t.Region == original.Region ? 0 : (t.Region & original.Region) != 0 ? 1 : 2)
                    .FirstOrDefault();
                if (match is null) continue;
                taken.Add(match.Tid);
                candidates.Add(match);
            }
        }
        if (candidates.Count == 0) return;

        var checks = candidates.Select(c => new CheckBox
        {
            IsChecked = true,
            Tag = c,
            Content = Stack2(c.Name, $"{c.Kind} | {c.RegionText} | {c.Tid}"),
        }).ToList();
        var list = new StackPanel { Spacing = 8 };
        foreach (var check in checks) list.Children.Add(check);

        var dialog = NewDialog("Related content found",
            Stack(Text($"You added {originals.Count} title(s). Select related items to queue as well."),
                new ScrollViewer { Content = list, MaxHeight = 320 }), "Skip");
        dialog.PrimaryButtonText = "Add selected";
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (await Show(dialog) == ContentDialogResult.Primary)
            AddToQueue(checks.Where(c => c.IsChecked == true).Select(c => (Title)c.Tag).ToList());
    }

    private static StackPanel Stack2(string first, string second)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(first));
        panel.Children.Add(Text(second, secondary: true));
        return panel;
    }

    private async Task ShowVersion(QueueItem item)
    {
        var latest = new RadioButton { Content = "Latest version", IsChecked = item.Version < 0 };
        var specific = new RadioButton { Content = "Specific version", IsChecked = item.Version >= 0 };
        var number = new NumberBox
        {
            Minimum = 0,
            Maximum = 65535,
            Value = Math.Max(item.Version, 0),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            IsEnabled = item.Version >= 0,
        };
        specific.Checked += (_, _) => number.IsEnabled = true;
        latest.Checked += (_, _) => number.IsEnabled = false;
        var link = new HyperlinkButton
        {
            Content = "List of versions on the WiiUBrew Title Database",
            NavigateUri = new Uri("https://wiiubrew.org/wiki/Title_database"),
            Padding = new Thickness(0),
        };

        var dialog = NewDialog("Title version",
            Stack(Text($"{item.Name} ({item.Title.RegionText})"), latest, specific, number, link), "Cancel");
        dialog.PrimaryButtonText = "OK";
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (await Show(dialog) != ContentDialogResult.Primary) return;

        item.Version = specific.IsChecked == true && !double.IsNaN(number.Value) ? (int)number.Value : QueueItem.Latest;
        Store.SaveQueue(_queue);
        if (_config.GetSizeOnQueue) await FetchSize(item);
    }

    private async void AddById_Click(object sender, RoutedEventArgs e)
    {
        var box = new TextBox { Header = "Title ID (16 hex characters)", MaxLength = 16 };
        var dialog = NewDialog("Add by Title ID", Stack(box), "Cancel");
        dialog.PrimaryButtonText = "Add";
        dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.IsPrimaryButtonEnabled = false;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled =
            box.Text.Trim().Length == 16 && box.Text.Trim().All(char.IsAsciiHexDigit);
        if (await Show(dialog) == ContentDialogResult.Primary && !_running)
            AddToQueue([Lookup(box.Text.Trim().ToLowerInvariant())]);
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        ToggleSwitch Switch(string header, bool on) => new() { Header = header, IsOn = on, OnContent = "On", OffContent = "Off" };

        Grid PathRow(TextBox box)
        {
            var browse = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
            browse.Click += async (_, _) =>
            {
                if (await PickFolder() is { } picked) box.Text = picked;
            };
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(browse, 1);
            grid.Children.Add(box);
            grid.Children.Add(browse);
            return grid;
        }

        var download = new TextBox { Header = "Download folder", Text = _config.LastSelectedPath };
        var decrypted = new TextBox
        {
            Header = "Decrypted output folder",
            PlaceholderText = "Same as the download folder",
            Text = _config.DecryptOutputPath,
        };
        var remember = Switch("Always download to this folder without asking", _config.RememberLastPath);
        var continueOnError = Switch("Continue the queue when a download fails", _config.ContinueOnError);
        var related = Switch("Suggest related games, updates and DLC", _config.SuggestRelatedContent);
        var sizes = Switch("Fetch game size when adding to queue", _config.GetSizeOnQueue);
        var dark = Switch("Dark mode", _config.DarkMode);

        var content = Stack(PathRow(download), PathRow(decrypted), remember, continueOnError, related, sizes, dark);
        content.MinWidth = 440;
        var dialog = NewDialog("Settings", new ScrollViewer { Content = content, Padding = new Thickness(0, 0, 12, 0) }, "Cancel");
        dialog.PrimaryButtonText = "Save";
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (await Show(dialog) != ContentDialogResult.Primary) return;

        foreach (var path in new[] { download.Text, decrypted.Text })
            if (path.Length > 0 && !Directory.Exists(path))
            {
                await Alert("Settings not saved", $"This folder does not exist: {path}");
                return;
            }

        _config.LastSelectedPath = download.Text;
        _config.DecryptOutputPath = decrypted.Text;
        _config.RememberLastPath = remember.IsOn;
        _config.ContinueOnError = continueOnError.IsOn;
        _config.SuggestRelatedContent = related.IsOn;
        _config.GetSizeOnQueue = sizes.IsOn;
        _config.DarkMode = dark.IsOn;
        Store.SaveConfig(_config);
        ApplyTheme();
    }

    private async void About_Click(object sender, RoutedEventArgs e)
    {
        HyperlinkButton Link(string text, string url) => new() { Content = text, NavigateUri = new Uri(url), Padding = new Thickness(0) };

        await Show(NewDialog("About WiiUDownloader", Stack(
            Text("Version 3.2, WinUI 3 fork"),
            Text("Original app copyright 2022-2026 Xpl0itU. Licensed under the GNU GPL v3.", secondary: true),
            Link("Original project", "https://github.com/Xpl0itU/WiiUDownloader"),
            Link("This fork", "https://github.com/LuisFellp/wiiudownloadernativedebloated"),
            Link("Usage guide", "https://xpl0itu.github.io/WiiUDownloaderDocs/docs/"))));
    }
}
