using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly ListView queue = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ListView outputs = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Image sourceImage = new() { Stretch = Stretch.Uniform };
    private readonly Image outputImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock hint = Note("Drop PNG, JPEG, WebP, BMP, TIFF or still GIF files here.");
    private readonly TextBlock summary = Label("Choose images to convert");
    private readonly TextBlock sourceDetails = Caption("Processing stays on this PC.");
    private readonly TextBlock queueHeading = Heading("Queue");
    private readonly TextBlock target = Label("No image selected");
    private readonly TextBlock location = Note("Beside each original");
    private readonly TextBlock detail = Note("");
    private readonly TextBlock historyDetail = Note("Converted copies appear here during this session.");
    private readonly TextBlock status = Caption("");
    private readonly ProgressBar progress = new() { Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly Button cancel = new() { Content = "Cancel", Visibility = Visibility.Collapsed };
    private readonly Button convert = new() { Content = "Convert", IsEnabled = false };
    private readonly Button copy = new() { Content = "Copy path", IsEnabled = false };
    private readonly ComboBox format = Choice("File type", "PNG", "JPEG", "WebP · lossless", "BMP", "TIFF");
    private readonly ComboBox sizing = Choice("Dimensions", "Original size", "Limit long edge", "Fit within a box");
    private readonly ComboBox matte = Choice("Fill transparent areas", "White", "Black");
    private readonly NumberBox width = Dimension("Width", 1920);
    private readonly NumberBox height = Dimension("Height", 1080);
    private readonly Slider quality = new() { Header = "JPEG quality · 88", Minimum = 1, Maximum = 100, StepFrequency = 1, Value = 88 };
    private readonly CheckBox alpha = new() { Content = "Keep transparency", IsChecked = true };
    private readonly CheckBox stronger = new() { Content = "Stronger compression" };
    private readonly ContentControl editing = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private bool busy, stop, historyVisible;
    private int pending, rowCount;
    private string? folder, savedPath;

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private static ComboBox Choice(string label, params string[] values) =>
        new() { Header = label, ItemsSource = values, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static NumberBox Dimension(string label, int value) =>
        new() { Header = label, MinWidth = 0, Width = 91, Value = value, Minimum = 1, Maximum = 16384 };

    private static StackPanel Across(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    private static Grid Split(FrameworkElement main, FrameworkElement rail, double railWidth)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(railWidth) });
        Grid.SetColumn(rail, 1);
        grid.Children.Add(main);
        grid.Children.Add(rail);
        return grid;
    }

    private static Grid Layout(FrameworkElement title, FrameworkElement center, FrameworkElement footer)
    {
        var grid = new Grid { RowSpacing = 9 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(center, 1);
        Grid.SetRow(footer, 2);
        grid.Children.Add(title);
        grid.Children.Add(center);
        grid.Children.Add(footer);
        return grid;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        var focus = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        while (focus != null && focus != queue && focus != outputs) focus = VisualTreeHelper.GetParent(focus);
        busy = true;
        stop = false;
        editing.IsEnabled = outputs.IsEnabled = false;
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        try { await action(); }
        finally
        {
            progress.Visibility = cancel.Visibility = Visibility.Collapsed;
            editing.IsEnabled = outputs.IsEnabled = true;
            busy = false;
            if (focus is ListView list && list.SelectedItem is ListViewItem item &&
                (hostIndex == 0 && list == queue || hostIndex == 1 && list == outputs))
                item.Focus(FocusState.Programmatic);
        }
    }

    private void BuildPages()
    {
        ReceivePathsAsync = paths => RunAsync(() => AddImagesAsync(paths));
        ConnectConverterInput();
        CanClosePreviewAsync = () =>
        {
            if (busy) { stop = true; Notify("Finishing the current operation. Close again when it stops."); }
            return Task.FromResult(!busy);
        };
        AutomationProperties.SetName(queue, "Conversion queue");
        AutomationProperties.SetName(outputs, "Converted files");
        AutomationProperties.SetName(sourceImage, "Source on the selected background");
        AutomationProperties.SetName(outputImage, "Saved file preview");
        var add = ActionButton("Add files", () => RunAsync(AddFilesAsync));
        convert.Style = StyleFor("AccentButtonStyle");
        convert.Click += async (_, _) => await GuardAsync(() => RunAsync(ConvertAsync));
        cancel.Click += (_, _) => stop = true;
        queue.SelectionChanged += async (_, _) =>
        {
            if (!busy && queue.SelectedIndex >= 0)
                await GuardAsync(() => RunAsync(() => SendAsync(new { op = "select", index = queue.SelectedIndex })));
        };
        var remove = ActionButton("Remove", () => RunAsync(() => SendAsync(new { op = "remove" })));
        var clear = ActionButton("Clear", () => RunAsync(() => SendAsync(new { op = "clear" })));
        var list = Layout(Row(queueHeading, Caption(""), Across(remove, clear)), queue, status);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
        var preview = Layout(Row(Caption(""), summary, inspectButton), new Grid { Children = { sourceImage, hint } }, sourceDetails);
        var work = new Grid { RowSpacing = 12 };
        work.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.35, GridUnitType.Star) });
        work.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        work.Children.Add(Card(preview));
        var listCard = Card(list);
        Grid.SetRow(listCard, 1);
        work.Children.Add(listCard);
        var choose = ActionButton("Choose folder", () => RunAsync(DestinationAsync));
        var beside = ActionButton("Reset", () =>
        {
            folder = null;
            location.Text = "Beside each original";
            return Task.CompletedTask;
        });
        var tools = new StackPanel { Spacing = 9, Children = {
            Row(Heading("Output"), Caption(""), ActionButton("Defaults", () => RunAsync(DefaultsAsync))),
            format, formatHelp, quality, stronger, alpha, matte, sizing, Across(width, height),
            Note("Preserve proportions · shrink only"), target,
            Heading("Save to"), location, Across(choose, beside),
            nameHint, Note("Writes new, numbered copies. Source metadata is not copied."),
            Heading("Selection"), detail, selectedCopy
        }};
        editing.Content = Split(work, new ScrollViewer { Content = Card(tools) }, 260);
        var body = new Grid { RowSpacing = 6 };
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(progress, 1);
        body.Children.Add(editing);
        body.Children.Add(progress);
        AddPage("Convert images", "\uEB9F", body, () => { historyVisible = false; return Task.CompletedTask; }, Across(add, convert, cancel));
        ConnectSettings();
        BuildHistory();
        BuildHelp();
    }

    private object Options() => new
    {
        format = format.SelectedIndex, size = sizing.SelectedIndex,
        width = double.IsFinite(width.Value) ? (int)Math.Round(width.Value) : 0,
        height = double.IsFinite(height.Value) ? (int)Math.Round(height.Value) : 0,
        quality = (int)quality.Value, compressPng = stronger.IsChecked == true,
        keepAlpha = alpha.IsChecked == true, black = matte.SelectedIndex == 1
    };

    private void ConnectSettings()
    {
        async Task Changed()
        {
            UpdateVisibility();
            if (busy) return;
            await GuardAsync(() => RunAsync(() => SendAsync(new { op = "configure", options = Options() })));
        }
        format.SelectionChanged += async (_, _) => await Changed();
        sizing.SelectionChanged += async (_, _) => await Changed();
        matte.SelectionChanged += async (_, _) => await Changed();
        alpha.Checked += async (_, _) => await Changed();
        alpha.Unchecked += async (_, _) => await Changed();
        width.ValueChanged += async (_, _) => await Changed();
        height.ValueChanged += async (_, _) => await Changed();
        quality.ValueChanged += (_, _) => quality.Header = $"JPEG quality · {quality.Value:0}";
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        bool supportsAlpha = format.SelectedIndex is 0 or 2 or 4;
        formatHelp.Text = format.SelectedIndex switch
        {
            0 => "Lossless. Stronger compression takes more time.",
            1 => "Higher quality usually means a larger file.",
            2 => "Lossless, single frame.",
            3 => "Uncompressed, opaque RGB.",
            _ => "Single page, uncompressed."
        };
        stronger.Visibility = ShowIf(format.SelectedIndex == 0);
        quality.Visibility = ShowIf(format.SelectedIndex == 1);
        alpha.Visibility = ShowIf(supportsAlpha);
        matte.Visibility = ShowIf(!supportsAlpha || alpha.IsChecked != true);
        width.Header = sizing.SelectedIndex == 1 ? "Edge (px)" : "Width";
        width.Visibility = ShowIf(sizing.SelectedIndex != 0);
        height.Visibility = ShowIf(sizing.SelectedIndex == 2);
    }

    private async Task AddFilesAsync()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp", ".tif", ".tiff", ".gif" }) picker.FileTypeFilter.Add(ext);
        var paths = (await picker.PickMultipleFilesAsync()).Select(p => p.Path).ToArray();
        if (paths.Length > 0) await AddImagesAsync(paths);
    }

    private static async Task<BitmapImage> BitmapAsync(JsonElement item)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(item.GetProperty("image").GetBytesFromBase64());
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private async Task SendAsync(object request) => await DisplayAsync(await CallAsync(request));

    private async Task DisplayAsync(JsonElement result)
    {
        var rows = result.GetProperty("rows");
        rowCount = rows.GetArrayLength();
        pending = result.GetProperty("outstanding").GetInt32();
        int failed = result.GetProperty("failed").GetInt32();
        int skipped = result.GetProperty("skipped").GetInt32();
        if (skipped > 0) Notify($"Skipped {skipped} duplicates.", InfoBarSeverity.Warning);
        nameHint.Text = $"New copy: name - converted.{result.GetProperty("extension").GetString()}";
        queueHeading.Text = $"Queue · {rowCount}/128";
        convert.Content = rowCount == 0 ? "Convert" : pending == 0 ? "Convert again" : $"Convert ({pending})";
        inspectButton.IsEnabled = convert.IsEnabled = rowCount > 0;
        currentRow = null;
        queue.Items.Clear();
        selectedCopy.Visibility = Visibility.Collapsed;
        rowStates.Clear();
        foreach (var row in rows.EnumerateArray())
        {
            var state = Caption(row.GetProperty("status").GetString() ?? "");
            rowStates.Add(state);
            var name = Label(row.GetProperty("name").GetString() ?? "");
            var caption = Caption(row.GetProperty("summary").GetString() ?? row.GetProperty("path").GetString() ?? "");
            var line = Row(new FontIcon { Glyph = "\uEB9F", FontSize = 15 },
                new StackPanel { Children = { name, caption } }, state);
            var item = new ListViewItem { Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            item.ContextFlyout = ConverterMenu(queue.Items.Count, row);
            ToolTipService.SetToolTip(item, row.GetProperty("path").GetString());
            queue.Items.Add(item);
        }
        int canceled = rows.EnumerateArray().Count(row => row.GetProperty("status").GetString() == "Canceled");
        status.Text = rowCount == 0 ? "Still images · local drives only" :
            $"{rowCount - pending} saved · {failed} failed · {canceled} canceled · {pending} remaining";
        sourceImage.Source = null;
        detail.Text = "";
        hint.Visibility = Visibility.Visible;
        if (rowCount == 0)
        {
            summary.Text = "Choose images to convert";
            sourceDetails.Text = "Processing stays on this PC.";
            hint.Text = "Drop PNG, JPEG, WebP, BMP, TIFF or still GIF files here.";
            target.Text = "No image selected";
            return;
        }
        int index = result.GetProperty("selected").GetInt32();
        queue.SelectedIndex = index;
        queue.ScrollIntoView(queue.Items[index]);
        var selected = rows[index];
        currentRow = selected;
        if (selected.GetProperty("saved") is { ValueKind: JsonValueKind.Object } saved)
        {
            selectedCopy.Tag = saved.GetProperty("path").GetString();
            selectedCopy.Visibility = Visibility.Visible;
        }
        summary.Text = selected.GetProperty("name").GetString() ?? "";
        detail.Text = $"{selected.GetProperty("path").GetString()}\n{selected.GetProperty("details").GetString()}";
        var preview = result.GetProperty("preview");
        if (preview.ValueKind == JsonValueKind.Null)
        {
            hint.Text = result.GetProperty("message").GetString() ?? "Cannot preview this file.";
            sourceDetails.Text = target.Text = "Preview unavailable";
            return;
        }
        hint.Visibility = Visibility.Collapsed;
        sourceImage.Source = await BitmapAsync(preview);
        sourceDetails.Text = $"{preview.GetProperty("summary").GetString()} · {preview.GetProperty("details").GetString()}";
        target.Text = preview.GetProperty("target").GetString() ?? "";
    }

    private async Task ConvertAsync()
    {
        int total = pending == 0 ? rowCount : pending;
        if (!await ConfirmAsync($"Convert {total} images?", $"New {format.SelectedItem} copies will be saved to:\n{location.Text}\n\nExisting files will not be replaced.", "Convert")) return;
        progress.IsIndeterminate = false;
        progress.Value = 0;
        cancel.Visibility = Visibility.Visible;
        convert.IsEnabled = false;
        try
        {
            var result = await CallAsync(new { op = "start", options = Options(), folder });
            while (result.GetProperty("busy").GetBoolean())
            {
                progress.Value = result.GetProperty("fraction").GetDouble();
                var rows = result.GetProperty("rows");
                for (int i = 0; i < rowStates.Count; i++)
                    rowStates[i].Text = rows[i].GetProperty("status").GetString() ?? "";
                status.Text = stop ? "Stopping after the current codec operation…" : result.GetProperty("stage").GetString() ?? "";
                await Task.Delay(100);
                result = await CallAsync(new { op = stop ? "cancel" : "poll" });
            }
            await DisplayAsync(result);
            int failed = result.GetProperty("failed").GetInt32();
            if (stop) Notify("Stopped. Completed copies have been kept.");
            else if (failed > 0) Notify($"{failed} failed. Select a row for details. Convert retries unsaved items.", InfoBarSeverity.Warning);
            else Notify("Copies ready in Saved files.", InfoBarSeverity.Success);
            if (historyVisible) await HistoryAsync();
        }
        finally { convert.IsEnabled = rowCount > 0; }
    }

    private void BuildHistory()
    {
        outputs.SelectionChanged += async (_, _) =>
        {
            if (busy || outputs.SelectedIndex < 0) return;
            int index = outputs.SelectedIndex;
            await GuardAsync(() => RunAsync(async () =>
            {
                outputImage.Source = null;
                copy.IsEnabled = reveal.IsEnabled = false;
                savedPath = ((ListViewItem)outputs.Items[index]).Tag as string;
                historyDetail.Text = savedPath ?? "";
                copy.IsEnabled = reveal.IsEnabled = !string.IsNullOrWhiteSpace(savedPath);
                outputImage.Source = await BitmapAsync(await CallAsync(new { op = "output", index }));
            }));
        };
        copy.Click += async (_, _) => await GuardAsync(() => CopyPathAsync(savedPath));
        reveal.Click += async (_, _) => await GuardAsync(() => ShowFileAsync(savedPath));
        outputs.DoubleTapped += async (_, _) => await GuardAsync(() => ShowFileAsync(savedPath));
        var clear = ActionButton("Clear list", () => RunAsync(async () =>
        {
            if (outputs.Items.Count == 0) return;
            if (!await ConfirmAsync("Clear saved list?", "Your files and queue will not be changed.", "Clear list")) return;
            await CallAsync(new { op = "clear_history" });
            await HistoryAsync();
        }));
        var pane = Layout(Heading("Saved preview"), outputImage, historyDetail);
        var board = Split(Card(outputs), Card(pane), 310);
        AddPage("Saved files", "\uE8B7", board, async () =>
        {
            historyVisible = true;
            if (busy) { Notify("Finish conversion or return to Convert images to cancel."); return; }
            await RunAsync(HistoryAsync);
        }, Across(copy, reveal, clear));
    }

    private async Task HistoryAsync()
    {
        var result = await CallAsync(new { op = "history" });
        outputImage.Source = null;
        outputs.Items.Clear();
        savedPath = null;
        copy.IsEnabled = reveal.IsEnabled = false;
        historyDetail.Text = result.GetArrayLength() == 0 ? "Converted copies appear here during this session." : "Select a converted file to view it.";
        foreach (var item in result.EnumerateArray())
        {
            string path = item.GetProperty("path").GetString() ?? "";
            var text = new StackPanel { Spacing = 3, Children =
            {
                Label(Path.GetFileName(path)),
                Caption($"{item.GetProperty("details").GetString()} · {item.GetProperty("bytes").GetInt64() / 1024d:N1} KiB"),
                Caption(path)
            }};
            var row = new ListViewItem { Content = text, Tag = path, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var show = new MenuFlyoutItem { Text = "Show in folder" };
            var copyPath = new MenuFlyoutItem { Text = "Copy path" };
            show.Click += async (_, _) => await GuardAsync(() => ShowFileAsync(path));
            copyPath.Click += async (_, _) => await GuardAsync(() => CopyPathAsync(path));
            row.ContextFlyout = new MenuFlyout { Items = { show, copyPath } };
            ToolTipService.SetToolTip(row, path);
            outputs.Items.Add(row);
        }
    }
}
