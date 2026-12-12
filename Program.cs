using System.Data;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.VisualBasic.FileIO;

class Program
{
    static List<string[]> Parse(string text)
    {
        using var parser = new TextFieldParser(new StringReader(text))
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        parser.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!parser.EndOfData)
        {
            var row = parser.ReadFields()!;
            if (row.Length > 100 || rows.Count >= 20000)
                throw new IOException("Limits: 100 columns, 20,000 rows");
            rows.Add(row);
        }
        return rows;
    }

    static List<string[]> Clean(List<string[]> rows) => rows
        .Select(row => row.Select(cell => cell.Trim()).ToArray())
        .Where(row => row.Any(cell => cell.Length > 0))
        .DistinctBy(row => JsonSerializer.Serialize(row))
        .ToList();

    static string Encode(List<string[]> rows, bool safe)
    {
        if (rows.Count == 0) return "";
        return string.Join("\r\n", rows.Select(row =>
            string.Join(",", row.Select(value => Escape(value, safe, row.Length == 1))))) + "\r\n";
    }

    static string Escape(string value, bool safe, bool onlyCell)
    {
        string trimmed = value.TrimStart();
        string escaped = safe && trimmed.Length > 0 && "=+-@".Contains(trimmed[0]) ? "'" + value : value;
        // A bare blank line is skipped by TextFieldParser; quote a single blank field to retain the record.
        return escaped.IndexOfAny([',', '"', '\r', '\n']) >= 0 || onlyCell && string.IsNullOrWhiteSpace(escaped)
            ? "\"" + escaped.Replace("\"", "\"\"") + "\""
            : escaped;
    }

    static int SelfTest()
    {
        var sample = Parse("a,\"b,c\"\r\nx,\"two\nlines\"\r\n");
        var blank = Parse("\"\"\r\n\"  \"\r\n");
        var roundTrip = Parse(Encode(blank, false));
        if (sample[0][1] != "b,c" || Parse(Encode(sample, false))[1][1] != "two\nlines"
            || roundTrip.Count != 2 || roundTrip[0][0] != "" || roundTrip[1][0] != "  "
            || Encode([], false) != "" || Parse(Encode([[ "  =example" ]], true))[0][0] != "'  =example")
            return 1;
        return Clean([[" a ", "b"], ["a", "b"], [" ", ""]]).Count == 1 ? 0 : 1;
    }

    static Window CreateWindow()
    {
        var window = new Window { Title = "CSV Cleanup Studio", Width = 1100, Height = 700 };
        var root = new DockPanel { Margin = new Thickness(16) };
        window.Content = root;
        var bar = new WrapPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        var path = new TextBox { Width = 360, Margin = new Thickness(4) };
        AutomationProperties.SetName(path, "CSV file path");
        bar.Children.Add(path);
        var safe = new CheckBox { Content = "Spreadsheet-safe export", IsChecked = true, Margin = new Thickness(8) };
        bar.Children.Add(safe);
        var status = new TextBlock { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = true };
        root.Children.Add(grid);
        var rows = new List<string[]>();
        List<string[]>? beforeCleanup = null;
        Button? undo = null;

        Button AddButton(string name, Action action)
        {
            var button = new Button { Content = name, Padding = new Thickness(8), Margin = new Thickness(4) };
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or MalformedLineException or ArgumentException)
                {
                    MessageBox.Show(window, error.Message);
                }
            };
            bar.Children.Add(button);
            return button;
        }

        AddButton("Load", () =>
        {
            if (new FileInfo(path.Text).Length > 2 * 1024 * 1024)
                throw new IOException("Limit: 2 MiB");
            rows = Parse(File.ReadAllText(path.Text));
            beforeCleanup = null;
            Draw();
        });
        AddButton("Trim / drop blank / deduplicate", () =>
        {
            var cleaned = Clean(rows);
            bool changed = cleaned.Count != rows.Count || cleaned.Zip(rows).Any(pair => !pair.First.SequenceEqual(pair.Second));
            if (!changed)
            {
                Draw("No cleanup was needed.");
                return;
            }
            beforeCleanup = rows;
            rows = cleaned;
            Draw("Cleanup applied.");
        });
        undo = AddButton("Undo cleanup", () =>
        {
            if (beforeCleanup is null) return;
            rows = beforeCleanup;
            beforeCleanup = null;
            Draw("Original rows restored.");
        });
        AddButton("Export CSV", () =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv" };
            if (dialog.ShowDialog(window) == true)
            {
                File.WriteAllText(dialog.FileName, Encode(rows, safe.IsChecked == true), new UTF8Encoding(false));
                Draw("Exported CSV.");
            }
        });

        void Draw(string? details = null)
        {
            var table = new DataTable();
            int width = rows.Select(row => row.Length).DefaultIfEmpty(0).Max();
            for (int column = 0; column < width; column++)
                table.Columns.Add("Column " + (column + 1));
            foreach (var row in rows)
                table.Rows.Add(row.Cast<object>().Concat(Enumerable.Repeat<object>("", width - row.Length)).ToArray());
            grid.ItemsSource = table.DefaultView;
            status.Text = $"{rows.Count} rows · {width} columns · {rows.Sum(row => row.Count(string.IsNullOrWhiteSpace))} blank cells"
                + (details is null ? "" : $" · {details}");
            if (undo is not null) undo.IsEnabled = beforeCleanup is not null;
        }

        Draw();
        return window;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest();
        var app = new Application();
        app.Run(CreateWindow());
        return 0;
    }
}
