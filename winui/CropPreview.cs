using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private StackPanel CropPreview(NumberBox[] edges, long revision, Func<bool, Task<long?>> acquire)
    {
        var picture = new Image { IsHitTestVisible = false };
        AutomationProperties.SetName(picture, "Full source window for cropping");
        var selection = new Border
        {
            BorderBrush = new SolidColorBrush(Colors.DeepSkyBlue),
            BorderThickness = new Thickness(3), IsHitTestVisible = false
        };
        var canvas = new Canvas { Background = new SolidColorBrush(Colors.Black) };
        canvas.Children.Add(picture);
        var shades = Enumerable.Range(0, 4).Select(_ => new Border
        {
            Background = new SolidColorBrush(Colors.Black), Opacity = .57, IsHitTestVisible = false
        }).ToArray();
        foreach (var shade in shades) canvas.Children.Add(shade);
        canvas.Children.Add(selection);
        var frame = new Viewbox { Child = canvas, Stretch = Stretch.Uniform, Height = 280, Visibility = Visibility.Collapsed };
        const string instructions = "Review a frame or a live view to drag a crop, or set edges below.";
        var message = Hint(instructions);
        var details = Hint("");
        details.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(details, FontNumeralAlignment.Tabular);
        Point? anchor = null;
        int token = 0;
        int width = 0, height = 0;
        long sequence = -1, started = 0;
        long? session = null;
        bool continuous = false, reading = false;
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };

        void Clear()
        {
            refresh.Stop();
            token++;
            anchor = null;
            session = null;
            picture.Source = null;
            frame.Visibility = Visibility.Collapsed;
            message.Text = instructions;
            details.Visibility = Visibility.Collapsed;
            details.Text = "";
        }
        async Task Stop()
        {
            long? id = session;
            Clear();
            if (id != null) await CallAsync(new { op = "stopCrop", id });
        }
        clearCrop = Clear;
        stopCrop = Stop;
        void Draw(double left, double top, double right, double bottom)
        {
            details.Visibility = Visibility.Visible;
            selection.Visibility = ShowIf(left < right && top < bottom);
            if (selection.Visibility == Visibility.Collapsed)
            {
                foreach (var shade in shades) shade.Visibility = Visibility.Collapsed;
                details.Text = "Choose a valid rectangle.";
                return;
            }
            void Shade(int i, double x, double y, double w, double h)
            {
                Canvas.SetLeft(shades[i], x);
                Canvas.SetTop(shades[i], y);
                shades[i].Width = Math.Max(0, w);
                shades[i].Height = Math.Max(0, h);
                shades[i].Visibility = Visibility.Visible;
            }
            Shade(0, 0, 0, canvas.Width, top);
            Shade(1, 0, bottom, canvas.Width, canvas.Height - bottom);
            Shade(2, 0, top, left, bottom - top);
            Shade(3, right, top, canvas.Width - right, bottom - top);
            Canvas.SetLeft(selection, left);
            Canvas.SetTop(selection, top);
            selection.Width = right - left;
            selection.Height = bottom - top;
            double x = Math.Ceiling(width * left / canvas.Width), y = Math.Ceiling(height * top / canvas.Height);
            double w = Math.Floor(width * right / canvas.Width) - x, h = Math.Floor(height * bottom / canvas.Height) - y;
            details.Text = w < 1 || h < 1 ? "Select a larger area." : $"Crop · {w} × {h} px at {x}, {y}  ·  Source · {width} × {height}";
        }
        void Render()
        {
            if (picture.Source == null) return;
            Draw(edges[0].Value * canvas.Width / 100, edges[1].Value * canvas.Height / 100,
                edges[2].Value * canvas.Width / 100, edges[3].Value * canvas.Height / 100);
        }
        foreach (var field in edges) field.ValueChanged += (_, _) => Render();
        canvas.PointerPressed += (_, e) =>
        {
            var position = e.GetCurrentPoint(canvas);
            if (!position.Properties.IsLeftButtonPressed || !canvas.CapturePointer(e.Pointer)) return;
            anchor = position.Position;
            e.Handled = true;
        };
        void Drag(Point point, bool release)
        {
            if (anchor is not Point start) return;
            double x = Math.Clamp(point.X, 0, canvas.Width);
            double y = Math.Clamp(point.Y, 0, canvas.Height);
            double left = Math.Min(x, start.X), top = Math.Min(y, start.Y);
            double right = Math.Max(x, start.X), bottom = Math.Max(y, start.Y);
            if (!release) { Draw(left, top, right, bottom); return; }
            if (right - left >= 3 && bottom - top >= 3)
            {
                edges[0].Value = left * 100 / canvas.Width;
                edges[1].Value = top * 100 / canvas.Height;
                edges[2].Value = right * 100 / canvas.Width;
                edges[3].Value = bottom * 100 / canvas.Height;
            }
            anchor = null;
            Render();
        }
        canvas.PointerMoved += (_, e) => Drag(e.GetCurrentPoint(canvas).Position, false);
        canvas.PointerReleased += (_, e) =>
        {
            Drag(e.GetCurrentPoint(canvas).Position, true);
            canvas.ReleasePointerCapture(e.Pointer);
        };
        canvas.PointerCaptureLost += (_, _) => { anchor = null; Render(); };

        async Task Read()
        {
            if (session is not long id || reading || hidden || viewing || hostIndex != 1) return;
            reading = true;
            try
            {
                var result = await CallAsync(new { op = "cropFrame", id, revision, sequence });
                if (id != session || hidden || viewing || hostIndex != 1) return;
                if (result.ValueKind == System.Text.Json.JsonValueKind.Null)
                {
                    if (sequence < 0 && Environment.TickCount64 - started > 6000)
                        throw new InvalidOperationException("No frame received. Check that the window is visible and try again.");
                    return;
                }
                sequence = result.GetProperty("sequence").GetInt64();
                var window = result.GetProperty("window");
                width = window[0].GetInt32();
                height = window[1].GetInt32();
                var bitmap = DrawFrame(picture, result.GetProperty("frame"));
                if (canvas.Width != bitmap.PixelWidth || canvas.Height != bitmap.PixelHeight) anchor = null;
                canvas.Width = picture.Width = bitmap.PixelWidth;
                canvas.Height = picture.Height = bitmap.PixelHeight;
                frame.Visibility = Visibility.Visible;
                message.Text = continuous ? "Live preview · Drag in either direction to crop. Stop before sharing." :
                    "Still frame · Drag in either direction to crop. Capture has stopped.";
                if (anchor == null) Render();
                if (!continuous)
                {
                    refresh.Stop();
                    session = null;
                    await CallAsync(new { op = "stopCrop", id });
                }
            }
            catch
            {
                if (id == session) await Stop();
                throw;
            }
            finally { reading = false; }
        }
        refresh.Tick += async (_, _) => await GuardAsync(Read);
        async Task Begin(bool live)
        {
            await Stop();
            int current = token;
            if (await acquire(live) is not long id) return;
            if (hidden || viewing || hostIndex != 1 || current != token)
            {
                await CallAsync(new { op = "stopCrop", id });
                return;
            }
            session = id;
            continuous = live;
            sequence = -1;
            started = Environment.TickCount64;
            message.Text = "Waiting for a frame…";
            refresh.Start();
            await Read();
        }
        var panel = Stack(RustyUi.Toolbar(ActionButton("Preview frame…", () => Begin(false)),
            ActionButton("Live preview…", () => Begin(true)), ActionButton("Stop and clear", Stop)), message, frame, details);
        panel.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width > 0) frame.Height = Math.Clamp(args.NewSize.Width * .62, 216, 356);
        };
        return panel;
    }
}
