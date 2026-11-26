using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WiiUDownloader;

public sealed partial class MainWindow
{
    private sealed record TitleFileDto(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("size")] ulong Size,
        [property: JsonPropertyName("shared")] bool Shared);

    private sealed record FileListDto(
        [property: JsonPropertyName("handle")] int Handle,
        [property: JsonPropertyName("files")] List<TitleFileDto> Files);

    private Action<FileNode, bool>? _checkFile;

    private void FileCheck_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        if (box.Tag is FileNode node) _checkFile?.Invoke(node, box.IsChecked == true);
    }

    private async Task ShowSpecificFiles(Title title)
    {
        if (_running) return;

        var search = new AutoSuggestBox { PlaceholderText = "Search files", QueryIcon = new SymbolIcon(Symbol.Find) };
        var status = Text("Loading file list…", secondary: true);
        var rows = new ObservableCollection<FileNode>();
        var list = new ListView
        {
            Height = 360,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            ItemsSource = rows,
            ItemTemplate = (DataTemplate)Root.Resources["FileRow"],
        };
        var expand = new Button { Content = "Expand all" };
        var collapse = new Button { Content = "Collapse all" };
        var all = new Button { Content = "Select all" };
        var none = new Button { Content = "Select none" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in new[] { expand, collapse, all, none }) buttons.Children.Add(button);

        var content = Stack(Text($"{title.Name}: only the contents holding the ticked files are fetched, " +
                                 "and the files are decrypted into the same folder tree."),
            search, buttons, status, list);
        content.MinWidth = 500;
        var dialog = NewDialog("Download specific files", content, "Cancel");
        dialog.PrimaryButtonText = "Download selected";
        dialog.IsPrimaryButtonEnabled = false;

        var roots = new List<FileNode>();
        var files = new List<FileNode>();

        void Rebuild()
        {
            var query = search.Text.Trim();
            rows.Clear();
            if (query.Length > 0)
            {
                // A flat list of matches; the cap keeps typing responsive on huge titles.
                foreach (var file in files.Where(f => f.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(2000))
                    rows.Add(file);
                return;
            }
            void Walk(IEnumerable<FileNode> nodes)
            {
                foreach (var node in nodes)
                {
                    rows.Add(node);
                    if (node.Expanded) Walk(node.Children);
                }
            }
            Walk(roots);
        }

        void Summarize()
        {
            var selected = files.Where(f => f.Checked == true).ToList();
            status.Text = $"{selected.Count} of {files.Count} files selected, " +
                          Format.Bytes(selected.Aggregate(0UL, (sum, f) => sum + f.Size));
            dialog.IsPrimaryButtonEnabled = selected.Count > 0;
        }

        static void SetDown(FileNode node, bool value)
        {
            node.Checked = value && !node.Shared;
            foreach (var child in node.Children) SetDown(child, value);
        }

        static void UpdateUp(FileNode? node)
        {
            for (; node is not null; node = node.Parent)
            {
                var states = node.Children.Where(c => !c.Shared).Select(c => c.Checked).Distinct().ToList();
                node.Checked = states.Count == 1 ? states[0] : states.Count == 0 ? false : null;
            }
        }

        void Check(FileNode node, bool value)
        {
            SetDown(node, value);
            UpdateUp(node.Parent);
        }

        void CheckMany(bool value)
        {
            var targets = search.Text.Trim().Length > 0 ? rows.ToList() : roots;
            foreach (var node in targets) Check(node, value);
            Summarize();
        }

        list.ItemClick += (_, e) =>
        {
            var node = (FileNode)e.ClickedItem;
            // Clicking a folder row expands it; its checkbox selects it.
            if (node.IsFolder && search.Text.Trim().Length == 0)
            {
                node.Expanded = !node.Expanded;
                Rebuild();
                return;
            }
            Check(node, node.Checked != true);
            Summarize();
        };
        _checkFile = (node, value) =>
        {
            Check(node, value);
            Summarize();
        };
        search.TextChanged += (_, _) => Rebuild();
        expand.Click += (_, _) => { SetExpanded(roots, true); Rebuild(); };
        collapse.Click += (_, _) => { SetExpanded(roots, false); Rebuild(); };
        all.Click += (_, _) => CheckMany(true);
        none.Click += (_, _) => CheckMany(false);

        var version = _queue.FirstOrDefault(q => q.Title.Tid == title.Tid)?.Version ?? QueueItem.Latest;
        var listing = _backend.Call<FileListDto>("listFiles", new { tid = title.Tid, version });
        var closed = false;

        async Task Load()
        {
            try
            {
                var result = await listing;
                if (closed) return;
                BuildTree(result.Files, roots, files);
                Rebuild();
                Summarize();
            }
            catch (Exception e)
            {
                status.Text = e.Message;
            }
        }
        _ = Load();

        var choice = await Show(dialog);
        closed = true;

        int handle;
        try
        {
            handle = (await listing).Handle;
        }
        catch (Exception)
        {
            return;
        }

        try
        {
            var paths = files.Where(f => f.Checked == true).Select(f => f.Path).ToList();
            if (choice != ContentDialogResult.Primary || paths.Count == 0) return;
            if (await PickFolder() is not { } folder || _running) return;

            var done = await Run(title.Name, () =>
                _backend.Call<RunResult>("downloadFiles", new { handle, paths, path = folder }));
            if (done is { Cancelled: false }) await ShowSuccess(paths.Count, folder, "");
        }
        finally
        {
            await _backend.Call("closeFiles", new { handle });
        }
    }

    private static void SetExpanded(IEnumerable<FileNode> nodes, bool value)
    {
        foreach (var node in nodes.Where(n => n.IsFolder))
        {
            node.Expanded = value;
            SetExpanded(node.Children, value);
        }
    }

    private static void BuildTree(List<TitleFileDto> entries, List<FileNode> roots, List<FileNode> files)
    {
        var folders = new Dictionary<string, FileNode>();
        foreach (var entry in entries.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            var parts = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            FileNode? parent = null;
            var path = "";
            for (var i = 0; i < parts.Length; i++)
            {
                path = i == 0 ? parts[0] : $"{path}/{parts[i]}";
                var leaf = i == parts.Length - 1;
                if (!leaf && folders.TryGetValue(path, out var existing))
                {
                    parent = existing;
                    parent.Size += entry.Shared ? 0 : entry.Size;
                    continue;
                }
                var node = new FileNode
                {
                    Path = leaf ? entry.Path : path,
                    Name = parts[i],
                    IsFolder = !leaf,
                    Shared = leaf && entry.Shared,
                    Depth = i,
                    Parent = parent,
                    Size = entry.Shared ? 0 : entry.Size,
                };
                (parent?.Children ?? roots).Add(node);
                if (leaf) files.Add(node);
                else folders[path] = node;
                parent = node;
            }
        }
    }
}
