using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Crop(double Left, double Top, double Right, double Bottom);
    private sealed record Tile(string Label, string Kind, string? Connected, Crop? Crop, string? Text,
        bool Utc, bool Twelve, long Seconds, long Remaining, long? Deadline, Crop Place, bool Remember,
        bool ShowSeconds, bool Date, int Size, string? Tone, string? Metric, bool Capacity);
    private sealed record Diagram(bool Grid, Crop[] Rects);
    private sealed record Dashboard(int Engine, long Revision, string[] Layouts, Diagram[] Diagrams, int Active, int? Columns, Tile[] Tiles, bool Running, bool Snap);
    private sealed record Source(int Index, string App, string Title);
    private sealed record FeedView(Image Image, TextBlock Status);
    private static readonly JsonSerializerOptions MosaicJson = new() { PropertyNameCaseInsensitive = true };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly StackPanel dashboard = Stack();
    private readonly ScrollViewer boardViewport = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel editor = Stack();
    private readonly ScrollViewer studioViewport = new();
    private readonly Border studioFooter = new();
    private readonly StackPanel layouts = Stack();
    private readonly Dictionary<int, FeedView> feeds = [];
    private readonly List<Action> clocks = [];
    private readonly List<Action<JsonElement>> meters = [];
    private readonly Button playback = new();
    private readonly Grid curtain = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly List<KeyboardAccelerator> suspendedKeys = [];
    private Dashboard? book;
    private Button? reveal;
    private ContentDialog? mosaicDialog;
    private bool hidden, hiding, viewing, polling, saving, dirty;
    private int? editTile;
    private string newKind = "Window";
    private TextBox? windowQuery;
    private long sequence = -1, lastTick;
    private Action? clearCrop;
    private Func<Task>? stopCrop;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static StackPanel Stack(params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var item in children) stack.Children.Add(item);
        return stack;
    }

    private static StackPanel Lines(params UIElement[] children)
    {
        var line = Stack(children);
        line.Spacing = 4;
        return line;
    }

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Hint(string text)
    {
        var hint = Caption(text);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        return hint;
    }

    private static TextBlock Readout(StackPanel parent)
    {
        var value = new TextBlock { FontSize = 23, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        parent.Children.Add(new Viewbox { Child = value, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, MaxHeight = 38 });
        return value;
    }

    private static Dashboard Parse(JsonElement element) =>
        element.Deserialize<Dashboard>(MosaicJson) ?? throw new InvalidOperationException("Reopen the dashboard.");

    private void BuildPages()
    {
        CanClosePreviewAsync = async () => !saving && (!dirty || await AskMosaic("Discard tile edits?", "Your saved dashboard won't change.", "Discard"));
        timer.Tick += async (_, _) => await GuardAsync(Tick);
        playback.Click += async (_, _) => await GuardAsync(Toggle);
        reveal = ActionButton("Reveal Mosaic · Ctrl+H", Privacy, true);
        reveal.HorizontalAlignment = HorizontalAlignment.Center;
        var message = Stack(Heading("Mosaic hidden"), Hint("Running countdowns continue. Reveal does not restart capture."), reveal);
        message.Padding = new(20);
        message.RequestedTheme = ElementTheme.Dark;
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.VerticalAlignment = VerticalAlignment.Center;
        curtain.Children.Add(message);
        Grid.SetRow(curtain, 1);
        Root.Children.Add(curtain);
        Root.PreviewKeyDown += CurtainShortcut;
        worksets.PreviewKeyDown += CurtainShortcut;
        worksets.Opened += async (_, _) =>
        {
            if (hidden) { worksets.Hide(); return; }
            mosaicDialog = worksets;
            await GuardAsync(Pause);
        };
        worksets.Closed += async (_, _) =>
        {
            mosaicDialog = null;
            if (hostIndex == 0 && worksets.Destination == null && !hidden) await GuardAsync(OpenDashboard);
        };
        BoardShortcuts();
        Button Hide()
        {
            var hide = ActionButton("Hide", Privacy);
            ToolTipService.SetToolTip(hide, "Hide Mosaic and stop capture (Ctrl+H)");
            return hide;
        }
        dashboard.Spacing = 8;
        dashboard.Children.Add(Caption("Opening saved layouts…"));
        dashboard.Children.Add(ActionButton("Retry opening layouts", OpenDashboard));
        var board = new Grid { RowSpacing = 8, Children = { dashboard, boardViewport } };
        board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        board.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(boardViewport, 1);
        AutomationProperties.SetName(boardViewport, "Dashboard tiles");
        boardViewport.SizeChanged += (_, args) =>
        {
            if (boardViewport.Content is Canvas canvas) canvas.Height = Math.Max(canvas.MinHeight, args.NewSize.Height);
        };
        AddPage("Dashboard", "\uE80A", board, OpenDashboard,
            RustyUi.Toolbar(Hide(), playback, ActionButton("+ Window", () => BeginEdit(null), true),
                ActionButton("+ Widget", () => BeginEdit(null, "Clock"))));
        studioViewport.Content = editor;
        var studio = new Grid { RowSpacing = 10, Children = { studioViewport, studioFooter } };
        studio.RowDefinitions.Add(new RowDefinition());
        studio.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(studioFooter, 1);
        AddPage("Tile studio", "\uE70F", studio, Studio, Hide());
        AddPage("Layouts", "\uE8A9", new ScrollViewer { Content = layouts }, Layouts, Hide());
    }

    private async void CurtainShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key != VirtualKey.H ||
            !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) await GuardAsync(Privacy);
    }

    private async Task<bool> ShowMosaicDialog(ContentDialog dialog)
    {
        if (hostDialog || hostClosing || (hidden && !hostCheckingClose)) return false;
        hostDialog = true;
        mosaicDialog = dialog;
        dialog.PreviewKeyDown += CurtainShortcut;
        try
        {
            dialog.XamlRoot = Root.XamlRoot;
            dialog.RequestedTheme = Root.RequestedTheme;
            return await dialog.ShowAsync() == ContentDialogResult.Primary && (!hidden || hostCheckingClose);
        }
        finally
        {
            dialog.PreviewKeyDown -= CurtainShortcut;
            mosaicDialog = null;
            hostDialog = false;
        }
    }

    private Task<bool> AskMosaic(string title, string body, string accept) => ShowMosaicDialog(new ContentDialog
    {
        Title = title, PrimaryButtonText = accept, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        Content = new ScrollViewer { Content = Wrap(body), MaxHeight = Math.Max(170, Root.ActualHeight * .5) }
    });

    private async Task Privacy()
    {
        if (hiding || hidden && hostDialog) return;
        if (!hidden)
        {
            hidden = true;
            hiding = true;
            curtain.Visibility = Visibility.Visible;
            Navigation.Visibility = Visibility.Collapsed;
            foreach (var shortcut in Root.KeyboardAccelerators.Where(a => a.IsEnabled))
            {
                suspendedKeys.Add(shortcut);
                shortcut.IsEnabled = false;
            }
            try
            {
                mosaicDialog?.Hide();
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                    if (popup.Child is not ContentDialog) popup.IsOpen = false;
            }
            finally
            {
                try { await Pause(); }
                finally
                {
                    hiding = false;
                    reveal?.Focus(FocusState.Programmatic);
                }
            }
        }
        else
        {
            hidden = false;
            foreach (var shortcut in suspendedKeys) shortcut.IsEnabled = true;
            suspendedKeys.Clear();
            Navigation.Visibility = Visibility.Visible;
            curtain.Visibility = Visibility.Collapsed;
            if (hostIndex == 0 || (hostIndex == 1 ? editor : layouts).Children.Count == 0)
                GoTo(hostIndex);
        }
    }

    private async Task Pause()
    {
        clearCrop?.Invoke();
        viewing = false;
        timer.Stop();
        foreach (var f in feeds.Values) f.Image.Source = null;
        feeds.Clear();
        if (book != null) book = Parse(await CallAsync(new { op = "pause" }));
    }

    private async Task OpenDashboard()
    {
        if (hidden) return;
        clearCrop?.Invoke();
        book = Parse(await CallAsync(new { op = "load", host = Environment.ProcessId }));
        if (hidden || hostIndex != 0 || mosaicDialog == worksets) return;
        viewing = true;
        Draw(book);
        timer.Start();
    }

    private async Task Toggle()
    {
        if (book == null || hidden) return;
        var data = book;
        if (!data.Running)
        {
            string[] windows = data.Tiles.Where(t => t.Connected != null).Select(t => t.Connected ?? "").Distinct().ToArray();
            if (!await AskMosaic("Start these window feeds?", string.Join("\n", windows) +
                "\n\nOnly these selected windows will be captured locally. Unavailable windows are skipped. Content may change as you switch documents or tabs. No images are saved.", "Start feeds")) return;
        }
        var response = await CallAsync(new { op = data.Running ? "pause" : "start", revision = data.Revision });
        if (hidden || !viewing) { await Pause(); return; }
        Draw(Parse(response));
    }

    private async Task Commit(object request, bool returnToBoard = true, int? select = null)
    {
        if (saving || hidden) throw new InvalidOperationException("Finish the current change before editing a tile.");
        saving = true;
        try
        {
            int? previous = book?.Active;
            book = Parse(await CallAsync(request));
            if (select != null) selectedTile = select.Value;
            else if (book.Active != previous) selectedTile = 0;
            if (hidden) return;
            if (returnToBoard)
            {
                if (viewing) Draw(book);
                else GoTo(0);
            }
            else await Layouts();
        }
        finally { saving = false; }
    }

    private void Draw(Dashboard data)
    {
        book = data;
        sequence = -1;
        clocks.Clear();
        feeds.Clear();
        meters.Clear();
        dashboard.Children.Clear();
        boardViewport.Content = null;
        playback.Content = data.Running ? "Pause feeds" : "Start feeds…";
        playback.Visibility = ShowIf(data.Tiles.Any(t => t.Connected != null));
        var columns = new ComboBox { Width = 135 };
        AutomationProperties.SetName(columns, "Grid columns");
        foreach (var name in new[] { "Auto grid", "1 column", "2 columns", "3 columns", "4 columns", "Freeform" }) columns.Items.Add(name);
        columns.SelectedIndex = data.Columns ?? 5;
        columns.SelectionChanged += async (_, _) =>
            await GuardAsync(() => BoardCommit(new { op = "grid", revision = data.Revision, columns = columns.SelectedIndex == 5 ? (int?)null : columns.SelectedIndex }));
        var snap = new CheckBox { Content = "Snap 5%", IsChecked = data.Snap };
        ToolTipService.SetToolTip(snap, "Snap tile movement and resizing to 5% steps");
        snap.Click += async (_, _) => await GuardAsync(() => BoardCommit(new { op = "snap", snap = snap.IsChecked, revision = data.Revision }));
        var layout = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(layout, "Active dashboard");
        foreach (var name in data.Layouts) layout.Items.Add(name);
        layout.SelectedIndex = data.Active;
        layout.SelectionChanged += async (_, _) => await GuardAsync(() => BoardCommit(new { op = "open", index = layout.SelectedIndex, revision = data.Revision }));
        dashboard.Children.Add(Row(new FontIcon { Glyph = "\uE8A9", FontSize = 16 }, layout, RustyUi.Toolbar(snap, columns)));
        if (data.Tiles.Length == 0)
        {
            var empty = RustyUi.Empty("\uE8A6", "This layout has no tiles",
                "Add a window region or a widget. Window feeds start only after you review the sources and choose Start feeds.");
            boardViewport.Content = Stack(empty, RustyUi.Toolbar(
                ActionButton("Choose a window…", () => BeginEdit(null), true),
                ActionButton("Clock", () => BeginEdit(null, "Clock")),
                ActionButton("Countdown", () => BeginEdit(null, "Countdown")),
                ActionButton("System meters", () => BeginEdit(null, "System")),
                ActionButton("Note", () => BeginEdit(null, "Note"))));
            return;
        }
        DrawCanvas(data);
        foreach (var update in clocks) update();
    }

    private Border CreateTile(Dashboard data, int index, Canvas canvas, Action select)
    {
        var tile = data.Tiles[index];
        var menu = new MenuFlyout();
        void Command(string name, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += async (_, _) => await GuardAsync(action);
            menu.Items.Add(item);
        }
        Task Change(string op) => ChangeTile(data, index, op);
        Command(tile.Kind == "Window" ? "Edit crop or reconnect" : "Edit", () => BeginEdit(index));
        if (index > 0) Command("Move earlier", () => Change("earlier"));
        if (index < data.Tiles.Length - 1) Command("Move later", () => Change("later"));
        if (index > 0) Command("Send to back", () => Change("back"));
        if (index < data.Tiles.Length - 1) Command("Bring to front", () => Change("front"));
        if (data.Tiles.Length < 12) Command("Duplicate", () => Change("duplicate"));
        Command("Remove…", async () =>
        {
            if (await AskMosaic("Remove tile?", $"Remove {tile.Label} from this dashboard?", "Remove")) await Change("remove");
        });
        var options = IconButton("\uE712", $"Options for {tile.Label}");
        options.Click += (_, _) => menu.ShowAt(options);
        options.Width = options.Height = 28;
        var glyph = new FontIcon { Glyph = tile.Kind switch
        {
            "Clock" => "\uE823", "Countdown" => "\uE916", "Note" => "\uE70B", "System" => "\uE9D9", _ => "\uE8A6"
        }, FontSize = 14 };
        var title = RustyUi.Cell(tile.Label);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var header = Row(glyph, title, options);
        header.ColumnSpacing = 6;
        header.SizeChanged += (_, args) => glyph.Visibility = ShowIf(args.NewSize.Width >= 116);
        header.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var body = Stack();
        body.Spacing = 5;
        var cell = new Grid();
        cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cell.RowDefinitions.Add(new RowDefinition());
        cell.Children.Add(header);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        cell.Children.Add(scroll);
        switch (tile.Kind)
        {
            case "Window":
                var photo = new Image { Stretch = Stretch.Uniform };
                scroll.SizeChanged += (_, _) => photo.Height = Math.Max(1, scroll.ActualHeight - 30);
                var status = RustyUi.Cell(tile.Connected == null ? "Disconnected" : data.Running ? "Connecting…" : "Feeds paused", muted: true);
                body.Children.Add(status);
                if (tile.Connected == null)
                    body.Children.Add(ActionButton("Reconnect…", () => BeginEdit(index)));
                else
                {
                    async Task Switch()
                    {
                        if (hidden || !viewing || !ReferenceEquals(data, book)) return;
                        AllowSetForegroundWindow(data.Engine);
                        await CallAsync(new { op = "activate", revision = data.Revision, index });
                    }
                    Command("Switch to window", Switch);
                    photo.DoubleTapped += async (_, _) => await GuardAsync(Switch);
                    ToolTipService.SetToolTip(photo, $"{tile.Connected}\nDouble-click to switch");
                    feeds[index] = new(photo, status);
                    body.Children.Add(photo);
                }
                break;
            case "Note":
                body.Children.Add(FormattedNote(tile.Text ?? "", tile.Size, tile.Tone));
                break;
            case "System":
                AddMeter(body, tile);
                break;
            case "Clock":
                var clock = Readout(body);
                var date = RustyUi.Cell("", muted: true);
                body.Children.Add(date);
                clocks.Add(() =>
                {
                    DateTime now = tile.Utc ? DateTime.UtcNow : DateTime.Now;
                    clock.Text = now.ToString((tile.Twelve ? "h:mm" : "HH:mm") + (tile.ShowSeconds ? ":ss" : "") + (tile.Twelve ? " tt" : ""));
                    date.Text = (tile.Date ? $"{now:ddd, MMM d} · " : "") + (tile.Utc ? "UTC" : "Local");
                });
                break;
            case "Countdown":
                var value = Readout(body);
                var toggle = ActionButton("Start", () => Change("toggle"), true);
                body.Children.Add(RustyUi.Toolbar(toggle, ActionButton("Reset", () => Change("reset"))));
                clocks.Add(() =>
                {
                    long ms = tile.Deadline is long end ? Math.Clamp(end - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 0, tile.Seconds * 1000) : tile.Remaining;
                    value.Text = ms == 0 ? "Time’s up" : TimeSpan.FromSeconds(Math.Ceiling(ms / 1000d)).ToString(@"hh\:mm\:ss");
                    toggle.Content = ms == 0 ? "Again" : tile.Deadline != null ? "Pause" : ms < tile.Seconds * 1000 ? "Resume" : "Start";
                });
                break;
        }
        var card = Card(cell);
        card.Padding = new(8, 4, 8, 8);
        card.ContextFlyout = menu;
        card.Tapped += (_, _) => select();
        card.RightTapped += (_, _) => select();
        if (tile.Kind != "Window") card.DoubleTapped += async (_, _) => await GuardAsync(() => BeginEdit(index));
        EnableDragging(data, canvas, card, cell, header, index, select);
        return card;
    }

    private async Task Tick()
    {
        if (!viewing || polling || hidden || book == null) return;
        polling = true;
        var view = book;
        try
        {
            foreach (var update in clocks) update();
            if (meters.Count > 0 && Environment.TickCount64 - lastTick >= 1000)
            {
                lastTick = Environment.TickCount64;
                var sample = await CallAsync(new { op = "metrics" });
                if (hidden || !viewing || !ReferenceEquals(view, book)) return;
                foreach (var update in meters) update(sample);
            }
            if (!view.Running) return;
            var result = await CallAsync(new { op = "frames", revision = view.Revision, sequence });
            if (hidden || !viewing || !ReferenceEquals(view, book) || result.ValueKind == JsonValueKind.Null) return;
            sequence = result.GetProperty("sequence").GetInt64();
            foreach (var row in result.GetProperty("frames").EnumerateArray())
            {
                if (!feeds.TryGetValue(row.GetProperty("index").GetInt32(), out var target)) continue;
                target.Status.Text = row.GetProperty("status").ToString();
                var raw = row.GetProperty("image");
                if (raw.ValueKind == JsonValueKind.Null) { target.Image.Source = null; continue; }
                DrawFrame(target.Image, raw);
            }
        }
        catch
        {
            await Pause();
            throw;
        }
        finally { polling = false; }
    }

    private static WriteableBitmap DrawFrame(Image image, JsonElement raw)
    {
        int w = raw.GetProperty("width").GetInt32(), h = raw.GetProperty("height").GetInt32();
        if (image.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != w || bitmap.PixelHeight != h)
            image.Source = bitmap = new WriteableBitmap(w, h);
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(raw.GetProperty("bgra").GetBytesFromBase64());
        bitmap.Invalidate();
        return bitmap;
    }

    private async Task BeginEdit(int? index, string kind = "Window")
    {
        if (saving || hidden) return;
        if (index == null && book?.Tiles.Length >= 12) { Notify("Remove a tile to add another."); return; }
        if (dirty && !await AskMosaic("Discard tile edits?", "Start editing a different tile?", "Discard")) return;
        dirty = false;
        editTile = index;
        newKind = kind;
        GoTo(1);
    }

    private async Task Studio()
    {
        if (hidden) return;
        if (dirty && editor.Children.Count > 0) { await Pause(); return; }
        await Pause();
        var data = book ??= Parse(await CallAsync(new { op = "load", host = Environment.ProcessId }));
        if (hidden || hostIndex != 1) return;
        int? index = editTile;
        editTile = null;
        var tile = index is int i && i < data.Tiles.Length ? data.Tiles[i] : null;
        static CheckBox Option(string text, bool value)
        {
            var box = new CheckBox { Content = Wrap(text), IsChecked = value, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(box, text);
            return box;
        }
        var kind = new ComboBox { Header = "Tile type", IsEnabled = tile == null, HorizontalAlignment = HorizontalAlignment.Stretch };
        string[] kinds = ["Window", "Clock", "Countdown", "System", "Note"];
        foreach (var type in kinds) kind.Items.Add(type);
        kind.SelectedIndex = Array.IndexOf(kinds, tile?.Kind ?? newKind);
        var label = new TextBox { Header = "Label", MaxLength = 80, Text = tile?.Label ?? newKind };
        var options = Stack();
        var note = new TextBox { Header = "Plain text · stored locally", AcceptsReturn = true, Text = tile?.Text ?? "",
            MaxLength = 2000, TextWrapping = TextWrapping.Wrap, MinHeight = 180, MaxHeight = 320 };
        var seconds = new NumberBox { Header = "Duration in seconds", Value = tile?.Kind == "Countdown" ? tile.Seconds : 300, Minimum = 1, Maximum = 86399, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var utc = Option("Use UTC instead of local time", tile?.Utc ?? false);
        var twelve = Option("12-hour clock", tile?.Twelve ?? false);
        var showSeconds = Option("Show seconds", tile?.ShowSeconds ?? true);
        var date = Option("Show date", tile?.Date ?? true);
        var capacity = Option("Include used and total physical memory", tile?.Capacity ?? false);
        var metric = Choice("System counters", tile?.Metric, "Both", "Cpu", "Memory");
        var tone = Choice("Text color", tile?.Tone, "Normal", "Accent", "Green", "Orange");
        var size = new NumberBox { Header = "Text size", Minimum = 12, Maximum = 40, Value = tile?.Kind == "Note" ? tile.Size : 18,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var noteEditor = EditNote(note, size, tone);
        var remember = Option("Remember this exact window between sessions", tile?.Remember ?? false);
        var crop = tile?.Crop ?? new Crop(0, 0, 1, 1);
        var edges = new[] { ("Left", crop.Left), ("Top", crop.Top), ("Right", crop.Right), ("Bottom", crop.Bottom) }
            .Select(edge => new NumberBox { Header = edge.Item1 + " %", Minimum = 0, Maximum = 100, Value = edge.Item2 * 100 }).ToArray();
        var edgeLine = RustyUi.Pair(RustyUi.Cells((edges[0], 1), (edges[1], 1)),
            RustyUi.Cells((edges[2], 1), (edges[3], 1)), 408);
        var sourceList = new ListView { MaxHeight = 280, SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetName(sourceList, "Available windows");
        var filter = new TextBox { PlaceholderText = "Search by app or title" };
        windowQuery = filter;
        AutomationProperties.SetName(filter, "Search windows");
        ToolTipService.SetToolTip(filter, "Search windows (Ctrl+F)");
        var sourceStatus = Hint("List windows to choose a source. Listing titles does not start capture.");
        Source[] sources = [];
        bool listed = false;
        long picker = 0;
        void Filter()
        {
            sourceList.Items.Clear();
            foreach (var s in sources.Where(s => $"{s.App} {s.Title}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                var item = new ListViewItem { Tag = s, Style = StyleFor("ResultItem"),
                    Content = Lines(RustyUi.Cell(s.Title), RustyUi.Cell(s.App, muted: true)) };
                AutomationProperties.SetName(item, $"{s.Title} · {s.App}");
                ToolTipService.SetToolTip(item, $"{s.Title}\n{s.App}");
                sourceList.Items.Add(item);
            }
            if (!listed) return;
            sourceStatus.Text = sources.Length == 0 ? "Restore a visible, unprotected app window, then refresh."
                : sourceList.Items.Count == 0 ? "No matches. Try another app or clear the search."
                : $"{sourceList.Items.Count} of {sources.Length} windows";
        }
        filter.TextChanged += (_, _) => Filter();
        var read = ActionButton("List / refresh windows", async () =>
        {
            if (stopCrop != null) await stopCrop();
            var result = await CallAsync(new { op = "sources", host = Environment.ProcessId });
            picker = result.GetProperty("picker").GetInt64();
            sources = result.GetProperty("entries").Deserialize<Source[]>(MosaicJson) ?? [];
            listed = true;
            Filter();
        });
        var preview = CropPreview(edges, data.Revision, async live =>
        {
            var chosen = (sourceList.SelectedItem as ListViewItem)?.Tag as Source;
            string title = chosen?.Title ?? tile?.Connected ?? throw new InvalidOperationException("Choose a window first.");
            string mode = live ? "a live view until stopped or you leave the editor" : "a single frame";
            if (!await AskMosaic("Preview this full window?", $"{title}\n\nMosaic will show {mode}, including areas outside the crop. No image will be saved. Don’t share this screen.",
                live ? "Start live preview" : "Preview frame")) return null;
            var reply = await CallAsync(new { op = "startCrop", index, revision = data.Revision, picker, source = chosen?.Index });
            return reply.GetProperty("id").GetInt64();
        });
        var sourcePanel = Card(Stack(Heading("Source window"),
            Hint(tile?.Connected == null ? "Choose one visible app window. Private and protected windows are excluded."
                : $"Current source: {tile.Connected}. Choose a different window to reconnect."),
            read, filter, Lines(sourceStatus, sourceList), Lines(remember,
                Hint("Optional: saves the title, app name and window/process identity locally. Reopening checks the exact window and never starts capture."))));
        var reset = ActionButton("Whole window", () =>
        {
            for (int j = 0; j < 4; j++) edges[j].Value = j < 2 ? 0 : 100;
            return Task.CompletedTask;
        });
        var cropPanel = Card(Stack(Heading("Crop region"), preview, edgeLine,
            Hint("Edges are percentages of the full source window, including its frame."), reset));
        var windowEditor = RustyUi.Pair(sourcePanel, cropPanel, 824, .8);
        var systemEditor = Card(Stack(RustyUi.Pair(metric, capacity, 580, .8),
            Hint("Sample CPU and physical memory once per second on the dashboard. No process list or history is saved.")));
        capacity.VerticalAlignment = VerticalAlignment.Bottom;
        var clockEditor = Card(RustyUi.Tiles(new[] { utc, twelve, showSeconds, date }, 235, 2));
        var countdownEditor = Card(Stack(seconds, Hint("Running countdowns continue across restarts. Completion is visual only.")));
        void Fields()
        {
            options.Children.Clear();
            options.Children.Add((string)kind.SelectedItem switch
            {
                "Note" => noteEditor,
                "System" => systemEditor,
                "Clock" => clockEditor,
                "Countdown" => countdownEditor,
                _ => windowEditor
            });
        }
        Fields();
        kind.SelectionChanged += async (_, _) =>
        {
            if (kinds.Contains(label.Text)) label.Text = (string)kind.SelectedItem;
            Fields();
            dirty = true;
            if (stopCrop != null) await GuardAsync(stopCrop);
        };
        note.TextChanged += (_, _) => dirty = true;
        label.TextChanged += (_, _) => dirty = true;
        sourceList.SelectionChanged += async (_, _) =>
        {
            dirty = true;
            if (stopCrop != null) await GuardAsync(stopCrop);
        };
        foreach (var box in new[] { utc, twelve, showSeconds, date, capacity, remember }) box.Click += (_, _) => dirty = true;
        foreach (var combo in new[] { metric, tone }) combo.SelectionChanged += (_, _) => dirty = true;
        foreach (var box in edges.Append(seconds).Append(size)) box.ValueChanged += (_, _) => dirty = true;
        editor.Children.Clear();
        editor.Children.Add(RustyUi.Pair(kind, label, 492, .54));
        editor.Children.Add(options);
        var apply = ActionButton(tile == null ? "Add tile" : "Apply edits", async () =>
        {
            if (edges.Any(n => !double.IsFinite(n.Value)) || !double.IsFinite(seconds.Value) || !double.IsFinite(size.Value)) throw new InvalidOperationException("Complete the numeric fields.");
            var chosen = (sourceList.SelectedItem as ListViewItem)?.Tag as Source;
            if (stopCrop != null) await stopCrop();
            await Commit(new
            {
                op = "saveTile", index, revision = data.Revision, label = label.Text, kind = (string)kind.SelectedItem,
                text = note.Text, utc = utc.IsChecked, twelve = twelve.IsChecked, seconds = (long)seconds.Value, picker,
                date = date.IsChecked, showSeconds = showSeconds.IsChecked, metric = metric.SelectedItem, capacity = capacity.IsChecked,
                size = (int)size.Value, tone = tone.SelectedItem, remember = remember.IsChecked,
                source = chosen?.Index, crop = new { left = edges[0].Value / 100, top = edges[1].Value / 100, right = edges[2].Value / 100, bottom = edges[3].Value / 100 }
            }, select: index ?? data.Tiles.Length);
            dirty = false;
        }, true);
        var cancel = ActionButton("Cancel", () => { dirty = false; GoTo(0); return Task.CompletedTask; });
        studioFooter.Child = RustyUi.Pair(RustyUi.Toolbar(apply, cancel),
            Hint("Labels, notes, timers and crops save locally. Saving does not start capture."), 572, .65);
        studioViewport.ChangeView(null, 0, null, true);
    }

    private async Task Layouts()
    {
        if (hidden) return;
        await Pause();
        var data = book ??= Parse(await CallAsync(new { op = "load", host = Environment.ProcessId }));
        if (hidden || hostIndex != 2) return;
        layouts.Children.Clear();
        async Task Change(string op, int? index = null)
        {
            string? name = null;
            if (op is "new" or "copyLayout" or "rename")
            {
                string original = index is int i ? data.Layouts[i] : "";
                var field = new TextBox
                {
                    Header = "Layout name", MaxLength = 48,
                    Text = op == "copyLayout" && original.Length <= 43 ? $"{original} copy" : original
                };
                var prompt = new ContentDialog
                {
                    Title = op switch { "new" => "New layout", "rename" => "Rename layout", _ => "Copy layout" },
                    Content = Stack(field, Hint("Choose a unique name, up to 48 characters.")),
                    PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
                };
                void Validate() => prompt.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(field.Text) &&
                    !data.Layouts.Where((_, j) => op != "rename" || j != index)
                        .Contains(field.Text.Trim(), StringComparer.OrdinalIgnoreCase);
                field.TextChanged += (_, _) => Validate();
                prompt.Opened += (_, _) => { field.Focus(FocusState.Programmatic); field.SelectAll(); };
                Validate();
                if (!await ShowMosaicDialog(prompt)) return;
                name = field.Text;
            }
            if (dirty && !await AskMosaic("Discard tile edits?", "Changing this layout will discard the unsaved tile.", "Discard")) return;
            await Commit(new { op, name, index, revision = data.Revision }, op is not ("deleteLayout" or "rename"));
            dirty = false;
        }
        var add = ActionButton("New layout", () => Change("new"), true);
        add.IsEnabled = data.Layouts.Length < 24;
        layouts.Children.Add(RustyUi.Toolbar(add, Hint($"{data.Layouts.Length} of 24 layouts  ·  Diagrams show tile placement, never captured images.")));
        var gallery = new List<FrameworkElement>();
        for (int i = 0; i < data.Layouts.Length; i++)
        {
            int id = i;
            var spec = data.Diagrams[i];
            var commands = RustyUi.Toolbar(ActionButton("Open", () => Change("open", id), id == data.Active));
            if (data.Layouts.Length < 24) commands.Children.Add(ActionButton("Copy", () => Change("copyLayout", id)));
            commands.Children.Add(ActionButton("Rename", () => Change("rename", id)));
            if (data.Layouts.Length > 1)
                commands.Children.Add(ActionButton("Delete…", async () =>
                {
                    if (await AskMosaic("Delete layout?", $"Remove {data.Layouts[id]} and all its saved tiles?", "Delete"))
                        await Change("deleteLayout", id);
                }));
            var canvas = new Canvas { Width = 104, Height = 66 };
            foreach (var rect in spec.Rects)
            {
                var mini = new Border
                {
                    Background = (Brush)Application.Current.Resources["PreviewAccent"], Opacity = .78,
                    Width = Math.Max(1, canvas.Width * (rect.Right - rect.Left) - 2),
                    Height = Math.Max(1, canvas.Height * (rect.Bottom - rect.Top) - 2),
                    CornerRadius = new(2)
                };
                Canvas.SetLeft(mini, canvas.Width * rect.Left + 1);
                Canvas.SetTop(mini, canvas.Height * rect.Top + 1);
                canvas.Children.Add(mini);
            }
            var picture = RustyUi.Inset(canvas);
            picture.Padding = new(5);
            var title = Heading(data.Layouts[id]);
            title.TextWrapping = TextWrapping.Wrap;
            title.TextTrimming = TextTrimming.None;
            var summary = Lines(title, Hint($"{spec.Rects.Length} tiles  ·  {(spec.Grid ? "Grid" : "Freeform")}"));
            if (id == data.Active) summary.Children.Add(RustyUi.Badge("Active"));
            foreach (Button command in commands.Children)
                AutomationProperties.SetName(command, $"{command.Content} · {data.Layouts[id]}");
            gallery.Add(Card(Stack(Row(picture, summary, new Grid()), commands)));
        }
        layouts.Children.Add(RustyUi.Tiles(gallery, 360, 3));
    }

    partial void OnPreviewClosed()
    {
        clearCrop?.Invoke();
        timer.Stop();
    }
}
