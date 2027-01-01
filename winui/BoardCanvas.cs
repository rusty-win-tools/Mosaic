using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private int selectedTile;

    private async Task BoardCommit(object request, int? select = null)
    {
        if (hidden || !viewing || saving) return;
        if (dirty && !await AskMosaic("Discard tile edits?", "This change replaces your unsaved tile draft.", "Discard"))
        {
            if (book != null) Draw(book);
            return;
        }
        await Commit(request, select: select);
        dirty = false;
    }

    private Task ChangeTile(Dashboard data, int index, string op)
    {
        int next = op switch
        {
            "duplicate" or "later" => index + 1,
            "earlier" => index - 1,
            "front" => data.Tiles.Length - 1,
            "back" => 0,
            _ => index
        };
        return BoardCommit(new { op, index, revision = data.Revision }, next);
    }

    private async Task RemoveSelected(Dashboard data)
    {
        int index = selectedTile;
        if (await AskMosaic("Remove tile?", $"Remove {data.Tiles[index].Label} from this dashboard?", "Remove"))
            await ChangeTile(data, index, "remove");
    }

    private void BoardShortcuts()
    {
        AddAccelerator(VirtualKey.N, VirtualKeyModifiers.Control, async () => await GuardAsync(() => BeginEdit(null)));
        AddAccelerator(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            async () => await GuardAsync(() => BeginEdit(null, "Clock")));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (hostIndex == 1 && !hidden) windowQuery?.Focus(FocusState.Programmatic);
        });
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, async () =>
        {
            if (hostIndex != 1 || hidden || saving) return;
            await GuardAsync(async () =>
            {
                if (dirty && !await AskMosaic("Discard tile edits?", "Your saved dashboard won't change.", "Discard")) return;
                dirty = false;
                GoTo(0);
            });
        });
        AddAccelerator(VirtualKey.G, VirtualKeyModifiers.Control, async () =>
        {
            if (book is { } data && viewing)
                await GuardAsync(() => BoardCommit(new { op = "grid", columns = 0, revision = data.Revision }));
        });
        AddAccelerator(VirtualKey.D, VirtualKeyModifiers.Control, async () =>
        {
            if (book is { Tiles.Length: > 0 and < 12 } data && viewing)
                await GuardAsync(() => ChangeTile(data, selectedTile, "duplicate"));
        });
        Root.KeyDown += async (_, e) =>
        {
            if (hidden || saving || hostDialog || !viewing || hostIndex != 0 || book is not { Tiles.Length: > 0 } data ||
                e.OriginalSource is TextBox or ComboBox or NumberBox or ToggleSwitch) return;
            bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
            if (Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;
            if (e.Key is VirtualKey.Enter or VirtualKey.Delete)
            {
                if (e.OriginalSource is Button) return;
                e.Handled = true;
                await GuardAsync(() => e.Key == VirtualKey.Enter ? BeginEdit(selectedTile) : RemoveSelected(data));
                return;
            }
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return;
            e.Handled = true;
            double step = data.Snap ? .05 : .01;
            double dx = e.Key == VirtualKey.Left ? -step : e.Key == VirtualKey.Right ? step : 0;
            double dy = e.Key == VirtualKey.Up ? -step : e.Key == VirtualKey.Down ? step : 0;
            bool resize = Down(VirtualKey.Shift);
            await GuardAsync(() => MoveTile(data, selectedTile, dx, dy, resize));
        };
    }

    private Task MoveTile(Dashboard data, int index, double dx, double dy, bool resize) =>
        BoardCommit(new { op = "drag", index, revision = data.Revision, resize, delta = new[] { dx, dy } }, index);

    private void DrawCanvas(Dashboard data)
    {
        int columns = data.Columns is > 0 ? data.Columns.Value : (int)Math.Ceiling(Math.Sqrt(data.Tiles.Length));
        int rows = (int)Math.Ceiling((double)data.Tiles.Length / columns);
        var canvas = new Canvas { MinHeight = data.Columns == null ? 460 : rows * 178 };
        canvas.Height = Math.Max(canvas.MinHeight, boardViewport.ActualHeight);
        var tiles = new List<Border>();
        selectedTile = Math.Clamp(selectedTile, 0, data.Tiles.Length - 1);
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, "Select a tile, including covered tiles");
        for (int i = 0; i < data.Tiles.Length; i++) picker.Items.Add($"{i + 1} · {data.Tiles[i].Label}");
        picker.SelectedIndex = selectedTile;
        var commands = RustyUi.Toolbar();
        void Highlight()
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                tiles[i].BorderThickness = new(i == selectedTile ? 2 : 1);
                if (i == selectedTile) tiles[i].BorderBrush = (Brush)Application.Current.Resources["PreviewAccent"];
                else tiles[i].ClearValue(Border.BorderBrushProperty);
                AutomationProperties.SetItemStatus(tiles[i], i == selectedTile ? "Selected" : "");
            }
        }
        void Select(int index)
        {
            if (index < 0) return;
            selectedTile = index;
            if (picker.SelectedIndex != index) { picker.SelectedIndex = index; return; }
            Highlight();
            commands.Children.Clear();
            var tile = data.Tiles[index];
            void Tool(string glyph, string name, Func<Task> action)
            {
                var button = IconButton(glyph, name);
                button.Click += async (_, _) => await GuardAsync(action);
                commands.Children.Add(button);
            }
            commands.Children.Add(ActionButton(tile.Kind == "Window" ? "Crop / reconnect" : "Edit", () => BeginEdit(index)));
            if (tile.Kind == "Countdown")
            {
                commands.Children.Add(ActionButton("Start / pause", () => ChangeTile(data, index, "toggle")));
                commands.Children.Add(ActionButton("Reset", () => ChangeTile(data, index, "reset")));
            }
            if (data.Tiles.Length < 12) Tool("\uE8C8", "Duplicate tile (Ctrl+D)", () => ChangeTile(data, index, "duplicate"));
            if (index < data.Tiles.Length - 1)
                commands.Children.Add(ActionButton("To front", () => ChangeTile(data, index, "front")));
            if (index > 0) commands.Children.Add(ActionButton("To back", () => ChangeTile(data, index, "back")));
            Tool("\uE74D", "Remove tile… (Delete)", () => RemoveSelected(data));
        }
        picker.SelectionChanged += (_, _) => Select(picker.SelectedIndex);
        var target = Row(new FontIcon { Glyph = "\uECA5", FontSize = 16 }, picker, new Grid());
        dashboard.Children.Add(RustyUi.Pair(target, commands, 676, .5));
        dashboard.Children.Add(Hint($"{data.Tiles.Length} of 12 tiles  ·  Drag a title or use arrows to move  ·  Pull a corner or use Shift+arrows to resize  ·  Grid resets placement"));
        for (int i = 0; i < data.Tiles.Length; i++)
        {
            int id = i;
            var tile = CreateTile(data, id, canvas, () => Select(id));
            AutomationProperties.SetName(tile, $"{id + 1}. {data.Tiles[id].Label} · {data.Tiles[id].Kind}");
            tiles.Add(tile);
            canvas.Children.Add(tile);
        }
        Select(selectedTile);
        canvas.ActualThemeChanged += (_, _) => Highlight();
        canvas.SizeChanged += (_, _) =>
        {
            for (int i = 0; i < tiles.Count; i++) PutTile(canvas, tiles[i], data.Tiles[i].Place);
        };
        boardViewport.Content = canvas;
    }

    private static void PutTile(Canvas canvas, Border card, Crop bounds)
    {
        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Canvas.SetLeft(card, bounds.Left * w + 3);
        Canvas.SetTop(card, bounds.Top * h + 3);
        card.Width = Math.Max(1, (bounds.Right - bounds.Left) * w - 6);
        card.Height = Math.Max(1, (bounds.Bottom - bounds.Top) * h - 6);
        card.Clip = new RectangleGeometry { Rect = new Rect(0, 0, card.Width, card.Height) };
    }

    private void EnableDragging(Dashboard data, Canvas canvas, Border card, Grid cell, Grid header, int index, Action select)
    {
        var grip = RustyUi.Inset(new FontIcon { Glyph = "\uE74B", FontSize = 12 });
        grip.Padding = new(0);
        grip.Width = grip.Height = 19;
        grip.CornerRadius = new(4);
        grip.HorizontalAlignment = HorizontalAlignment.Right;
        grip.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRowSpan(grip, 2);
        cell.Children.Add(grip);
        ToolTipService.SetToolTip(grip, "Resize tile (Shift+arrows)");
        DragFrom(header, false);
        DragFrom(grip, true);

        void DragFrom(UIElement handle, bool resize)
        {
            var original = data.Tiles[index].Place;
            Point? origin = null;
            uint pointer = 0;
            handle.PointerPressed += (_, e) =>
            {
                if (hidden || saving || !viewing || !ReferenceEquals(book, data) || origin != null) return;
                // Selecting a tile can wrap the toolbar and move the canvas under the pointer.
                var p = e.GetCurrentPoint(Root);
                if (!p.Properties.IsLeftButtonPressed || !handle.CapturePointer(e.Pointer)) return;
                select();
                pointer = e.Pointer.PointerId;
                origin = p.Position;
                e.Handled = true;
            };
            (double x, double y) Delta(Point p, Point start) =>
                ((p.X - start.X) / canvas.ActualWidth, (p.Y - start.Y) / canvas.ActualHeight);
            handle.PointerMoved += (_, e) =>
            {
                if (origin is not Point start || e.Pointer.PointerId != pointer) return;
                var (dx, dy) = Delta(e.GetCurrentPoint(Root).Position, start);
                double Snap(double n) => data.Snap ? Math.Round(n * 20, MidpointRounding.AwayFromZero) / 20 : n;
                double w = original.Right - original.Left, h = original.Bottom - original.Top;
                double x = Math.Clamp(Snap(original.Left + dx), 0, Math.Max(0, 1 - w));
                double y = Math.Clamp(Snap(original.Top + dy), 0, Math.Max(0, 1 - h));
                var target = resize
                    ? original with { Right = Math.Clamp(Snap(original.Right + dx), Math.Min(1, original.Left + .1), 1),
                        Bottom = Math.Clamp(Snap(original.Bottom + dy), Math.Min(1, original.Top + .12), 1) }
                    : new Crop(x, y, x + w, y + h);
                PutTile(canvas, card, target);
            };
            handle.PointerReleased += async (_, e) =>
            {
                if (origin is not Point start || e.Pointer.PointerId != pointer) return;
                var end = e.GetCurrentPoint(Root).Position;
                origin = null;
                handle.ReleasePointerCapture(e.Pointer);
                var (dx, dy) = Delta(end, start);
                if (Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) >= 3 && viewing && ReferenceEquals(book, data))
                    await GuardAsync(() => MoveTile(data, index, dx, dy, resize));
                if (ReferenceEquals(book, data)) PutTile(canvas, card, original);
            };
            void Cancel()
            {
                if (origin == null) return;
                origin = null;
                PutTile(canvas, card, original);
            }
            handle.PointerCanceled += (_, _) => Cancel();
            handle.PointerCaptureLost += (_, _) => Cancel();
        }
    }
}
