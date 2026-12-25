using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageSpace.Core;

// Блок: Хранит свойства файла и данные снимка, включая размеры, дату съёмки и координаты GPS.
public sealed record PhotoInfo(
    string Name, long FileBytes, string Format, int Width, int Height,
    DateTime Created, DateTime ModifiedUtc, string? Taken, string? Camera,
    double? Latitude, double? Longitude, int Orientation);

// Блок: Хранит вместе свойства снимка, его пиксели и рассчитанную гистограмму.
public sealed record Photo(PhotoInfo Info, byte[] Pixels, Histogram Histogram);

// Блок: Массивы для гистограмм
public sealed class Histogram
{
    public int[] Red { get; } = new int[256];
    public int[] Green { get; } = new int[256];
    public int[] Blue { get; } = new int[256];
    public int[] Brightness { get; } = new int[256];

    // Считает, сколько раз встречается каждое значение R, G, B и яркости. Полностью прозрачные пиксели
    // пропускает.
    public static Histogram CountPixels(byte[] pixels)
    {
        var result = new Histogram();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            // Блок: Пропуск полностью прозрачных пикселей
            if (pixels[i + 3] == 0)
                continue;

            // Блок: Получение значений цветов и расчёт яркости
            int blue = pixels[i];
            int green = pixels[i + 1];
            int red = pixels[i + 2];
            int brightness = (299 * red + 587 * green + 114 * blue + 500) / 1000;

            // Блок: Заполнение массивов гистограммы
            result.Blue[blue]++;
            result.Green[green]++;
            result.Red[red]++;
            result.Brightness[brightness]++;
        }
        return result;
    }
}

public static class PhotoReader
{
    // Блок: Ограничение памяти для открываемых изображений
    private const int ImageLimit = 512 * 1024 * 1024;
    private const int NeighborLimit = 16 * 1024 * 1024;

    // Блок: Загружает изображение для просмотра. Сообщает об ошибке, если пиксели занимают больше 512 МБ.
    public static Photo Open(string path)
    {
        return Read(path, ImageLimit)
            ?? throw new InvalidDataException("Для просмотра изображение должно занимать до 512 МБ после декодирования.");
    }

    // Блок: Читает свойства файла для консольной команды info, не создавая массив пикселей.
    public static PhotoInfo Info(string path)
    {
        using FileStream stream = File.OpenRead(path);
        BitmapDecoder decoder = Decode(stream, path);
        return ReadInfo(path, stream.Length, decoder, decoder.Frames[0]);
    }

    // Заранее читает соседнее изображение в пределах меньшего лимита памяти. При ошибке или превышении лимита
    // Блок: возвращает null.
    public static Photo? Preload(string path)
    {
        try
        {
            if (new FileInfo(path).Length <= NeighborLimit)
                return Read(path, NeighborLimit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or NotSupportedException or COMException or ArgumentException or FormatException)
        {
            
        }
        return null;
    }

    // Блок: Декодирует первый кадр, проверяет размер массива пикселей и собирает фото со свойствами и гистограммой.
    private static Photo? Read(string path, int limit)
    {
        using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        BitmapDecoder decoder = Decode(stream, path);
        BitmapFrame frame = decoder.Frames[0];
        // Блок: Проверка размера массива пикселей
        long byteCount = (long)frame.PixelWidth * frame.PixelHeight * 4;
        if (byteCount > limit)
            return null;

        // Блок: Получение пикселей в формате BGRA32
        var pixels = new byte[(int)byteCount];
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        bitmap.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        // Блок: Создание объекта фотографии с гистограммой
        PhotoInfo info = ReadInfo(path, stream.Length, decoder, frame);
        return new Photo(info, pixels, Histogram.CountPixels(pixels));
    }

    // Выбирает средствами Windows декодер для файла. При отсутствии поддержки HEIF или HEIC добавляет
    // Блок: понятную подсказку.
    private static BitmapDecoder Decode(Stream stream, string path)
    {
        try
        {
            return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        }
        catch (NotSupportedException error) when (Path.GetExtension(path).ToLowerInvariant() is ".heif" or ".heic")
        {
            throw new NotSupportedException(
                "Не удалось открыть HEIF. Проверьте файл и наличие расширения HEIF в Windows. Для HEIC может понадобиться также HEVC.", error);
        }
    }

    // Блок: Собирает размер, формат, даты файла и данные EXIF, когда они доступны.
    private static PhotoInfo ReadInfo(string path, long fileBytes, BitmapDecoder decoder, BitmapFrame frame)
    {
        var file = new FileInfo(path);
        BitmapMetadata? metadata = null;
        try
        {
            metadata = frame.Metadata as BitmapMetadata;
        }
        catch (Exception error) when (error is NotSupportedException or COMException or IOException)
        {
            // Некоторые декодеры Windows не предоставляют метаданные.
        }

        // Блок: Заполнение свойств и данных EXIF
        string format = decoder.CodecInfo?.FriendlyName ?? file.Extension.TrimStart('.').ToUpperInvariant();
        return new PhotoInfo(file.Name, fileBytes, format, frame.PixelWidth, frame.PixelHeight,
            file.CreationTime, file.LastWriteTimeUtc,
            ReadExif(metadata, "exif/{ushort=36867}") as string,
            ReadExif(metadata, "{ushort=272}") as string,
            ReadCoordinate(metadata, "2", "1", "N", "S", 90),
            ReadCoordinate(metadata, "4", "3", "E", "W", 180),
            ReadExif(metadata, "{ushort=274}") is ushort orientation ? orientation : 1);
    }

    // Блок: Ищет одно поле EXIF в нескольких местах, потому что форматы хранят метаданные по-разному.
    private static object? ReadExif(BitmapMetadata? metadata, string tag)
    {
        if (metadata is null)
            return null;

        string[] directories = ["/app1/ifd/", "/ifd/", "/exif/ifd/"];
        foreach (string directory in directories)
        {
            try
            {
                if (metadata.GetQuery(directory + tag) is object value) 
                    return value;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or COMException or IOException)
            {
                // Пробуем расположение EXIF для следующего формата.
            }
        }
        return null;
    }

    // Переводит координату из градусов, минут и секунд в десятичные градусы и учитывает направление по
    // Блок: компасу.
    private static double? ReadCoordinate(BitmapMetadata? metadata, string valueTag, string refTag,
        string positive, string negative, int max)
    {
        if (ReadExif(metadata, "gps/{ushort=" + valueTag + "}") is not ulong[] { Length: 3 } values ||
            ReadExif(metadata, "gps/{ushort=" + refTag + "}") is not string direction)
            return null;

        direction = direction.Trim().TrimEnd('\0');
        if (direction != positive && direction != negative)
            return null;

        // Блок: Перевод координат в десятичные градусы
        double coordinate = Fraction(values[0]) + Fraction(values[1]) / 60 + Fraction(values[2]) / 3600;
        if (!double.IsFinite(coordinate) || coordinate > max)
            return null;

        return direction == negative ? -coordinate : coordinate;
    }

    // Блок: Делит числитель на знаменатель, которые Windows хранит в одной записи EXIF.
    private static double Fraction(ulong packed)
    {
        // WIC хранит числитель в младших 32 битах, знаменатель в старших.
        return (uint)packed / (double)(packed >> 32);
    }
}
