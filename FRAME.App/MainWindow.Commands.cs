using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FRAME.Core;

namespace FRAME.App;

public partial class MainWindow
{
    private static readonly FilePickerFileType RasterFiles = new("Растровые изображения")
    {
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff", "*.heic", "*.heif", "*.webp"]
    };
    private static readonly FilePickerFileType StateFiles = new("Сеанс FRAME")
    {
        Patterns = ["*.json"]
    };

    private async void OpenClicked(object? sender, RoutedEventArgs e) => await OpenImageAsync();

    private Task OpenImageAsync() => RunAsync("Открытие изображения…", async () =>
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Открыть изображение", FileTypeFilter = [RasterFiles, FilePickerFileTypes.All]
        });
        if (files.Count == 0)
            return;
        using var file = files[0];
        await LoadComparisonAsync(LocalPath(file), _settings, ViewState.Initial);
    });

    private async void SaveImageClicked(object? sender, RoutedEventArgs e) => await SaveImageAsync();

    private Task SaveImageAsync() => RunAsync("Экспорт изображения…", async () =>
    {
        if (_source is not { } source)
            return;

        var tile = _tiles[_selected];
        var image = tile.Encoded;
        var name = Path.GetFileNameWithoutExtension(source.Path) + "-" + (tile.Settings?.FileSuffix ?? "original");
        using var file = await PickSaveAsync("Экспорт изображения", name, image.Extension,
            new FilePickerFileType(image.Format) { Patterns = [$"*.{image.Extension}"] });
        if (file is null)
            return;
        await image.ExportAsync(LocalPath(file));
        SetStatus("Вариант сохранён");
    });

    private async void CopyClicked(object? sender, RoutedEventArgs e) => await CopyImageAsync();

    private Task CopyImageAsync() => RunAsync("Копирование изображения…", async () =>
    {
        if (_source is not { } source)
            return;
        if (Clipboard is not { } clipboard)
            throw new InvalidOperationException("Буфер обмена недоступен.");

        var tile = _tiles[_selected];
        var bitmap = await Task.Run(() => tile.Settings is { } settings
            ? ReadVariantBitmap(settings, tile.Encoded)
            : ReadBitmap(source.CreateOriginalPreview()));
        var item = new DataTransferItem();
        item.SetBitmap(bitmap);
        item.Set(DataFormat.CreateBytesApplicationFormat("frame-encoded"), tile.Encoded.Bytes);
        item.Set(DataFormat.CreateBytesPlatformFormat(tile.Encoded.MediaType), tile.Encoded.Bytes);
        var transfer = new DataTransfer();
        transfer.Add(item);
        try
        {
            await clipboard.SetDataAsync(transfer);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        var previousBitmap = _clipboardBitmap;
        _clipboardBitmap = bitmap;
        previousBitmap?.Dispose();
        await clipboard.FlushAsync();
        SetStatus("Вариант скопирован");
    });

    private async void SaveStateClicked(object? sender, RoutedEventArgs e) =>
        await RunAsync("Сохранение сеанса…", async () =>
        {
            if (_source is not { } source)
                return;
            using var file = await PickSaveAsync("Сохранить сеанс FRAME", Path.GetFileNameWithoutExtension(source.Path), "json", StateFiles);
            if (file is null)
                return;

            await new ComparisonState(source.Path, _settings, _view).SaveAsync(LocalPath(file));
            SetStatus("Сеанс сохранён");
        });

    private async void LoadStateClicked(object? sender, RoutedEventArgs e) =>
        await RunAsync("Загрузка сеанса…", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Открыть сеанс FRAME", FileTypeFilter = [StateFiles]
            });
            if (files.Count == 0)
                return;
            using var file = files[0];
            var state = await ComparisonState.LoadAsync(LocalPath(file));
            await LoadComparisonAsync(state.SourcePath, state.Variants, state.View);
            SetStatus("Сеанс восстановлен");
        });

    private Task<IStorageFile?> PickSaveAsync(string title, string name, string extension, FilePickerFileType type) =>
        StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = name, DefaultExtension = extension,
            FileTypeChoices = [type], ShowOverwritePrompt = true
        });

    private static string LocalPath(IStorageFile file) =>
        file.TryGetLocalPath() ?? throw new IOException("Выберите файл на локальном диске.");

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            var operation = e.Key switch
            {
                Key.O => OpenImageAsync(),
                Key.S => SaveImageAsync(),
                Key.C => CopyImageAsync(),
                _ => null
            };
            if (operation is not null)
            {
                e.Handled = true;
                await operation;
            }
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Key == Key.F11)
            ToggleFullscreen();
        else if (e.Key == Key.F1)
            await ShowHelpAsync();
        else if ((e.Key is Key.D1 or Key.NumPad1) && !LevelBox.IsKeyboardFocusWithin)
            ActualSize();
        else
            return;
        e.Handled = true;
    }

    private void FullscreenClicked(object? sender, RoutedEventArgs e) => ToggleFullscreen();
    private void ToggleFullscreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    private async void HelpClicked(object? sender, RoutedEventArgs e) => await ShowHelpAsync();

    private Task ShowHelpAsync()
    {
        var content = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "Управление", FontWeight = FontWeight.Bold, FontSize = 22 });
        content.Children.Add(new TextBlock
        {
            Text = "Ctrl+O  —  открыть фото\nCtrl+S  —  экспорт выбранного варианта\nCtrl+C  —  копировать вариант\nF11  —  полный экран\n1  —  масштаб 100%\n\nКолесо мыши — масштаб вокруг курсора. Перетаскивание — перемещение. На мини-карте щёлкните по нужной области или перетащите рамку.\n\nСтрелки ← и → в заголовке или ↑ и ↓ в редакторе меняют порядок вариантов. Крестик × удаляет вариант. Процент рядом с размером показывает, насколько файл меньше (−) или больше (+) оригинала.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock { Text = "Запуск из командной строки", FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBox
        {
            Text = "FRAME.exe \"photo.jpg\" \"jpeg25,webp80,png,tiff9\"",
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = "Consolas"
        });
        content.Children.Add(new TextBlock
        {
            Text = "Качество JPEG и WebP — 1–100. Сжатие PNG — 0–9, TIFF ZIP — 1–9. Число можно опустить. Чтобы применить значение, нажмите «ОК» или Enter в числовом поле.",
            TextWrapping = TextWrapping.Wrap
        });
        var close = new Button { Content = "Закрыть", IsDefault = true, IsCancel = true };
        content.Children.Add(close);
        var window = new Window
        {
            Title = "Справка FRAME", Width = 515, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content
        };
        close.Click += (_, _) => window.Close();
        return window.ShowDialog(this);
    }
}
