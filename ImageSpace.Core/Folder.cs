using Microsoft.VisualBasic.FileIO;
using System.Text.Json;

namespace ImageSpace.Core;

public sealed class PhotoFolderList
{
    // управление фото, предварительная загрузка.
    // Блок: Поддерживаемые форматы изображений
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".tif", ".tiff", ".bmp", ".gif",
        ".heif", ".heic", ".webp", ".avif"
    };

    // Блок: Хранение списка и текущей фотографии
    private readonly List<string> files;

    public int Index { get; private set; }
    public int Count => files.Count;
    public string? Current => Count == 0 ? null : files[Index];

    // Блок: нужен чтобы рограмма открывала выбранное фото. Проверяет начальный файл, собирает список изображений в его папке и находит номер начального файла.
    public PhotoFolderList(string firstFile)
    {
        firstFile = Path.GetFullPath(firstFile);
        if (!File.Exists(firstFile))
            throw new FileNotFoundException("Файл изображения не найден.", firstFile);
        if (!Extensions.Contains(Path.GetExtension(firstFile)))
            throw new NotSupportedException("Это расширение не входит в список форматов.");

        files = Scan(Path.GetDirectoryName(firstFile)!).ToList();
        Index = files.FindIndex(file => StringComparer.OrdinalIgnoreCase.Equals(file, firstFile));
        if (Index < 0)
            throw new FileNotFoundException("Изображение исчезло из папки.", firstFile);
    }

    // Блок: Собирает файлы с поддерживаемыми расширениями из одной папки и сортирует их по имени.
    public static IReadOnlyList<string> Scan(string directory)
    {
        return Directory.EnumerateFiles(Path.GetFullPath(directory))
            .Where(file => Extensions.Contains(Path.GetExtension(file)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // Блок: Устанавливает номер текущего файла в допустимых границах списка.
    public void GoTo(int index)
    {
        Index = Math.Clamp(index, 0, Math.Max(0, Count - 1));
    }

    // Блок: Возвращает путь к соседнему файлу в выбранном направлении или null, если список закончился.
    public string? Neighbor(int direction)
    {
        int next = Index + direction;
        return next >= 0 && next < Count ? files[next] : null;
    }

    // Блок: Переименовывает текущий файл, пересортировывает список и сохраняет выбор на том же изображении.
    public void RenameCurrent(string newName)
    {
        if (Current is not string path)
            return;

        string destination = Rename(path, newName);
        files[Index] = destination;
        files.Sort(StringComparer.OrdinalIgnoreCase);
        Index = files.IndexOf(destination);
    }

    // Блок: Отправляет текущий файл в корзину, убирает его путь из списка и выбирает оставшийся кадр.
    public void DeleteCurrent()
    {
        if (Current is not string path)
            return;

        Delete(path);
        files.RemoveAt(Index);
        GoTo(Index);
    }

    // Блок: Проверяет новое имя, сохраняет старое расширение и переименовывает файл.
    public static string Rename(string path, string newName)
    {
        path = Path.GetFullPath(path);
        newName = newName.Trim();
        if (newName.Length == 0 || newName.EndsWith('.') ||
            newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Введите допустимое имя без пути и расширения.");

        string destination = Path.Combine(Path.GetDirectoryName(path)!, newName + Path.GetExtension(path));
        if (!StringComparer.Ordinal.Equals(path, destination))
            File.Move(path, destination);
        return destination;
    }

    // Блок: Передаёт Windows команду переместить указанный файл в корзину.
    public static void Delete(string path)
    {
        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}

public sealed class NeighborPhoto
{
    // Блок: Хранение пути и задачи фоновой загрузки
    private string? preparedPath;
    private Task<Photo?>? prepared;

    // Берёт заранее загруженное фото, если оно подходит и файл с тех пор не изменился. В остальных случаях
    // Блок: читает фото в фоне.
    public async Task<Photo> OpenAsync(string path)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(path, preparedPath) && prepared is not null)
        {
            Photo? saved = await prepared;
            Forget();
            if (saved is not null)
            {
                // Блок: Проверка существования, даты изменения и размера файла
                var file = new FileInfo(path);
                if (file.Exists && file.LastWriteTimeUtc == saved.Info.ModifiedUtc && file.Length == saved.Info.FileBytes)
                    return saved;
            }
        }

        // Блок: Обычная загрузка фотографии в фоне
        return await Task.Run(() => PhotoReader.Open(path));
    }

    // Блок: Запускает фоновое чтение одного соседнего файла, если другое чтение уже не выполняется.
    public void Prepare(string? path)
    {
        if (prepared is { IsCompleted: false })
            return;

        Forget();
        if (path is null)
            return;

        preparedPath = path;
        prepared = Task.Run(() => PhotoReader.Preload(path));
    }

    // Блок: Перестаёт использовать ранее подготовленное фото. Уже выполняющейся задаче даёт закончиться.
    public void Forget()
    {
        
        preparedPath = null;
        if (prepared?.IsCompleted == true)
            prepared = null;
    }
}

// Блок: Хранение состояния просмотрщика
public sealed class ViewerState
{
    public string ImagePath { get; set; } = "";
    public bool Fit { get; set; }
    public float Zoom { get; set; } = 1;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public int QuarterTurns { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public bool FullScreen { get; set; }
    public bool ShowDetails { get; set; } = true;
}

// Блок: Хранение настройки цветовой темы
public sealed class ViewerSettings
{
    public bool DarkTheme { get; set; } = true;
}

// Блок: Подготовка к работе с JSON
public static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // Блок: Записывает объект в JSON через временный файл, чтобы готовый файл появился только после полной записи.
    public static void Save<T>(string path, T value)
    {
        path = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // Блок: Запись во временный файл и замена основного
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
            File.Move(temporary, path, overwrite: true);
        }
        // Блок: Удаление временного файла
        finally
        {
            File.Delete(temporary);
        }
    }

    // Блок: Читает JSON и преобразует его в объект нужного типа. Сообщает об ошибке, если данных нет.
    public static T Load<T>(string path)
    {
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("JSON-файл не содержит данных.");
    }
}
