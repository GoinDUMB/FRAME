using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FRAME.App;
using FRAME.Core;
using ImageMagick;

string temporary = Directory.CreateTempSubdirectory("FRAME-checks-").FullName;
try
{
    using var fixture = CreateFixture();
    var sourcePath = Path.Combine(temporary, "образец.png");
    fixture.Write(sourcePath, MagickFormat.Png);

    CheckFormats(temporary, fixture);
    ProbeHeifEncoding(fixture);
    if (args.Length > 2)
        CheckHeif(temporary, Path.GetFullPath(args[2]));
    await CheckEncoding(temporary, sourcePath);
    await CheckState(temporary, sourcePath);
    CheckGeometry();
    CheckLargeAndInvalid(temporary);
    await CheckWindow(args.Length > 0 ? Path.GetFullPath(args[0]) : sourcePath,
        args.Length > 1 ? Path.GetFullPath(args[1]) : null, temporary);
    Console.WriteLine("Все проверки FRAME пройдены.");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}
finally
{
    Directory.Delete(temporary, recursive: true);
}

static MagickImage CreateFixture()
{
    const int width = 768, height = 512;
    byte[] header = System.Text.Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n");
    byte[] pixels = new byte[header.Length + width * height * 3];
    header.CopyTo(pixels, 0);
    var random = new Random(42);
    for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        int index = header.Length + (y * width + x) * 3;
        pixels[index] = (byte)((x + random.Next(64)) % 256);
        pixels[index + 1] = (byte)((y + random.Next(64)) % 256);
        pixels[index + 2] = (byte)((x / 2 + y / 2 + random.Next(64)) % 256);
    }

    return new MagickImage(pixels, MagickFormat.Ppm);
}

static void CheckFormats(string folder, MagickImage fixture)
{
    (MagickFormat Format, string Extension)[] formats =
        [(MagickFormat.Png, "png"), (MagickFormat.Jpeg, "jpg"), (MagickFormat.Tiff, "tiff"),
         (MagickFormat.WebP, "webp")];
    foreach (var (format, extension) in formats)
    {
        var path = Path.Combine(folder, $"fixture.{extension}");
        fixture.Write(path, format);
        using var image = RasterSource.Open(path);
        using var preview = new MagickImage(image.CreateOriginalPreview());
        Require(preview.Width == fixture.Width && preview.Height == fixture.Height, $"Размер изображения {extension}");
        Require(image.Original.Bytes.SequenceEqual(File.ReadAllBytes(path)), $"Исходные байты {extension}");
        Console.WriteLine($"Чтение {extension.ToUpperInvariant()}: {preview.Width}×{preview.Height}");
    }

    using var oriented = fixture.Clone();
    var exif = new ExifProfile();
    exif.SetValue(ExifTag.Orientation, (ushort)6);
    oriented.SetProfile(exif);
    oriented.Orientation = Orientation.RightTop;
    var orientedPath = Path.Combine(folder, "orientation.jpg");
    oriented.Write(orientedPath, MagickFormat.Jpeg);
    using var rotated = RasterSource.Open(orientedPath);
    Require(rotated.Width == fixture.Height && rotated.Height == fixture.Width,
        $"Ориентация EXIF: {rotated.Width}×{rotated.Height}");
}

static void CheckHeif(string folder, string path)
{
    using var heic = RasterSource.Open(path);
    var heifPath = Path.Combine(folder, "sample.heif");
    File.Copy(path, heifPath);
    using var heif = RasterSource.Open(heifPath);
    using var preview = new MagickImage(heif.CreateOriginalPreview());
    var jpeg = heic.Encode(new(OutputFormat.Jpeg, 75));
    Require(heic.Original.Format == "HEIF / HEIC" && preview.Width == heic.Width &&
        preview.Height == heic.Height && jpeg.Size > 0, "Импорт HEIF/HEIC и экспорт в JPEG");
    Console.WriteLine($"Чтение HEIF/HEIC: {heic.Width}×{heic.Height}");
}

