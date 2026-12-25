using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageSpace.Core;
using Microsoft.Win32;

namespace ImageSpace.Wpf;

public partial class MainWindow : Window
{
    // Блок: Настройки и текущее состояние просмотрщика.
    private const string PointerHint = "Колесо — масштаб; левая кнопка — перемещение; F1 — справка";
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ImageSpace", "settings.json");
    private readonly NeighborPhoto neighbor = new();
    private ViewerSettings settings = new();
    private PhotoFolderList? folder;
    private Photo? photo;
    private BitmapSource? original, bitmap;
    private bool busy, dragging, fullScreen, flipX, flipY;
    private bool fit = true;
    private int quarterTurns;
    private double zoom = 1;
    private Point offset, lastMouse;

    // Блок: Создание окна визуальным конструктором XAML.
    public MainWindow() => InitializeComponent();

    // Блок: При запуске читаем настройки, устанавливаем тему и открываем фото или сеанс.
    public MainWindow(string? path, string? session, bool windowed) : this()
    {
        try { if (File.Exists(SettingsPath)) settings = JsonFile.Load<ViewerSettings>(SettingsPath); }
        catch (Exception) { settings = new ViewerSettings(); }

        ApplyTheme();
        UpdateDetails();
        Loaded += async (_, _) =>
        {
            SetFullScreen(!windowed);
            await Run(async () =>
            {
                if (session is not null) await LoadSession(session, windowed);
                else if (path is not null) await OpenFolder(path);
            });
        };
    }

