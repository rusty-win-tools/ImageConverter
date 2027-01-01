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
    private readonly Grid activeQueue = new() { Visibility = Visibility.Collapsed };
    private readonly Border queueEmpty = RustyUi.Empty("\uEB9F", "Drop images to convert",
        "Add up to 128 local PNG, JPEG, WebP, BMP, TIFF or still GIF files. Review the first image and choose settings for the batch.");
    private readonly TextBlock hint = Note("");
    private readonly TextBlock summary = Label("");
    private readonly TextBlock sourceDetails = Caption("");
    private readonly TextBlock queueHeading = Heading("Queue");
    private readonly TextBlock target = Note("Select a file to see its output size.");
    private readonly TextBlock location = Note("Beside each original");
    private readonly TextBlock detail = Note("");
    private readonly Border selection = new() { Visibility = Visibility.Collapsed };
    private readonly Grid savedFiles = new() { Visibility = Visibility.Collapsed };
    private readonly Border historyEmpty = RustyUi.Empty("\uE8B7", "No copies saved yet",
        "Converted files appear here for this session. Return to Convert images or drop images to start a batch.");
    private readonly TextBlock historyTitle = Heading("Saved preview");
    private readonly TextBlock historyDetail = Note("");
    private readonly TextBlock status = Caption("Still images · local drives only");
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
        new() { Header = label, MinWidth = 0, Value = value, Minimum = 1, Maximum = 16384 };

    private static Border Section(params UIElement[] items)
    {
        var content = new StackPanel { Spacing = 8 };
        foreach (var item in items) content.Children.Add(item);
        return Card(content);
    }

    private static Grid Split(FrameworkElement main, FrameworkElement rail, bool history = false)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new ColumnDefinition { Width = new GridLength(280) };
        grid.ColumnDefinitions.Add(side);
        grid.RowDefinitions.Add(new RowDefinition());
        var lower = new RowDefinition { Height = new GridLength(0) };
        grid.RowDefinitions.Add(lower);
        Grid.SetColumn(rail, 1);
        grid.Children.Add(main);
        grid.Children.Add(rail);
        grid.SizeChanged += (_, e) =>
        {
            double available = e.NewSize.Width;
            bool stack = available < 680;
            grid.ColumnSpacing = stack ? 0 : 12;
            grid.RowSpacing = stack ? 12 : 0;
            Grid.SetColumn(rail, stack ? 0 : 1);
            Grid.SetRow(rail, stack ? 1 : 0);
            side.Width = new GridLength(stack ? 0 : history ? available * .41 : Math.Clamp(available * .31, 268, 330));
            lower.Height = stack ? new GridLength(history ? 1 : .6, GridUnitType.Star) : new GridLength(0);
        };
        return grid;
    }

    private static Grid FileColumns(FrameworkElement file, FrameworkElement details, FrameworkElement state, bool header = false)
    {
        var row = RustyUi.Cells((file, 2.6), (details, 2.2), (state, 1.7));
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 485;
            Grid.SetColumnSpan(file, compact ? 2 : 1);
            Grid.SetColumn(details, compact ? 0 : 1);
            Grid.SetColumnSpan(details, compact ? 3 : 1);
            Grid.SetRow(details, compact ? 1 : 0);
            details.Visibility = ShowIf(!header || !compact);
            if (details is TextBlock text) text.TextAlignment = compact ? TextAlignment.Left : TextAlignment.Right;
        };
        return row;
    }

    private static Border FileHeader(string first, string second, string third, bool numeric)
    {
        var head = RustyUi.Inset(FileColumns(RustyUi.Cell(first, muted: true), RustyUi.Cell(second, true, true),
            RustyUi.Cell(third, numeric, true), header: true));
        head.Padding = new Thickness(10, 4, 12, 4);
        return head;
    }

    private static ListViewItem FileItem(Grid line, string path)
    {
        var item = new ListViewItem { Style = StyleFor("ResultItem"), Padding = new Thickness(10, 4, 12, 4), Content = line, Tag = path };
        ToolTipService.SetToolTip(item, path);
        return item;
    }

    private static Grid Layout(FrameworkElement title, FrameworkElement center, FrameworkElement? footer = null)
    {
        var grid = new Grid { RowSpacing = 9 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(center, 1);
        grid.Children.Add(title);
        grid.Children.Add(center);
        if (footer != null)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);
        }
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
        AutomationProperties.SetName(progress, "Image processing progress");
        var add = ActionButton("Add files", () => RunAsync(AddFilesAsync));
        ToolTipService.SetToolTip(add, "Add image files (Ctrl+O)");
        ToolTipService.SetToolTip(convert, "Review and convert the batch (Ctrl+Enter)");
        ToolTipService.SetToolTip(cancel, "Stop after the current operation (Esc)");
        ToolTipService.SetToolTip(inspectButton, "Inspect this image (Ctrl+I)");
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
        ToolTipService.SetToolTip(remove, "Remove the selected row (Delete)");
        var actions = Row(queueHeading, new Grid(), RustyUi.Toolbar(remove, clear));
        var list = Layout(new StackPanel { Spacing = 6, Children =
        {
            actions, FileHeader("Source file", "Pixels · size", "Status", false)
        }}, queue);
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
        var board = RustyUi.Inset(new Grid { Children = { sourceImage, hint } });
        board.Padding = new Thickness(4);
        var preview = Layout(Row(RustyUi.Badge("Source"), summary, inspectButton), board, sourceDetails);
        activeQueue.RowSpacing = 12;
        activeQueue.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.15, GridUnitType.Star) });
        activeQueue.RowDefinitions.Add(new RowDefinition());
        var previewCard = Card(preview);
        previewCard.Padding = new Thickness(12);
        activeQueue.Children.Add(previewCard);
        var listCard = Card(list);
        listCard.Padding = new Thickness(12, 8, 12, 8);
        Grid.SetRow(listCard, 1);
        activeQueue.Children.Add(listCard);
        queueEmpty.MaxWidth = 460;
        queueEmpty.VerticalAlignment = VerticalAlignment.Center;
        var work = new Grid { Children = { activeQueue, queueEmpty } };
        var choose = ActionButton("Choose folder", () => RunAsync(DestinationAsync));
        ToolTipService.SetToolTip(choose, "Choose an output folder (Ctrl+D)");
        var beside = ActionButton("Reset", () =>
        {
            folder = null;
            location.Text = "Beside each original";
            return Task.CompletedTask;
        });
        location.IsTextSelectionEnabled = detail.IsTextSelectionEnabled = true;
        var dimensions = RustyUi.Cells((width, 1), (height, 1));
        sizing.SelectionChanged += (_, _) => Grid.SetColumnSpan(width, sizing.SelectedIndex == 1 ? 2 : 1);
        selection.Child = Section(Heading("Selection"), detail, selectedCopy);
        var tools = new StackPanel { Spacing = 12, Children =
        {
            Section(Row(Heading("Output"), new Grid(), ActionButton("Defaults", () => RunAsync(DefaultsAsync))),
                format, formatHelp, quality, stronger, alpha, matte),
            Section(sizing, dimensions, Note("Keep proportions · shrink only"), RustyUi.Inset(target)),
            Section(Heading("Save to"), location, RustyUi.Toolbar(choose, beside), nameHint,
                Note("Copies are numbered as needed. Source metadata is not copied.")),
            selection
        }};
        editing.Content = Split(work, new ScrollViewer { Content = tools, Padding = new Thickness(0, 0, 6, 0) });
        var body = new Grid { RowSpacing = 6 };
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var footer = new StackPanel { Spacing = 4, Children = { status, progress } };
        Grid.SetRow(footer, 1);
        body.Children.Add(editing);
        body.Children.Add(footer);
        AddPage("Convert images", "\uEB9F", body, () => { historyVisible = false; return Task.CompletedTask; }, RustyUi.Toolbar(add, convert, cancel));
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
        queueEmpty.Visibility = ShowIf(rowCount == 0);
        activeQueue.Visibility = selection.Visibility = nameHint.Visibility = ShowIf(rowCount > 0);
        queueHeading.Text = $"Queue · {rowCount}/128";
        convert.Content = rowCount == 0 ? "Convert" : pending == 0 ? "Convert again" : $"Convert ({pending})";
        inspectButton.IsEnabled = convert.IsEnabled = rowCount > 0;
        currentRow = null;
        queue.Items.Clear();
        selectedCopy.Visibility = Visibility.Collapsed;
        rowStates.Clear();
        foreach (var row in rows.EnumerateArray())
        {
            var state = RustyUi.Cell(row.GetProperty("status").GetString() ?? "");
            rowStates.Add(state);
            var file = RustyUi.Cell(row.GetProperty("name").GetString() ?? "");
            var path = row.GetProperty("path").GetString() ?? "";
            var sizes = RustyUi.Cell(row.GetProperty("summary").GetString() ?? "Unavailable", true, true);
            var item = FileItem(FileColumns(file, sizes, state), path);
            item.ContextFlyout = ConverterMenu(queue.Items.Count, row);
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
            target.Text = "Select a file to see its output size.";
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
        ToolTipService.SetToolTip(summary, selected.GetProperty("path").GetString());
        nameHint.Text = $"Naming pattern: {Path.GetFileNameWithoutExtension(summary.Text)} - converted.{result.GetProperty("extension").GetString()}";
        detail.Text = $"{selected.GetProperty("path").GetString()}\n{selected.GetProperty("details").GetString()}".TrimEnd();
        var preview = result.GetProperty("preview");
        if (preview.ValueKind == JsonValueKind.Null)
        {
            hint.Text = result.GetProperty("message").GetString() is { Length: > 0 } message ? message : "Cannot preview this file.";
            sourceDetails.Text = target.Text = "Preview unavailable";
            ToolTipService.SetToolTip(sourceDetails, hint.Text);
            return;
        }
        hint.Visibility = Visibility.Collapsed;
        sourceImage.Source = await BitmapAsync(preview);
        sourceDetails.Text = $"{preview.GetProperty("summary").GetString()} · {preview.GetProperty("details").GetString()}";
        ToolTipService.SetToolTip(sourceDetails, sourceDetails.Text);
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
                historyTitle.Text = Path.GetFileName(historyDetail.Text);
                ToolTipService.SetToolTip(historyTitle, savedPath);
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
        historyDetail.IsTextSelectionEnabled = true;
        var image = RustyUi.Inset(outputImage);
        image.Padding = new Thickness(4);
        var pane = Layout(historyTitle, image, new ScrollViewer { Content = historyDetail, MaxHeight = 90 });
        var results = Layout(FileHeader("Saved copy", "Output", "KiB", true), outputs);
        savedFiles.Children.Add(Split(Card(results), Card(pane), history: true));
        historyEmpty.MaxWidth = 460;
        historyEmpty.VerticalAlignment = VerticalAlignment.Center;
        var board = new Grid { Children = { savedFiles, historyEmpty } };
        AddPage("Saved files", "\uE8B7", board, async () =>
        {
            historyVisible = true;
            if (busy) { Notify("Finish conversion or return to Convert images to cancel."); return; }
            await RunAsync(HistoryAsync);
        }, RustyUi.Toolbar(copy, reveal, clear));
    }

    private async Task HistoryAsync()
    {
        var result = await CallAsync(new { op = "history" });
        outputImage.Source = null;
        outputs.Items.Clear();
        savedPath = null;
        copy.IsEnabled = reveal.IsEnabled = false;
        savedFiles.Visibility = ShowIf(result.GetArrayLength() > 0);
        historyEmpty.Visibility = ShowIf(result.GetArrayLength() == 0);
        historyTitle.Text = "Saved preview";
        ToolTipService.SetToolTip(historyTitle, null);
        historyDetail.Text = "Select a copy to view it. Double-click to show it in its folder.";
        foreach (var item in result.EnumerateArray())
        {
            string path = item.GetProperty("path").GetString() ?? "";
            var name = new StackPanel { Spacing = 2, Children = { RustyUi.Cell(Path.GetFileName(path)), Caption(path) } };
            var details = RustyUi.Cell(item.GetProperty("details").GetString() ?? "", true, true);
            var size = RustyUi.Cell($"{item.GetProperty("bytes").GetInt64() / 1024d:N1}", true);
            var row = FileItem(FileColumns(name, details, size), path);
            var show = new MenuFlyoutItem { Text = "Show in folder" };
            var copyPath = new MenuFlyoutItem { Text = "Copy path" };
            show.Click += async (_, _) => await GuardAsync(() => ShowFileAsync(path));
            copyPath.Click += async (_, _) => await GuardAsync(() => CopyPathAsync(path));
            row.ContextFlyout = new MenuFlyout { Items = { show, copyPath } };
            outputs.Items.Add(row);
        }
    }
}