static void ProbeHeifEncoding(MagickImage fixture)
{
    foreach (var format in new[] { MagickFormat.Heic, MagickFormat.Heif })
    {
        var support = MagickNET.SupportedFormats.FirstOrDefault(info => info.Format == format);
        try
        {
            using var decoded = new MagickImage(fixture.ToByteArray(format));
            Require(decoded.Format is MagickFormat.Heic or MagickFormat.Heif &&
                decoded.Width == fixture.Width && decoded.Height == fixture.Height, $"Кодирование {format}");
            Console.WriteLine($"Кодирование {format}: подтверждено");
        }
        catch (MagickMissingDelegateErrorException)
        {
            Console.WriteLine($"Кодирование {format}: нет энкодера (SupportsWriting={support?.SupportsWriting})");
        }
    }
}

static async Task CheckEncoding(string folder, string path)
{
    using var source = RasterSource.Open(path);
    foreach (var format in new[] { OutputFormat.Jpeg, OutputFormat.WebP })
    {
        var low = source.Encode(new(format, 25));
        var high = source.Encode(new(format, 90));
        Require(high.Size > low.Size, $"Изменение качества {format}: {high.Size}, {low.Size}");

        var output = Path.Combine(folder, "export." + high.Extension);
        await high.ExportAsync(output);
        Require(new FileInfo(output).Length == high.Size, "Размер экспортированного файла");
        Require((await File.ReadAllBytesAsync(output)).SequenceEqual(high.Bytes), "Экспорт без перекодирования");
        using var reopened = RasterSource.Open(output);
        Require(reopened.Width == source.Width && reopened.Height == source.Height, "Размер после преобразования");

        var expected = 100.0 * (source.Original.Size - high.Size) / source.Original.Size;
        Require(Math.Abs(high.ReductionFrom(source.Original.Size) - expected) < 1e-8, "Процент уменьшения");
        Console.WriteLine($"{format}: Q25 = {low.Size:N0} байт, Q90 = {high.Size:N0} байт");
    }

    var noCompression = source.Encode(new(OutputFormat.Png, 0));
    var maxCompression = source.Encode(new(OutputFormat.Png, 9));
    Require(noCompression.Size > maxCompression.Size, "Степень сжатия PNG");
    using var a = new MagickImage(noCompression.Bytes);
    using var b = new MagickImage(maxCompression.Bytes);
    using var original = new MagickImage(path);
    Require(a.Compare(b, ErrorMetric.Absolute) == 0 && a.Compare(original, ErrorMetric.Absolute) == 0,
        "PNG сохраняет пиксели");
    Console.WriteLine($"PNG: уровень 0 = {noCompression.Size:N0} байт, уровень 9 = {maxCompression.Size:N0} байт");

    var tiffFast = source.Encode(new(OutputFormat.Tiff, 1));
    var tiffDense = source.Encode(new(OutputFormat.Tiff, 9));
    Require(tiffFast.Size > tiffDense.Size, $"Степень ZIP-сжатия TIFF: {tiffFast.Size} и {tiffDense.Size}");
    using var fast = new MagickImage(tiffFast.Bytes);
    using var dense = new MagickImage(tiffDense.Bytes);
    Require(fast.Format == MagickFormat.Tiff && dense.Format == MagickFormat.Tiff &&
        fast.Compression == CompressionMethod.Zip && dense.Compression == CompressionMethod.Zip,
        "Формат TIFF и метод ZIP");
    Require(fast.Compare(original, ErrorMetric.Absolute) == 0 && dense.Compare(original, ErrorMetric.Absolute) == 0,
        "ZIP-сжатие TIFF сохраняет пиксели");
    using var tiffPreview = new MagickImage(RasterSource.CreateTiffPreview(tiffDense));
    Require(tiffPreview.Compare(original, ErrorMetric.Absolute) == 0, "Просмотр из закодированного TIFF");
    var tiffPath = Path.Combine(folder, "export.tiff");
    await tiffDense.ExportAsync(tiffPath);
    Require(new FileInfo(tiffPath).Length == tiffDense.Size &&
        (await File.ReadAllBytesAsync(tiffPath)).SequenceEqual(tiffDense.Bytes), "Побайтовый экспорт TIFF");
    using var reopenedTiff = RasterSource.Open(tiffPath);
    Require(reopenedTiff.Width == source.Width && reopenedTiff.Height == source.Height, "Импорт экспортированного TIFF");
    Console.WriteLine($"TIFF ZIP: уровень 1 = {tiffFast.Size:N0} байт, уровень 9 = {tiffDense.Size:N0} байт");
}

