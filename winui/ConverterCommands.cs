using System.Text.Json;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly Button inspectButton = new() { Content = "Details", IsEnabled = false };
    private readonly Button reveal = new() { Content = "Show in folder", IsEnabled = false };
    private readonly Button selectedCopy = new() { Content = "Show saved file", Visibility = Visibility.Collapsed };
    private readonly TextBlock formatHelp = Note("");
    private readonly TextBlock nameHint = Note("New copy: name - converted.png");
    private readonly List<TextBlock> rowStates = [];
    private JsonElement? currentRow;

    private async Task AddImagesAsync(string[] paths)
    {
        if (paths.Length is < 1 or > 128)
            throw new InvalidOperationException("Choose up to 128 local still-image files.");
        if (hostIndex != 0) GoTo(0);
        var before = status.Text;
        status.Text = "Checking selected images…";
        try
        {
            var result = await CallAsync(new { op = "add", paths });
            while (result.GetProperty("busy").GetBoolean())
            {
                progress.IsIndeterminate = false;
                progress.Value = result.GetProperty("fraction").GetDouble();
                status.Text = result.GetProperty("stage").GetString() ?? "";
                cancel.Visibility = Visibility.Visible;
                result = await CallAsync(new { op = stop ? "cancel" : "poll" });
            }
            await DisplayAsync(result);
            if (result.TryGetProperty("importCanceled", out _)) Notify("Canceled adding files. The queue was not changed.");
        }
        finally
        {
            if (status.Text.EndsWith('…')) status.Text = before;
        }
    }

    private async Task DestinationAsync()
    {
        if (await OpenFolderAsync() is not string path) return;
        await CallAsync(new { op = "destination", path });
        location.Text = folder = path;
    }

    private Task DefaultsAsync()
    {
        format.SelectedIndex = matte.SelectedIndex = sizing.SelectedIndex = 0;
        width.Value = 1920;
        height.Value = 1080;
        quality.Value = 88;
        stronger.IsChecked = false;
        alpha.IsChecked = true;
        return SendAsync(new { op = "configure", options = Options() });
    }

    private void ConnectConverterInput()
    {
        selectedCopy.Click += async (_, _) => await GuardAsync(() => ShowFileAsync(selectedCopy.Tag as string));
        inspectButton.Click += async (_, _) => await GuardAsync(() => RunAsync(DetailsAsync));
        sourceImage.Tapped += async (_, _) => await GuardAsync(() => RunAsync(DetailsAsync));
        queue.DoubleTapped += async (_, _) => await GuardAsync(() => RunAsync(DetailsAsync));
        ToolTipService.SetToolTip(sourceImage, "Inspect file and output (Ctrl+I)");
        Root.PreviewKeyDown += ConverterKeys;
        queue.PreviewKeyDown += async (_, e) =>
        {
            if (busy || queue.SelectedIndex < 0 || e.Key != VirtualKey.Delete) return;
            e.Handled = true;
            await GuardAsync(() => RunAsync(() => SendAsync(new { op = "remove" })));
        };
        PageSurface.AllowDrop = true;
        PageSurface.DragOver += (_, e) =>
        {
            e.AcceptedOperation = !busy && e.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.Handled = true;
        };
        PageSurface.Drop += async (_, e) =>
        {
            e.Handled = true;
            if (busy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            try
            {
                await GuardAsync(() => RunAsync(async () =>
                {
                    var files = await e.DataView.GetStorageItemsAsync();
                    if (files.Any(f => f is not StorageFile)) throw new InvalidOperationException("Drop individual image files, not folders.");
                    await AddImagesAsync(files.Select(f => f.Path).ToArray());
                }));
            }
            finally { deferral.Complete(); }
        };
    }

    private async void ConverterKeys(object sender, KeyRoutedEventArgs e)
    {
        if (hostDialog || hostClosing || hostCheckingClose) return;
        if (busy)
        {
            if (e.Key == VirtualKey.Escape && cancel.Visibility == Visibility.Visible)
            {
                stop = true;
                e.Handled = true;
            }
            return;
        }
        static bool Down(VirtualKey key) =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
        if (!Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift)) return;
        Func<Task>? command = e.Key switch
        {
            VirtualKey.O => AddFilesAsync,
            VirtualKey.D when hostIndex == 0 => DestinationAsync,
            VirtualKey.I when hostIndex == 0 && rowCount > 0 => DetailsAsync,
            VirtualKey.Enter when hostIndex == 0 && rowCount > 0 => ConvertAsync,
            VirtualKey.Up or VirtualKey.Down when hostIndex == 0 && rowCount > 0 =>
                () => SendAsync(new { op = "select", index = Math.Clamp(queue.SelectedIndex + (e.Key == VirtualKey.Up ? -1 : 1), 0, rowCount - 1) }),
            _ => null
        };
        if (command == null) return;
        e.Handled = true;
        await GuardAsync(() => RunAsync(command));
    }

    private Task CopyPathAsync(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var data = new DataPackage();
            data.SetText(path);
            Clipboard.SetContent(data);
            Notify("File path copied.", InfoBarSeverity.Success);
        }
        return Task.CompletedTask;
    }

    private static async Task ShowFileAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        var file = await StorageFile.GetFileFromPathAsync(path);
        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(file);
        if (!await Launcher.LaunchFolderAsync(await file.GetParentAsync(), options))
            throw new InvalidOperationException("Could not show the saved file. Copy its path instead.");
    }

    private MenuFlyout ConverterMenu(int index, JsonElement row)
    {
        var menu = new MenuFlyout();
        void Add(string text, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (_, _) => await GuardAsync(() => RunAsync(action));
            menu.Items.Add(item);
        }
        Add("Details", async () =>
        {
            await SendAsync(new { op = "select", index });
            await DetailsAsync();
        });
        if (row.GetProperty("saved") is { ValueKind: JsonValueKind.Object } saved)
        {
            string? path = saved.GetProperty("path").GetString();
            Add("Show copy in folder", () => ShowFileAsync(path));
            Add("Copy saved path", () => CopyPathAsync(path));
        }
        Add("Remove from queue", async () =>
        {
            await CallAsync(new { op = "select", index });
            await SendAsync(new { op = "remove" });
        });
        return menu;
    }

    private async Task DetailsAsync()
    {
        if (hostDialog || currentRow is not JsonElement row) return;
        var source = Note(row.GetProperty("path").GetString() ?? "");
        source.IsTextSelectionEnabled = true;
        var info = new StackPanel { Spacing = 8, Children =
        {
            source, Note(sourceDetails.Text),
            new Image { Source = sourceImage.Source, Height = 204, Stretch = Stretch.Uniform },
            Label("Current output settings"), Note(target.Text),
            Label(row.GetProperty("status").GetString() ?? "")
        }};
        if (row.GetProperty("saved") is { ValueKind: JsonValueKind.Object } saved)
        {
            var path = saved.GetProperty("path").GetString();
            var text = Note($"{saved.GetProperty("details").GetString()} · {saved.GetProperty("bytes").GetInt64():N0} bytes\n{path}");
            text.IsTextSelectionEnabled = true;
            info.Children.Add(text);
            info.Children.Add(Across(ActionButton("Show in folder", () => ShowFileAsync(path)),
                ActionButton("Copy path", () => CopyPathAsync(path))));
        }
        else if (row.GetProperty("status").GetString() is "Failed" or "Canceled")
        {
            info.Children.Add(Note(row.GetProperty("details").GetString() ?? ""));
            info.Children.Add(Note("Check the source, output settings and free space. Convert retries only unsaved items."));
        }
        hostDialog = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "File details", CloseButtonText = "Close",
                Content = new ScrollViewer { Content = info, MaxHeight = 460 } };
            await dialog.ShowAsync();
        }
        finally { hostDialog = false; }
    }

    private void BuildHelp()
    {
        var body = new StackPanel { Spacing = 12 };
        void Section(string title, string text) => body.Children.Add(Card(new StackPanel
            { Spacing = 6, Children = { Heading(title), Note(text) } }));
        Section("Batch workflow", "Drop up to 128 local images, or press Ctrl+O. Use Ctrl+D to choose a folder, or save beside the originals. Ctrl+Enter reviews the batch. Esc stops after the current codec operation. Only unsaved rows run until all have succeeded; Convert again then makes a new set. Files are never replaced.");
        Section("Review", "Ctrl+Up or Ctrl+Down moves between rows. Select a preview, double-click a row or use Ctrl+I to inspect it. Delete removes the focused row. Clearing a list never deletes a file. The queue and saved list last for this session only.");
        Section("Choose a format", "PNG and WebP are lossless. JPEG trades detail for file size. TIFF keeps a single uncompressed page and BMP uses opaque RGB. Orientation is applied before fitting. A long edge or bounding box never crops or enlarges your image.");
        Section("Transparency and color", "A checkerboard shows transparency. PNG, WebP and TIFF can preserve it. Otherwise choose a white or black fill. Preview shows the source on that background, not JPEG artifacts. Copies have 8-bit channels and omit original metadata such as GPS and embedded profiles.");
        Section("Still images only", "Animated PNG, WebP and GIF and multi-page TIFF are rejected. Each source must fit within 48 megapixels, 16,384 pixels per side, 256 MiB on disk and 256 MiB decoded.");
        AddPage("How to convert", "\uE897", new ScrollViewer { Content = body },
            () => { historyVisible = false; return Task.CompletedTask; },
            ActionButton("Go to queue", () => { GoTo(0); return Task.CompletedTask; }));
    }
}
