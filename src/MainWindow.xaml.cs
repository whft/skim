using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Skim;

public partial class MainWindow : Window
{
    readonly Media media = new(AppContext.BaseDirectory);
    readonly List<Item> items = [];
    readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "skim", "folder.txt");
    string folder;
    CancellationTokenSource? running;
    bool closing;

    sealed class Item(Source source, TextBlock name, TextBlock status, Grid row)
    {
        public Source Source { get; set; } = source;
        public long VideoBytes { get; set; }
        public TextBlock Name { get; } = name;
        public TextBlock Status { get; } = status;
        public Grid Row { get; } = row;
        public string? Saved { get; set; }
        public bool Failed { get; set; }
        public TextBlock Number { get; } = new()
        {
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        public Button Remove { get; } = new()
        {
            Content = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,1 L11,11 M11,1 L1,11"),
                Stroke = new SolidColorBrush(Color.FromRgb(76, 94, 130)),
                StrokeThickness = 1.5
            },
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Right,
            ToolTip = "Remove from list"
        };
    }

    public MainWindow()
    {
        InitializeComponent();
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
        folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Skim");
        try
        {
            if (File.Exists(settings) && File.ReadAllText(settings).Trim() is string saved && Directory.Exists(saved))
                folder = Path.GetFullPath(saved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice.Text = e.Message; }
        ShowFolder();
        PreviewDragLeave += (_, _) => DropTarget.Visibility = Visibility.Collapsed;
        DataObject.AddPastingHandler(Links, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is string text && Source.FromText(text).Any())
            {
                e.CancelCommand();
                if (Links.SelectionLength == Links.Text.Length) Links.Clear();
                Add(Source.FromText(text));
            }
        });
    }

    void ShowFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;
        Destination.Text = folder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? folder[home.Length..] : folder;
        Location.ToolTip = "Change folder: " + folder;
    }

    void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Save files in", InitialDirectory = Directory.Exists(folder) ? folder : "" };
        if (dialog.ShowDialog(this) != true) return;
        folder = dialog.FolderName;
        ShowFolder();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(settings, folder);
        }
        catch (Exception ex) { Notice.Text = "Folder changed for this session only. " + ex.Message; }
    }

    void OpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    void PickFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Convert local files",
            Multiselect = true,
            Filter = "Media|*.mp4;*.webm;*.mkv;*.mov;*.mp3;*.wav;*.aac;*.m4a;*.flac;*.ogg;*.opus;*.avi;*.m4v;*.wmv|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true) Add(dialog.FileNames.Select(f => new Source(f, true)));
    }

    static bool Accepts(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(DataFormats.UnicodeText);

    void DragOverWindow(object sender, DragEventArgs e)
    {
        e.Effects = running == null && Accepts(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        DropTarget.Visibility = e.Effects == DragDropEffects.None ? Visibility.Collapsed : Visibility.Visible;
        e.Handled = true;
    }

    void Dropped(object sender, DragEventArgs e)
    {
        DropTarget.Visibility = Visibility.Collapsed;
        e.Handled = true;
        if (running != null) return;
        if (e.Data.GetData(DataFormats.UnicodeText) is string text && Source.FromText(text).Any()) Add(Source.FromText(text));
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            Add(files.Where(File.Exists).Select(f => new Source(f, true)));
        else Notice.Text = "Drop a web link or a media file.";
    }

    void Paste(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Links.Text)) { CommitInput(); return; }
        try { Add(Source.FromText(Clipboard.GetText())); }
        catch (Exception) { Notice.Text = "Clipboard is busy. Try again."; }
    }

    void InputChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Links.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        PasteButton.Content = !string.IsNullOrWhiteSpace(Links.Text) ? "Add" : "Paste";
        Notice.Text = "";
        Refresh();
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && running != null) { running.Cancel(); e.Handled = true; }
        if (running != null) return;
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !Links.IsKeyboardFocused)
        {
            Paste(this, e);
            e.Handled = true;
        }
        if (e.Key == Key.Enter && Links.IsKeyboardFocused)
        {
            Start(this, e);
            e.Handled = true;
        }
    }

    const double RowHeight = 44;

    void FitRows(object sender, SizeChangedEventArgs e)
    {
        Jobs.Height = Math.Floor(e.NewSize.Height / RowHeight) * RowHeight;
    }

    void Add(IEnumerable<Source> sources)
    {
        var first = items.Count;
        var added = false;
        var valid = false;
        foreach (var source in sources)
        {
            valid = true;
            if (items.Any(i => i.Source == source && i.Saved == null)) continue;
            var name = new TextBlock
            {
                Text = source.Label,
                ToolTip = source.Label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var status = new TextBlock
            {
                Text = "Waiting",
                FontSize = 13,
                Foreground = (Brush)Resources["Muted"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            var row = new Grid { Height = RowHeight };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            var item = new Item(source, name, status, row);
            item.Number.Foreground = (Brush)Resources["Muted"];
            item.Remove.Click += (_, _) =>
            {
                if (running != null) return;
                items.Remove(item);
                Rows.Children.Remove(row);
                Notice.Text = "";
                Refresh();
            };
            AutomationProperties.SetName(item.Remove, "Remove " + source.Label);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(status, 2);
            Grid.SetColumn(item.Remove, 3);
            row.Children.Add(item.Number);
            row.Children.Add(name);
            row.Children.Add(status);
            row.Children.Add(item.Remove);
            items.Add(item);
            Rows.Children.Add(row);
            added = true;
        }
        Notice.Text = added ? "" : valid ? "Already in the queue." : "Paste an http:// or https:// link.";
        Refresh();
        if (added) Jobs.ScrollToVerticalOffset(first);
    }

    bool CommitInput()
    {
        if (string.IsNullOrWhiteSpace(Links.Text)) return true;
        var sources = Source.FromText(Links.Text).ToList();
        if (sources.Count == 0) { Notice.Text = "Enter a valid web link."; return false; }
        Links.Clear();
        Add(sources);
        return true;
    }

    string Format => (string)Formats.Children.OfType<RadioButton>().First(b => b.IsChecked == true).Content;

    static int Selected(ComboBox picker) => int.Parse((string)((ComboBoxItem)picker.SelectedItem).Tag);

    VideoOptions Options => Format is "MP4" or "MKV" ? new(Selected(Quality), Selected(Limit)) : default;

    IEnumerable<Item> OversizeVideos()
    {
        var bytes = Options.LimitBytes;
        return items.Where(i => i.Saved != null && bytes > 0 && i.VideoBytes >= bytes);
    }

    void FormatChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Refresh();
    }

    void LimitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) Refresh();
    }

    void Refresh()
    {
        var busy = running != null;
        bool video = Format is "MP4" or "MKV";
        VideoSettings.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        AudioHint.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
        VideoSettings.IsEnabled = !busy;
        var empty = items.Count == 0;
        var pending = items.Where(i => i.Saved == null).ToList();
        AddMore.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Welcome.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Queue.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        LinkBar.IsEnabled = Formats.IsEnabled = Location.IsEnabled = ClearButton.IsEnabled = !busy;
        InputRow.Height = new GridLength(empty ? 111 : 98);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            item.Remove.IsEnabled = !busy;
            item.Number.Text = (index + 1).ToString();
        }
        var errors = pending.Count(i => i.Failed);
        QueueTitle.Text = busy ? $"Saving   {items.Count - pending.Count} / {items.Count}" :
            pending.Count == 0 ? "Saved" :
            errors > 0 ? $"{pending.Count} remaining  ·  {errors} failed" : $"{pending.Count} in queue";
        var done = !empty && pending.Count == 0 && string.IsNullOrWhiteSpace(Links.Text);
        Arrow.Visibility = busy || done ? Visibility.Collapsed : Visibility.Visible;
        ActionText.Text = busy ? "Cancel" :
            done && OversizeVideos().Any() ? "Compress copies" : done ? "Start over" :
            errors > 0 && errors == pending.Count && string.IsNullOrWhiteSpace(Links.Text) ? "Retry failed" :
            pending.Count > 0 && pending.All(i => i.Source.Local) && string.IsNullOrWhiteSpace(Links.Text)
                ? (Options.LimitMB > 0 ? "Compress" : "Convert")
                : "Download";
    }

    async void Start(object sender, RoutedEventArgs e)
    {
        if (running != null) { running.Cancel(); return; }
        if (!CommitInput()) return;
        if (items.Count == 0) { Notice.Text = "Paste a link or choose Add files."; Links.Focus(); return; }
        if (items.All(i => i.Saved != null))
        {
            var copies = OversizeVideos().ToList();
            if (copies.Count == 0) { Clear(sender, e); return; }
            foreach (var item in copies)
            {
                item.Source = new Source(item.Saved!, true);
                item.Saved = null;
                item.Status.Text = "Waiting";
                item.Status.Foreground = (Brush)Resources["Muted"];
            }
        }
        var format = Format;
        var options = Options;
        running = new CancellationTokenSource();
        Notice.Text = "";
        Refresh();
        try
        {
            foreach (var item in items.Where(i => i.Saved == null))
            {
                if (running.IsCancellationRequested) break;
                item.Failed = false;
                item.Row.BringIntoView();
                item.Status.ToolTip = null;
                item.Status.Foreground = (Brush)Resources["Muted"];
                try
                {
                    var saved = await media.Save(item.Source, format, folder, s => item.Status.Text = s, running.Token, options);
                    var size = new FileInfo(saved).Length;
                    item.Saved = saved;
                    item.VideoBytes = format is "MP4" or "MKV" ? size : 0;
                    item.Name.Text = Path.GetFileName(saved);
                    item.Name.ToolTip = item.Saved;
                    var sizeText = size < 1_000_000 ? $"{Math.Ceiling(size / 1000d)} KB" : $"{size / 1_000_000d:0.##} MB";
                    item.Status.Text = $"Saved  ·  {format}  ·  {sizeText}";
                    item.Status.ToolTip = item.Saved;
                    item.Status.Foreground = Brushes.DarkGreen;
                }
                catch (OperationCanceledException) { item.Status.Text = "Cancelled"; break; }
                catch (Exception ex)
                {
                    item.Failed = true;
                    item.Status.Text = ex.Message;
                    item.Status.ToolTip = ex.Message;
                    item.Status.Foreground = Brushes.Firebrick;
                }
                Refresh();
            }
        }
        finally
        {
            running.Dispose();
            running = null;
            Refresh();
            if (closing) Close();
        }
    }

    void Clear(object sender, RoutedEventArgs e)
    {
        items.Clear();
        Rows.Children.Clear();
        Links.Clear();
        Notice.Text = "";
        Refresh();
        Links.Focus();
    }

    void ClosingWindow(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (running == null) return;
        e.Cancel = closing = true;
        running.Cancel();
    }

    void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Maximize(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Exit(object sender, RoutedEventArgs e) => Close();
}