static async Task CheckState(string folder, string path)
{
    var parsed = VariantSettings.ParseModes("jpeg25,JPEG50, webp80,png,png0,tiff,TIFF9");
    Require(parsed.Select(mode => mode.Level).SequenceEqual(new[] { 25, 50, 80, 6, 0, 6, 9 }) &&
        parsed[^1].Format == OutputFormat.Tiff, "Параметры CLI");
    Reject(() => VariantSettings.ParseModes("jpeg0"));
    Reject(() => VariantSettings.ParseModes("avif50"));
    Reject(() => VariantSettings.ParseModes("tiff0"));
    Reject(() => VariantSettings.ParseModes("tiff10"));
    var state = new ComparisonState(path, [parsed[3], parsed[0], parsed[6], parsed[2]], new(1.75, 39, -24, 270, false));
    var statePath = Path.Combine(folder, "сеанс.json");
    await state.SaveAsync(statePath);
    var loaded = await ComparisonState.LoadAsync(statePath);
    Require(loaded.SourcePath == state.SourcePath && loaded.View == state.View &&
        loaded.Variants.SequenceEqual(state.Variants), "Восстановление порядка, параметров и позиции из JSON");
    Console.WriteLine("Порядок, параметры CLI и JSON проверены");
}

static void CheckGeometry()
{
    var offset = new ImagePoint(65, -37);
    foreach (int angle in new[] { 0, 90, 180, 270 })
    {
        var view = new ViewState(1, 10, 20, angle, false);
        var anchor = view.FromScreen(offset, 1.5);
        var zoomed = view.ZoomAt(offset, 1.3, 1.5);
        var actual = zoomed.FromScreen(offset, 1.5);
        Require(Math.Abs(anchor.X - actual.X) + Math.Abs(anchor.Y - actual.Y) < 1e-8, "Зум вокруг курсора");
        Require(ViewState.Rotate(ViewState.Rotate(offset, angle), -angle) == offset, "Обратимый поворот мини-карты");
    }

    Require(ViewState.Initial.FitZoom(1000, 500, 400, 200, 2) == 0.8, "Масштаб с учётом DPI");
    Require(ViewState.Initial.Turn(90).FitZoom(1000, 500, 400, 200, 2) == 0.4, "Вписывание после поворота");
}

static void CheckLargeAndInvalid(string folder)
{
    var path = Path.Combine(folder, "large.jpg");
    using (var fixture = new MagickImage(MagickColors.SteelBlue, 6000, 4000))
        fixture.Write(path, MagickFormat.Jpeg);
    using (var source = RasterSource.Open(path))
    {
        var encoded = source.Encode(new(OutputFormat.WebP, 80));
        var output = new MagickImageInfo(encoded.Bytes);
        Require(output.Width == 6000 && output.Height == 4000, "Обработка 24 Мп");
    }

    var corrupt = Path.Combine(folder, "corrupt.jpg");
    File.WriteAllBytes(corrupt, [255, 216, 255, 224, 0]);
    Reject(() => RasterSource.Open(corrupt).Dispose());
    File.WriteAllText(corrupt, "это не изображение");
    Reject(() => RasterSource.Open(corrupt).Dispose());
    Console.WriteLine("6000×4000, повреждённый JPEG и неподдерживаемый файл проверены");
}

