using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FRAME.Core;

namespace FRAME.App;

public partial class MainWindow : Window
{
    private static readonly IBrush Accent = Brush.Parse("#F1C876");
    private static readonly IBrush Muted = Brush.Parse("#B0B0B6");
    private static readonly IBrush TileHeader = Brush.Parse("#232428");
    private readonly List<Tile> _tiles = [];
    private readonly List<ImagePane> _panes = [];
    private readonly List<Border> _cards = [];
    private VariantSettings[] _settings = VariantSettings.Defaults();
    private RasterSource? _source;
    private Bitmap? _clipboardBitmap;
    private Tile? _editorTile;
    private ViewState _view = ViewState.Initial;
    private int _selected;
    private bool _busy;
    private bool _updatingControls;

    private sealed record Tile(VariantSettings? Settings, EncodedImage Encoded, Bitmap Bitmap) : IDisposable
    {
        public void Dispose() => Bitmap.Dispose();
    }

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        FormatBox.ItemsSource = Enum.GetValues<OutputFormat>().Select(format => VariantSettings.Default(format).FormatName).ToArray();
        GalleryHost.SizeChanged += (_, _) => LayoutGallery();
        ScalingChanged += (_, _) => UpdateView(_view);
        Navigator.Moved += center => UpdateView(_view.MoveTo(center));
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        LevelSlider.ValueChanged += (_, _) =>
        {
            if (!_updatingControls)
                LevelBox.Value = (decimal)Math.Round(LevelSlider.Value);
        };
        LevelBox.ValueChanged += (_, _) =>
        {
            if (!_updatingControls && LevelBox.Value is decimal level)
                LevelSlider.Value = (double)Math.Round(level);
        };
        LevelBox.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ApplyAsync();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Opened += async (_, _) =>
        {
            if (args.Length == 0)
                return;
            await RunAsync("Загрузка изображения…", async () =>
            {
                if (args.Length > 2)
                    throw new InvalidDataException("Укажите путь к изображению и список режимов. Подробности в справке F1.");
                var settings = args.Length == 2 ? VariantSettings.ParseModes(args[1]) : _settings;
                await LoadComparisonAsync(args[0], settings, ViewState.Initial);
            });
        };
        RefreshControls();
    }

    private async Task RunAsync(string status, Func<Task> operation)
    {
        if (_busy)
            return;
        _busy = true;
        SetStatus(status);
        RefreshControls();
        try
        {
            await operation();
            if (StatusLabel.Text == status)
                SetStatus("Готово");
        }
        catch (Exception exception)
        {
            SetStatus("Ошибка · " + exception.Message);
        }
        finally
        {
            _busy = false;
            RefreshControls();
        }
    }

    private void SetStatus(string message)
    {
        StatusLabel.Text = message;
        StatusLabel.Foreground = message.StartsWith("Ошибка", StringComparison.Ordinal) ? Accent : Muted;
        ToolTip.SetTip(StatusLabel, message);
    }

    internal async Task LoadComparisonAsync(string path, VariantSettings[] settings, ViewState view)
    {
        var (source, tiles) = await Task.Run(() =>
        {
            var source = RasterSource.Open(path);
            var result = new List<Tile>();
            try
            {
                result.Add(new Tile(null, source.Original, ReadBitmap(source.CreateOriginalPreview())));
                foreach (var setting in settings)
                    result.Add(CreateTile(source, setting));

                return (source, result);
            }
            catch
            {
                foreach (var tile in result)
                    tile.Dispose();
                source.Dispose();
                throw;
            }
        });

        var oldTiles = _tiles.ToArray();
        var oldSource = _source;
        _source = source;
        _settings = settings;
        _tiles.Clear();
        _tiles.AddRange(tiles);
        _selected = 0;
        _view = view;
        Navigator.Bitmap = _tiles[0].Bitmap;
        FileLabel.Text = $"{Path.GetFileName(source.Path)}  ·  {source.Width} × {source.Height} пикс.";
        ToolTip.SetTip(FileLabel, source.Path);
        GalleryScroll.Offset = new Vector();
        RebuildGallery();
        foreach (var tile in oldTiles)
            tile.Dispose();
        oldSource?.Dispose();
        SetStatus("Изображение загружено");
    }

    private static Tile CreateTile(RasterSource source, VariantSettings settings)
    {
        var encoded = source.Encode(settings);
        return new Tile(settings, encoded, ReadVariantBitmap(settings, encoded));
    }

    private static Bitmap ReadVariantBitmap(VariantSettings settings, EncodedImage image) =>
        ReadBitmap(settings.Format == OutputFormat.Tiff ? RasterSource.CreateTiffPreview(image) : image.Bytes);

    private static Bitmap ReadBitmap(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return new Bitmap(stream);
    }

    private async void AddClicked(object? sender, RoutedEventArgs e)
    {
        if (_source is not { } source)
            return;

        await RunAsync("Создание варианта…", async () =>
        {
            var settings = VariantSettings.Default(OutputFormat.Jpeg);
            var tile = await Task.Run(() => CreateTile(source, settings));
            _tiles.Add(tile);
            _selected = _tiles.Count - 1;
            RefreshVariants();
        });
    }

    private async void FormatSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingControls || _selected <= 0 || FormatBox.SelectedIndex < 0)
            return;
        var format = (OutputFormat)FormatBox.SelectedIndex;
        if (_tiles[_selected].Settings?.Format != format)
            await ReplaceAsync(VariantSettings.Default(format));
    }

    private async void ApplyClicked(object? sender, RoutedEventArgs e) => await ApplyAsync();

    private Task ApplyAsync()
    {
        if (_selected <= 0 || _tiles[_selected].Settings is not { } current || LevelBox.Value is not decimal level)
            return Task.CompletedTask;
        var edited = current with { Level = (int)Math.Round(level) };
        return edited == current ? Task.CompletedTask : ReplaceAsync(edited);
    }

    private Task ReplaceAsync(VariantSettings settings)
    {
        if (_source is not { } source)
            return Task.CompletedTask;
        int index = _selected;
        return RunAsync("Пересчёт сжатия…", async () =>
        {
            var tile = await Task.Run(() => CreateTile(source, settings));
            var old = _tiles[index];
            _tiles[index] = tile;
            RefreshVariants(bringIntoView: false);
            old.Dispose();
        });
    }

    private void RemoveClicked(object? sender, RoutedEventArgs e) => RemoveVariant(_selected);

    private void RemoveVariant(int index)
    {
        if (_busy || index <= 0 || index >= _tiles.Count)
            return;
        var old = _tiles[index];
        bool removedSelection = index == _selected;
        _tiles.RemoveAt(index);
        if (index < _selected || _selected == _tiles.Count)
            _selected--;
        RefreshVariants(bringIntoView: removedSelection);
        old.Dispose();
    }

    private void EarlierClicked(object? sender, RoutedEventArgs e) => MoveVariant(_selected, -1);
    private void LaterClicked(object? sender, RoutedEventArgs e) => MoveVariant(_selected, 1);

    private void MoveVariant(int index, int delta)
    {
        int target = index + delta;
        if (_busy || index <= 0 || index >= _tiles.Count || target <= 0 || target >= _tiles.Count)
            return;
        (_tiles[index], _tiles[target]) = (_tiles[target], _tiles[index]);
        _selected = target;
        RefreshVariants();
    }

    private void RefreshVariants(bool bringIntoView = true)
    {
        _settings = _tiles.Skip(1).Select(tile => tile.Settings!).ToArray();
        RebuildGallery();
        if (bringIntoView)
            BringSelectionIntoView();
    }

    private void RefreshControls()
    {
        _updatingControls = true;
        try
        {
            bool hasSource = _source is not null;
            OpenButton.IsEnabled = !_busy;
            AddButton.IsEnabled = hasSource && !_busy;
            SaveImageButton.IsEnabled = CopyButton.IsEnabled = SaveStateItem.IsEnabled = hasSource && !_busy;
            VariantList.IsEnabled = !_busy;
            ViewTools.IsEnabled = hasSource;
            EmptyState.IsVisible = !hasSource;

            var tile = _selected > 0 ? _tiles[_selected] : null;
            var setting = tile?.Settings;
            Editor.IsVisible = setting is not null;
            Editor.IsEnabled = !_busy;
            if (setting is null)
            {
                _editorTile = null;
                return;
            }

            FormatBox.SelectedIndex = (int)setting.Format;
            if (!ReferenceEquals(_editorTile, tile))
            {
                _editorTile = tile;
                LevelBox.Minimum = setting.Minimum;
                LevelBox.Maximum = setting.Maximum;
                LevelBox.Value = setting.Level;
                LevelSlider.Minimum = setting.Minimum;
                LevelSlider.Maximum = setting.Maximum;
                LevelSlider.Value = setting.Level;
                LevelLabel.Text = setting.ParameterName;
            }
            EarlierButton.IsEnabled = _selected > 1;
            LaterButton.IsEnabled = _selected < _tiles.Count - 1;
        }
        finally
        {
            _updatingControls = false;
        }
    }

    private void RebuildGallery()
    {
        Gallery.Children.Clear();
        _panes.Clear();
        _cards.Clear();

        for (int index = 0; index < _tiles.Count; index++)
        {
            var tile = _tiles[index];
            int selected = index;
            var pane = new ImagePane { Bitmap = tile.Bitmap, View = _view, ClipToBounds = true };
            pane.Activated += () => SelectVariant(selected);
            pane.Zoomed += (point, multiplier) => UpdateView(_view.ZoomAt(point, multiplier, RenderScaling));
            pane.Panned += delta => UpdateView(_view.Pan(delta, RenderScaling));
            pane.SizeChanged += (_, _) =>
            {
                if (selected == _selected)
                    UpdateView(_view);
            };
            _panes.Add(pane);

            var headerBox = new Border { Background = TileHeader, Child = CreateHeader(index) };
            headerBox.PointerPressed += (_, _) => SelectVariant(selected);
            var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { headerBox, pane } };
            Grid.SetRow(pane, 1);
            var card = new Border { BorderThickness = new Thickness(1), Child = grid };
            Gallery.Children.Add(card);
            _cards.Add(card);
        }

        _updatingControls = true;
        VariantList.ItemsSource = _tiles.Select(TileTitle).ToArray();
        VariantList.SelectedIndex = _tiles.Count > 0 ? _selected : -1;
        _updatingControls = false;
        SelectVariant(_selected, force: true);
        LayoutGallery();
        UpdateView(_view);
    }

    private Grid CreateHeader(int index)
    {
        var tile = _tiles[index];
        var title = new TextBlock
        {
            Text = TileTitle(tile), FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var metadata = new TextBlock
        {
            Text = TileSize(tile), Foreground = Muted, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), RowDefinitions = new RowDefinitions("33,Auto"),
            Margin = new Thickness(9, 0, 6, 0), ColumnSpacing = 6, Children = { title, metadata }
        };
        Grid.SetColumn(metadata, 1);
        string bytes = $"{title.Text} · {tile.Encoded.Size:N0} байт";
        ToolTip.SetTip(title, bytes);
        ToolTip.SetTip(metadata, index == 0 ? bytes :
            bytes + "\nПроцент показывает изменение объёма файла относительно оригинала.");

        if (index > 0)
        {
            var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 3,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            actions.Children.Add(HeaderButton("←", "Переместить вариант влево", () => MoveVariant(index, -1), index > 1));
            actions.Children.Add(HeaderButton("→", "Переместить вариант вправо", () => MoveVariant(index, 1), index < _tiles.Count - 1));
            actions.Children.Add(HeaderButton("×", "Удалить вариант", () => RemoveVariant(index)));
            Grid.SetColumn(actions, 2);
            header.Children.Add(actions);
        }

        header.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 450;
            Grid.SetRow(metadata, narrow ? 1 : 0);
            Grid.SetColumn(metadata, narrow ? 0 : 1);
            Grid.SetColumnSpan(metadata, narrow ? 3 : 1);
            metadata.Margin = narrow ? new Thickness(0, 0, 0, 5) : default;
        };
        return header;
    }

    private static Button HeaderButton(string icon, string tip, Action action, bool enabled = true)
    {
        var button = new Button { Content = icon, Classes = { "tileAction" }, IsEnabled = enabled };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    private static string TileTitle(Tile tile)
    {
        if (tile.Settings is not { } settings)
            return $"Оригинал · {tile.Encoded.Format}";
        var parameter = settings.Format == OutputFormat.Tiff ? "ZIP" : settings.ParameterName.ToLowerInvariant();
        return $"{settings.FormatName} · {parameter} {settings.Level}";
    }

    private string TileSize(Tile tile)
    {
        double bytes = tile.Encoded.Size;
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        string size = bytes >= 1024 * 1024
            ? (bytes / (1024 * 1024)).ToString("0.00", culture) + " МБ"
            : (bytes / 1024).ToString("0.0", culture) + " КБ";
        if (tile.Settings is null)
            return size;

        double change = -tile.Encoded.ReductionFrom(_tiles[0].Encoded.Size);
        return $"{size} · размер {change.ToString("+0.0;−0.0;0", culture)}%";
    }

    private void LayoutGallery()
    {
        if (_cards.Count == 0 || _source is null || GalleryHost.Bounds.Width <= 0)
            return;

        int count = _cards.Count;
        double width = GalleryHost.Bounds.Width;
        double height = GalleryHost.Bounds.Height;
        int maxColumns = Math.Clamp((int)(width / 230), 1, count);
        int columns = count switch
        {
            2 => 2,
            4 => 2,
            _ => Enumerable.Range(1, maxColumns).MaxBy(candidate =>
            {
                int rows = (count + candidate - 1) / candidate;
                double cellWidth = width / candidate;
                double cellHeight = Math.Max(158, height / rows) - 35;
                double scale = Math.Min(cellWidth / _source.Width, cellHeight / _source.Height);
                double occupied = (double)count / (rows * candidate);
                double scrolling = Math.Min(1, height / (158 * rows));
                return scale * Math.Sqrt(occupied) * scrolling;
            })
        };

        int rowCount = (count + columns - 1) / columns;
        Gallery.Height = Math.Max(158 * rowCount, height);
        if (Gallery.ColumnDefinitions.Count != columns)
            Gallery.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", columns)));
        if (Gallery.RowDefinitions.Count != rowCount)
            Gallery.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("*", rowCount)));
        for (int index = 0; index < count; index++)
        {
            Grid.SetColumn(_cards[index], index % columns);
            Grid.SetRow(_cards[index], index / columns);
        }
    }

    private void VariantSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingControls || VariantList.SelectedIndex < 0)
            return;
        SelectVariant(VariantList.SelectedIndex);
        BringSelectionIntoView();
    }

    private void BringSelectionIntoView() => Dispatcher.UIThread.Post(() =>
    {
        if (_selected < _cards.Count)
            _cards[_selected].BringIntoView();
    }, DispatcherPriority.Background);

    private void SelectVariant(int index, bool force = false)
    {
        if (index >= _tiles.Count || (!force && (_busy || index == _selected)))
            return;
        _selected = index;
        _updatingControls = true;
        VariantList.SelectedIndex = index;
        _updatingControls = false;
        for (int i = 0; i < _cards.Count; i++)
            _cards[i].BorderBrush = i == index ? Accent : Brushes.Transparent;
        RefreshControls();
        UpdateView(_view);
    }

    private void UpdateView(ViewState view)
    {
        if (_source is null)
            return;

        var pane = _panes.Count > 0 ? _panes[_selected].Bounds.Size : default;
        if (view.Fit && pane.Width > 0 && pane.Height > 0)
        {
            double zoom = view.FitZoom(_source.Width, _source.Height, pane.Width, pane.Height, RenderScaling);
            view = view with { Zoom = zoom, CenterX = 0, CenterY = 0 };
        }
        _view = view.ClampCenter(_source.Width, _source.Height);
        foreach (var target in _panes)
        {
            target.View = _view;
            target.InvalidateVisual();
        }
        Navigator.View = _view;
        Navigator.PaneSize = pane;
        Navigator.DisplayScale = RenderScaling;
        Navigator.InvalidateVisual();
        ViewLabel.Text = $"Масштаб {_view.Zoom * 100:0.#}%   ·   Поворот {_view.Angle}°";
    }

    private void FitClicked(object? sender, RoutedEventArgs e) => UpdateView(_view with { Fit = true });
    private void ActualClicked(object? sender, RoutedEventArgs e) => ActualSize();
    private void ActualSize() => UpdateView(_view with { Zoom = 1, Fit = false });
    private void RotateLeftClicked(object? sender, RoutedEventArgs e) => UpdateView(_view.Turn(-90));
    private void RotateRightClicked(object? sender, RoutedEventArgs e) => UpdateView(_view.Turn(90));
    private void ResetClicked(object? sender, RoutedEventArgs e) => UpdateView(ViewState.Initial);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        e.Cancel = _busy;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (var tile in _tiles)
            tile.Dispose();
        _clipboardBitmap?.Dispose();
        _source?.Dispose();
        base.OnClosed(e);
    }
}
