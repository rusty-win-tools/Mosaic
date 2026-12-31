using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static ComboBox Choice(string header, string? current, params string[] values)
    {
        var choice = new ComboBox { Header = header, MinWidth = 170 };
        foreach (var value in values) choice.Items.Add(value);
        choice.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        return choice;
    }

    private void AddMeter(StackPanel body, Tile tile)
    {
        void Counter(string key, string label)
        {
            var value = Wrap($"{label} · Sampling…");
            var gauge = new ProgressBar { Maximum = 100, MinHeight = 6 };
            body.Children.Add(value);
            body.Children.Add(gauge);
            meters.Add(sample =>
            {
                var field = sample.GetProperty(key);
                bool valid = field.ValueKind == JsonValueKind.Number;
                gauge.Value = valid ? field.GetDouble() : 0;
                value.Text = valid ? $"{label}   {gauge.Value:0}%" : $"{label}   —";
                if (valid && tile.Capacity && key == "ram")
                {
                    double GiB(string name) => sample.GetProperty(name).GetDouble() / 1073741824.0;
                    value.Text += $"   ·   {GiB("used"):0.0} / {GiB("total"):0.0} GiB";
                }
            });
        }
        if (tile.Metric != "Memory") Counter("cpu", "CPU");
        if (tile.Metric != "Cpu") Counter("ram", "Memory");
    }

    private static readonly Regex InlineMarks = new(@"\*\*(.+?)\*\*|_([^_]+)_|`([^`]+)`", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static TextBlock FormattedNote(string text, int size, string? tone)
    {
        var output = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (tone == "Accent") output.Foreground = (Brush)Application.Current.Resources["PreviewAccent"];
        if (tone == "Green") output.Foreground = new SolidColorBrush(Microsoft.UI.Colors.MediumSeaGreen);
        if (tone == "Orange") output.Foreground = new SolidColorBrush(Microsoft.UI.Colors.DarkOrange);
        int number = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (number++ != 0) output.Inlines.Add(new LineBreak());
            bool heading = raw.StartsWith("# ", StringComparison.Ordinal);
            string line = heading ? raw[2..] : raw;
            if (line.StartsWith("- ", StringComparison.Ordinal)) line = $"•  {line[2..]}";
            void Add(string value, int type = 0)
            {
                if (value.Length == 0) return;
                var run = new Run { Text = value };
                if (heading) run.FontSize = size * 1.3;
                if (heading || type == 1) run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                if (type == 2) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (type == 3) run.FontFamily = new FontFamily("Consolas");
                output.Inlines.Add(run);
            }
            int cursor = 0;
            foreach (Match m in InlineMarks.Matches(line))
            {
                Add(line[cursor..m.Index]);
                int type = m.Groups[1].Success ? 1 : m.Groups[2].Success ? 2 : 3;
                Add(m.Groups[type].Value, type);
                cursor = m.Index + m.Length;
            }
            Add(line[cursor..]);
        }
        return output;
    }

    private StackPanel EditNote(TextBox note, NumberBox size, ComboBox tone)
    {
        var preview = new ScrollViewer { MaxHeight = 200 };
        var length = Caption("");
        void Refresh()
        {
            length.Text = $"Preview · {note.Text.Length:N0} / 2,000";
            if (double.IsFinite(size.Value)) preview.Content = FormattedNote(note.Text, (int)size.Value, tone.SelectedItem as string);
        }
        note.TextChanged += (_, _) => Refresh();
        size.ValueChanged += (_, _) => Refresh();
        tone.SelectionChanged += (_, _) => Refresh();
        Refresh();
        Button Format(string label, string marker) => ActionButton(label, () =>
        {
            if (note.Text.Length + 2 * marker.Length > 2000) { Notify("The note is too long for more formatting."); return Task.CompletedTask; }
            if (note.SelectedText.Contains('\n') || note.SelectedText.Contains('\r')) { Notify("Select text on a single line."); return Task.CompletedTask; }
            int start = note.SelectionStart, length = note.SelectionLength;
            note.SelectedText = marker + note.SelectedText + marker;
            note.Focus(FocusState.Programmatic);
            note.Select(start + marker.Length, length);
            return Task.CompletedTask;
        });
        return Stack(Line(size, tone), Line(Format("Bold", "**"), Format("Italic", "_"), Format("Code", "`")),
            note, Wrap("Start a line with # for a heading or - for a bullet. Links and HTML are never opened."), length, preview);
    }
}