static async Task CheckWindow(string path, string? screenshot, string folder)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    using var session = HeadlessUnitTestSession.StartNew(typeof(CheckApplication));
    await session.Dispatch(async () =>
    {
        var window = new MainWindow([path, "jpeg25,webp80,tiff1"]);
        Require(window.WindowState == WindowState.FullScreen, "Полноэкранное состояние при запуске");
        window.WindowState = WindowState.Normal;
        window.Width = 1280;
        window.Height = 820;
        window.Show();
        var variants = window.FindControl<ListBox>("VariantList")!;
        var gallery = window.FindControl<Grid>("Gallery")!;
        var map = window.FindControl<MiniMap>("Navigator")!;
        var status = window.FindControl<TextBlock>("StatusLabel")!;
        await Until(() => variants.ItemCount == 4 && window.FindControl<Button>("AddButton")!.IsEnabled,
            () => "Старт из CLI. " + status.Text);
        Require(gallery.ColumnDefinitions.Count == 2 && gallery.RowDefinitions.Count == 2, "Сетка 2×2");
        Require(map.View.Zoom == 1, "Масштаб 100% при загрузке");
        Button[] Actions(int index) => gallery.Children[index].GetLogicalDescendants().OfType<Button>().ToArray();
        TextBlock SizeLabel(int index) => gallery.Children[index].GetLogicalDescendants().OfType<TextBlock>()
            .Single(label => label.Text?.Contains(" · размер ") == true);
        Require(Actions(0).Length == 0 && !Actions(1)[0].IsEnabled && !Actions(3)[1].IsEnabled,
            "Оригинал без кнопок и границы перестановки");
        Require(Actions(2).All(button => ToolTip.GetTip(button) is string { Length: > 0 }) &&
            ToolTip.GetTip(SizeLabel(1))?.ToString()?.Contains("относительно оригинала") == true,
            "Подсказки кнопок и изменения размера");
        var webp = variants.Items[2];
        Actions(2)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(variants.SelectedIndex == 1 && Equals(variants.Items[1], webp), "Сдвиг невыбранной панели влево");
        Actions(1)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(variants.SelectedIndex == 2 && Equals(variants.Items[2], webp), "Сдвиг панели вправо");
        foreach (var name in new[] { "EarlierButton", "LaterButton", "RemoveButton", "LeftButton", "RightButton",
                     "FullscreenButton", "ResetButton", "HelpButton" })
            Require(ToolTip.GetTip(window.FindControl<Button>(name)!) is string { Length: > 0 }, $"Подсказка {name}");

        variants.SelectedIndex = 1;
        var number = window.FindControl<NumericUpDown>("LevelBox")!;
        var slider = window.FindControl<Slider>("LevelSlider")!;
        Require(slider.Minimum == 1 && slider.Maximum == 100 && slider.Value == 25, "Диапазон качества JPEG");
        var originalCard = gallery.Children[1];
        slider.Value = 33;
        slider.Value = 42;
        Require(number.Value == 42, "Ползунок обновляет числовое поле");
        number.Value = 50;
        await WaitLayout();
        Require(slider.Value == 50 && ReferenceEquals(gallery.Children[1], originalCard) &&
            variants.Items[1]?.ToString()?.Contains("25") == true, "Черновое значение без перекодирования");
        Click(window, "ApplyButton");
        await Until(() => variants.Items[1]?.ToString()?.Contains("50") == true, () => "Пересчёт JPEG. " + status.Text);

        Click(window, "LaterButton");
        Require(variants.SelectedIndex == 2 && variants.Items[2]?.ToString()?.Contains("JPEG") == true, "Перестановка");
        Click(window, "AddButton");
        await Until(() => variants.ItemCount == 5, () => "Добавление. " + status.Text);
        window.FindControl<ComboBox>("FormatBox")!.SelectedIndex = (int)OutputFormat.Png;
        await Until(() => variants.Items[4]?.ToString()?.StartsWith("PNG") == true, () => "Выбор PNG. " + status.Text);
        Require(slider.Minimum == 0 && slider.Maximum == 9 && number.Value == 6, "Диапазон сжатия PNG");
        Click(window, "RemoveButton");
        Require(variants.ItemCount == 4 && variants.Items[0]?.ToString()?.StartsWith("Оригинал") == true, "Удаление");
        Require(slider.Minimum == 1 && slider.Maximum == 9 && slider.Value == 1, "Диапазон ZIP-сжатия TIFF из CLI");
        slider.Value = 9;
        Click(window, "ApplyButton");
        await Until(() => variants.Items[3]?.ToString()?.Contains("ZIP 9") == true,
            () => "Пересчёт TIFF. " + status.Text);

        await WaitLayout();
        var panes = gallery.Children.OfType<Border>().Select(card =>
            ((Grid)card.Child!).Children.OfType<ImagePane>().Single()).ToArray();
        var point = panes[1].TranslatePoint(new Point(panes[1].Bounds.Width / 2, panes[1].Bounds.Height / 2), window)!.Value;
        window.MouseWheel(point, new Vector(0, 2), RawInputModifiers.None);
        Require(map.View.Zoom > 1 && panes.All(pane => pane.View == map.View), "Синхронный зум");
        Drag(window, point, point + new Vector(35, 22));
        Require(map.View.Center != new ImagePoint() && panes.All(pane => pane.View == map.View), "Синхронное перемещение");

        Click(window, "RightButton");
        Require(map.View.Angle == 90 && panes.All(pane => pane.View == map.View), "Синхронный поворот вправо");
        var oldCenter = map.View.Center;
        var midpoint = map.TranslatePoint(new Point(map.Bounds.Width / 2, map.Bounds.Height / 2), window)!.Value;
        Drag(window, midpoint, midpoint + new Vector(8, 10));
        Require(map.View.Center != oldCenter && panes.All(pane => pane.View == map.View), "Перетаскивание мини-карты после поворота");

        Click(window, "ResetButton");
        Click(window, "RightButton");
        window.MouseWheel(point, new Vector(0, 25), RawInputModifiers.None);
        Require(map.View.Zoom == 32, "Большое увеличение");
        Drag(window, midpoint, midpoint + new Vector(8, 10));
        double mapScale = Math.Min((map.Bounds.Width - 12) / panes[0].Bitmap.PixelSize.Height,
            (map.Bounds.Height - 12) / panes[0].Bitmap.PixelSize.Width);
        var expectedCenter = ViewState.Rotate(new ImagePoint(8 / mapScale, 10 / mapScale), -90);
        Require(Math.Abs(map.View.CenterX - expectedCenter.X) + Math.Abs(map.View.CenterY - expectedCenter.Y) < 1e-8 &&
            panes.All(pane => pane.View == map.View), "Точный захват малой рамки после поворота");

        variants.SelectedIndex = 3;
        window.FindControl<Button>("CopyButton")!.Focus();
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        await Until(() => status.Text == "Вариант скопирован", () => "Копирование. " + status.Text);
        var clipboard = window.Clipboard!;
        using var copied = await clipboard.TryGetDataAsync();
        Require(copied is not null && copied.Formats.Contains(DataFormat.Bitmap), "Изображение в буфере");
        var bytes = await copied!.TryGetValueAsync(DataFormat.CreateBytesApplicationFormat("frame-encoded"));
        Require(bytes is { Length: > 0 }, "Закодированные байты в буфере");
        var tiffLabel = SizeLabel(3);
        long sourceSize = new FileInfo(path).Length;
        double change = 100.0 * (bytes!.LongLength - sourceSize) / sourceSize;
        string percent = change.ToString("+0.0;−0.0;0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        Require(tiffLabel.Text!.EndsWith($" · размер {percent}%"), "Изменение относительно размера оригинала");
        using var decodedTiff = new MagickImage(bytes!);
        var clipboardBitmap = await copied!.TryGetValueAsync(DataFormat.Bitmap);
        Require(decodedTiff.Format == MagickFormat.Tiff && clipboardBitmap?.PixelSize == panes[3].Bitmap.PixelSize &&
            ToolTip.GetTip(tiffLabel)?.ToString()?.Contains($"{bytes!.LongLength:N0} байт") == true,
            "Буфер и отображаемый размер закодированного TIFF");

        Click(window, "LeftButton");
        Require(map.View.Angle == 0, "Поворот влево");
        Click(window, "FitButton");
        Require(map.View.Fit && map.View.Center == new ImagePoint(), "Режим вписывания");
        window.FindControl<Button>("ActualButton")!.Focus();
        window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.None);
        Require(map.View.Zoom == 1 && !map.View.Fit, "Возврат к 100%");
        Click(window, "ResetButton");
        Require(map.View == ViewState.Initial, "Сброс навигации");

        if (screenshot is not null)
        {
            Click(window, "FitButton");
            await WaitLayout();
            using var frame = window.CaptureRenderedFrame();
            Require(frame is not null, "Кадр интерфейса");
            frame!.Save(screenshot);
        }

        variants.SelectedIndex = 3;
        Actions(1)[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(variants.SelectedIndex == 2 && variants.Items[2]?.ToString()?.StartsWith("TIFF") == true &&
            gallery.Children.Count == 3, "Удаление другой панели сохраняет выбор");
        Actions(2)[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(Actions(1).Take(2).All(button => !button.IsEnabled), "Единственный вариант нельзя перемещать");
        Actions(1)[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(gallery.Children.Count == 1 && variants.SelectedIndex == 0 &&
            variants.Items[0]?.ToString()?.StartsWith("Оригинал") == true && gallery.ColumnDefinitions.Count == 1,
            "После удаления всех вариантов остаётся оригинал");
        Console.WriteLine("Кнопки заголовков, границы списка, подсказки и процент изменения размера проверены");

        var expectedView = new ViewState(1.7, 28, -30, 270, false);
        var statePath = Path.Combine(folder, "ui-session.json");
        await new ComparisonState(path, [new(OutputFormat.Tiff, 4)], expectedView).SaveAsync(statePath);
        var state = await ComparisonState.LoadAsync(statePath);
        await window.LoadComparisonAsync(state.SourcePath, state.Variants, state.View);
        await WaitLayout();
        Require(map.View == expectedView && gallery.ColumnDefinitions.Count == 2 && gallery.RowDefinitions.Count == 1
            && variants.Items[1]?.ToString()?.Contains("ZIP 4") == true, "Восстановление TIFF из JSON и сетка 1×2");

        window.FindControl<Button>("HelpButton")!.Focus();
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        var help = window.OwnedWindows.OfType<Window>().SingleOrDefault(child => child.Title == "Справка FRAME");
        Require(help is not null, "Открытие справки клавишей F1");
        help!.Close();
        window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
        Require(window.WindowState == WindowState.FullScreen, "Переключение полного экрана по F11");
        window.Close();
        return true;
    }, timeout.Token);
    Console.WriteLine("Интерфейс, синхронизация, мини-карта, буфер и восстановление проверены через Avalonia Headless");
}

static void Click(Window window, string name) =>
    window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

static void Drag(Window window, Point from, Point to)
{
    window.MouseMove(from, RawInputModifiers.None);
    window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
    window.MouseMove(to, RawInputModifiers.LeftMouseButton);
    window.MouseUp(to, MouseButton.Left, RawInputModifiers.LeftMouseButton);
}

static async Task WaitLayout() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

static async Task Until(Func<bool> condition, Func<string> context)
{
    for (int attempt = 0; attempt < 400; attempt++)
    {
        if (condition())
            return;
        await Task.Delay(25);
    }
    throw new InvalidOperationException(context());
}

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException("Проверка завершилась ошибкой: " + description);
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("Ожидалась ошибка входных данных.");
}

public static class CheckApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<FrameApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