    // Блок: Общая обработка ошибок и защита от одновременных операций.
    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "ImageSpace"); }
        finally { busy = false; }
    }

    // Блок: Кнопки и клавиатура вызывают одни и те же команды.
    private async void CommandClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string command })
            await Run(() => Command(command));
    }

    private async Task Command(string command)
    {
        switch (command)
        {
            case "open":
                var open = new OpenFileDialog { Filter = "Изображения|*.png;*.jpg;*.jpeg;*.jfif;*.tif;*.tiff;*.heif;*.heic;*.bmp;*.gif;*.webp;*.avif|Все файлы|*.*" };
                if (open.ShowDialog(this) == true) await OpenFolder(open.FileName);
                break;
            case "load":
                var session = new OpenFileDialog { Filter = "Сеанс JSON|*.json" };
                if (session.ShowDialog(this) == true) await LoadSession(session.FileName);
                break;
            case "save": SaveSession(); break;
            case "rename": RenamePhoto(); break;
            case "delete": await DeletePhoto(); break;
            case "first": await GoTo(0); break;
            case "prev": await GoTo((folder?.Index ?? 0) - 1); break;
            case "next": await GoTo((folder?.Index ?? 0) + 1); break;
            case "last": await GoTo((folder?.Count ?? 1) - 1); break;
            case "in": ZoomAt(1.2, Center); break;
            case "out": ZoomAt(1 / 1.2, Center); break;
            case "actual": fit = false; zoom = 1; offset = new Point(); Draw(); break;
            case "fit": fit = true; offset = new Point(); Draw(); break;
            case "right": Turn(1); break;
            case "left": Turn(3); break;
            case "flipX": flipX = !flipX; TransformPhoto(); Draw(); break;
            case "flipY": flipY = !flipY; TransformPhoto(); Draw(); break;
            case "details": Details.Visibility = Details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; break;
            case "screen": SetFullScreen(!fullScreen); break;
            case "theme": settings.DarkTheme = !settings.DarkTheme; ApplyTheme(); JsonFile.Save(SettingsPath, settings); break;
            case "map": OpenMap(); break;
            case "help": ShowHelp(); break;
            case "exit": Close(); break;
        }
    }

    // Блок: Горячие клавиши и их команды.
    private async void KeyPressed(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        string? command = e.Key switch
        {
            Key.O when ctrl => "open", Key.S when ctrl => "save", Key.L when ctrl => "load",
            Key.Left => "prev", Key.Right => "next", Key.Home => "first", Key.End => "last",
            Key.F2 => "rename", Key.Delete => "delete", Key.F1 => "help",
            Key.F11 => "screen", Key.Escape when fullScreen => "screen",
            Key.Add or Key.OemPlus => "in", Key.Subtract or Key.OemMinus => "out",
            Key.D1 or Key.NumPad1 => "actual", Key.F => "fit",
            Key.R when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) => "left",
            Key.R => "right", Key.H => "flipX", Key.V => "flipY",
            Key.I => "details", Key.T => "theme", _ => null
        };
        if (command is null) return;
        e.Handled = true;
        await Run(() => Command(command));
    }

    // Блок: путь к изображению. Создание списка фотографий и переход по нему.
    private async Task OpenFolder(string path)
    {
        folder = new PhotoFolderList(path);
        neighbor.Forget();
        await ShowCurrent(1);
    }

    private async Task GoTo(int index)
    {
        if (folder?.Current is null) return;
        int previous = folder.Index;
        folder.GoTo(index);
        if (previous != folder.Index) await ShowCurrent(Math.Sign(folder.Index - previous));
    }

    // Блок: Загрузка текущего кадра, сообщение об ошибке и подготовка соседнего.
    private async Task ShowCurrent(int direction)
    {
        photo = null; original = null; bitmap = null; Picture.Source = null;
        Hint.Visibility = Visibility.Visible;
        Hint.Text = "Откройте изображение";
        UpdateDetails(); Heading.Text = "ImageSpace"; Status.Text = PointerHint;
        if (folder?.Current is not string path) return;
        Heading.Text = $"{Path.GetFileName(path)}   ·   Файл {folder.Index + 1} из {folder.Count}";
        Hint.Text = "Загрузка изображения…";
        try { Display(await neighbor.OpenAsync(path)); }
        catch (Exception error) { Hint.Text = "Не удалось открыть: " + error.Message; }
        PrepareNeighbor(direction);
    }

    // Блок: Подготовка только одного ближайшего файла.
    private void PrepareNeighbor(int direction = 1) =>
        neighbor.Prepare(folder?.Neighbor(direction) ?? folder?.Neighbor(-direction));

    // Блок: Перенос пикселей из библиотеки в WPF и исправление ориентации EXIF.
    private void Display(Photo value, ViewerState? state = null)
    {
        photo = value;
        PhotoInfo info = value.Info;
        original = BitmapSource.Create(info.Width, info.Height, 96, 96, PixelFormats.Bgra32, null, value.Pixels, info.Width * 4);
        int orientation = info.Orientation;
        original = Transformed(original, orientation switch { 3 => 2, 5 or 6 => 1, 7 or 8 => 3, _ => 0 },
            orientation is 2 or 5 or 7, orientation == 4);
        fit = state?.Fit ?? true;
        zoom = Math.Clamp(state?.Zoom ?? 1, 0.000001, 16);
        offset = new Point(state?.OffsetX ?? 0, state?.OffsetY ?? 0);
        quarterTurns = ((state?.QuarterTurns ?? 0) % 4 + 4) % 4;
        flipX = state?.FlipX ?? false; flipY = state?.FlipY ?? false;
        TransformPhoto();
        Hint.Visibility = Visibility.Collapsed;
        UpdateDetails(); Draw();
    }

    // Блок: Поворот и отражение средствами WPF; исходный файл не изменяется.
    private static BitmapSource Transformed(BitmapSource image, int turns, bool horizontal, bool vertical)
    {
        if (turns != 0) image = new TransformedBitmap(image, new RotateTransform(turns * 90));
        if (horizontal || vertical) image = new TransformedBitmap(image, new ScaleTransform(horizontal ? -1 : 1, vertical ? -1 : 1));
        image.Freeze();
        return image;
    }

    private void TransformPhoto()
    {
        if (original is null) return;
        bitmap = Transformed(original, quarterTurns, flipX, flipY);
        Picture.Source = bitmap;
    }

    private void Turn(int turns)
    {
        if (bitmap is null) return;
        quarterTurns = (quarterTurns + turns) % 4;
        (flipX, flipY) = (flipY, flipX);
        offset = new Point();
        TransformPhoto(); Draw();
    }

    // Блок: Масштаб с учётом размеров окна и плотности пикселей монитора.
    private Point Center => new(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);
    private double BaseWidth => bitmap!.PixelWidth / VisualTreeHelper.GetDpi(Viewport).DpiScaleX;
    private double BaseHeight => bitmap!.PixelHeight / VisualTreeHelper.GetDpi(Viewport).DpiScaleY;
    private double FitScale => bitmap is null ? 1 : Math.Min(1, Math.Min(Viewport.ActualWidth / BaseWidth, Viewport.ActualHeight / BaseHeight));
    private double Scale => fit ? FitScale : zoom;

    // Блок: Увеличение и уменьшение относительно выбранной точки.
    private void ZoomAt(double multiplier, Point point)
    {
        if (bitmap is null || Scale <= 0) return;
        double current = Scale;
        fit = false;
        zoom = Math.Clamp(current * multiplier, Math.Min(0.05, FitScale), 16);
        double ratio = zoom / current;
        offset = new Point(point.X - Center.X - (point.X - Center.X - offset.X) * ratio,
                           point.Y - Center.Y - (point.Y - Center.Y - offset.Y) * ratio);
        Draw();
    }

    // Блок: Размер, положение изображения, ограничение сдвига и заголовок.
    private void Draw()
    {
        if (bitmap is null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        double width = BaseWidth * Scale, height = BaseHeight * Scale;
        double maxX = Math.Max(0, (width - Viewport.ActualWidth) / 2);
        double maxY = Math.Max(0, (height - Viewport.ActualHeight) / 2);
        offset = new Point(Math.Clamp(offset.X, -maxX, maxX), Math.Clamp(offset.Y, -maxY, maxY));
        Picture.Width = width; Picture.Height = height;
        Canvas.SetLeft(Picture, Center.X - width / 2 + offset.X);
        Canvas.SetTop(Picture, Center.Y - height / 2 + offset.Y);
        RenderOptions.SetBitmapScalingMode(Picture, Scale >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        UpdateHeading();
        ShowPixel(Mouse.GetPosition(Viewport));
    }

    // Блок: Управление мышью — колесо, перетаскивание и освобождение захвата.
    private void ViewportChanged(object sender, SizeChangedEventArgs e) => Draw();
    private void Wheel(object sender, MouseWheelEventArgs e) => ZoomAt(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(Viewport));

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (bitmap is null) return;
        dragging = true; lastMouse = e.GetPosition(Viewport);
        Viewport.CaptureMouse(); Viewport.Cursor = Cursors.SizeAll;
    }

    private void MoveMouse(object sender, MouseEventArgs e)
    {
        Point point = e.GetPosition(Viewport);
        if (dragging)
        {
            offset += point - lastMouse; lastMouse = point; Draw();
        }
        else ShowPixel(point);
    }

    private void EndDrag(object sender, MouseButtonEventArgs e) => Viewport.ReleaseMouseCapture();
    private void LostDrag(object sender, MouseEventArgs e) { dragging = false; Viewport.Cursor = Cursors.Arrow; }
    private void LeaveMouse(object sender, MouseEventArgs e) => Status.Text = PointerHint;

    // Блок: Перевод координат мыши в координаты пикселя и чтение BGRA.
    private void ShowPixel(Point point)
    {
        Status.Text = PointerHint;
        if (bitmap is null || Picture.Width <= 0 || Picture.Height <= 0) return;
        if (point.X < 0 || point.Y < 0 || point.X >= Viewport.ActualWidth || point.Y >= Viewport.ActualHeight) return;
        double x = (point.X - Canvas.GetLeft(Picture)) / Picture.Width;
        double y = (point.Y - Canvas.GetTop(Picture)) / Picture.Height;
        if (x < 0 || x >= 1 || y < 0 || y >= 1) return;
        int px = (int)(x * bitmap.PixelWidth), py = (int)(y * bitmap.PixelHeight);
        byte[] color = new byte[4];
        bitmap.CopyPixels(new Int32Rect(px, py, 1, 1), color, 4, 0);
        Status.Text = $"X {px}   Y {py}   ·   RGB {color[2]}, {color[1]}, {color[0]}   ·   #{color[2]:X2}{color[1]:X2}{color[0]:X2}";
    }

    // Блок: Информационная строка и свойства фотографии.
    private void UpdateHeading()
    {
        if (photo is null || folder is null) return;
        PhotoInfo info = photo.Info;
        Heading.Text = $"{info.Name}   ·   {info.Width} × {info.Height} px   ·   {info.FileBytes / 1024d:0.##} КБ   ·   Файл {folder.Index + 1} из {folder.Count}   ·   {Scale * 100:0.#}%";
    }

    private void UpdateDetails()
    {
        PhotoInfo? info = photo?.Info;
        bool gps = info?.Latitude is not null && info?.Longitude is not null;
        MapButton.Visibility = gps ? Visibility.Visible : Visibility.Collapsed;
        Description.Text = info is null ? "Сведения о файле" :
            $"{Path.GetExtension(info.Name)} · {info.Format}\nШирина {info.Width} px · Высота {info.Height} px\nСоздан {info.Created:g} · {info.FileBytes:N0} Б\nСъёмка {info.Taken ?? "—"}\nКамера {info.Camera ?? "—"}\nGPS {(gps ? $"{info.Latitude:F5} / {info.Longitude:F5}" : "в EXIF отсутствует")}";
        BrightnessPath.Data = HistogramGraph(photo?.Histogram.Brightness);
        RedPath.Data = HistogramGraph(photo?.Histogram.Red);
        GreenPath.Data = HistogramGraph(photo?.Histogram.Green);
        BluePath.Data = HistogramGraph(photo?.Histogram.Blue);
    }

    // Блок: Гистограмма — вертикальные линии пропорционально количеству пикселей.
    private static Geometry HistogramGraph(int[]? values)
    {
        if (values is null || values.Max() == 0) return Geometry.Empty;
        double peak = values.Max();
        var graph = new StreamGeometry();
        using (var draw = graph.Open())
            for (int i = 0; i < values.Length; i++)
                if (values[i] > 0)
                {
                    draw.BeginFigure(new Point(i + 0.5, 100), false, false);
                    draw.LineTo(new Point(i + 0.5, 100 - Math.Max(1, 100 * values[i] / peak)), true, false);
                }
        graph.Freeze();
        return graph;
    }

    // Блок: Переименование и удаление в корзину после подтверждения.
    private void RenamePhoto()
    {
        if (folder?.Current is not string path) return;
        string name = Microsoft.VisualBasic.Interaction.InputBox("Введите новое имя без расширения", "Переименовать", Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(name)) return;
        folder.RenameCurrent(name); neighbor.Forget();
        if (photo is not null) photo = photo with { Info = photo.Info with { Name = Path.GetFileName(folder.Current)! } };
        UpdateHeading(); UpdateDetails(); PrepareNeighbor();
    }

    private async Task DeletePhoto()
    {
        if (folder?.Current is not string path) return;
        if (MessageBox.Show(this, $"Переместить «{Path.GetFileName(path)}» в корзину?", "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        folder.DeleteCurrent(); neighbor.Forget(); await ShowCurrent(1);
    }

    // Блок: Сохранение и восстановление фотографий и параметров сеанса в JSON.
    private void SaveSession()
    {
        if (folder?.Current is not string path || photo is null) { MessageBox.Show(this, "Сначала откройте изображение."); return; }
        var dialog = new SaveFileDialog { Filter = "Сеанс JSON|*.json", FileName = "seans.json" };
        if (dialog.ShowDialog(this) != true) return;
        JsonFile.Save(dialog.FileName, new ViewerState
        {
            ImagePath = path, Fit = fit, Zoom = (float)zoom, OffsetX = (float)offset.X, OffsetY = (float)offset.Y,
            QuarterTurns = quarterTurns, FlipX = flipX, FlipY = flipY,
            FullScreen = fullScreen, ShowDetails = Details.Visibility == Visibility.Visible
        });
    }

    private async Task LoadSession(string path, bool windowed = false)
    {
        ViewerState state = JsonFile.Load<ViewerState>(path);
        if (string.IsNullOrWhiteSpace(state.ImagePath)) throw new InvalidDataException("Нет пути к фотографии.");
        var opened = new PhotoFolderList(state.ImagePath);
        Photo loaded = await neighbor.OpenAsync(opened.Current!);
        folder = opened; neighbor.Forget();
        SetFullScreen(state.FullScreen && !windowed);
        Details.Visibility = state.ShowDetails ? Visibility.Visible : Visibility.Collapsed;
        Display(loaded, state); PrepareNeighbor();
    }

    // Блок: Переключение экрана, динамическая тема и открытие карты.
    private void SetFullScreen(bool enabled)
    {
        fullScreen = enabled;
        WindowState = WindowState.Normal;
        WindowStyle = enabled ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = enabled ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = WindowState.Maximized;
    }

    private void ApplyTheme()
    {
        bool dark = settings.DarkTheme;
        string[] names = ["SurfaceBrush", "PanelBrush", "TextBrush", "MutedBrush", "ImageBrush", "LinkBrush", "GridBrush"];
        string[] colors = dark ? ["#202630","#191E27","#EAEFF8","#A6B6CB","#0B0E13","#87CEFA","#333D4C"] :
            ["#F5F8FC","#E7EEF5","#1A222E","#43576E","#D5DFEA","#4169E1","#CFDCE9"];
        for (int i = 0; i < names.Length; i++) Resources[names[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
    }

    private void OpenMap()
    {
        if (photo?.Info.Latitude is not double lat || photo.Info.Longitude is not double lon) return;
        string url = FormattableString.Invariant($"https://www.openstreetmap.org/?mlat={lat:F6}&mlon={lon:F6}#map=16/{lat:F6}/{lon:F6}");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // Блок: Справка по клавишам и параметрам командной строки.
    public static void ShowHelp() => MessageBox.Show("""
        ← / → — предыдущее / следующее; Home / End — первое / последнее
        Колесо и + / − — масштаб; левая кнопка — перемещение
        1 — 100%; F — вписать; R / Shift+R — поворот; H / V — отражение
        F2 — переименовать; Del — удалить; I — сведения; T — тема
        F11 / Esc — полноэкранный режим / выход из него
        Ctrl+O — открыть; Ctrl+S / Ctrl+L — сохранить / загрузить сеанс

        ImageSpace.Wpf.exe "C:\Фото\кадр.jpg"
        ImageSpace.Wpf.exe --file "C:\Фото\кадр.jpg" --windowed
        ImageSpace.Wpf.exe --state "C:\Фото\сеанс.json"
        ImageSpace.Wpf.exe --help
        ImageSpace.Cli.exe --help
        """, "ImageSpace · Справка");
}

