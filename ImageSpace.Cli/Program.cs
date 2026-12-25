// Блок: Подключение библиотек
using System.Text;
using System.Text.Json;
using ImageSpace.Core;

// Блок: Эта часть запускается первой: читает команду и вызывает нужную операцию из библиотеки.
Console.OutputEncoding = Encoding.UTF8;
var json = new JsonSerializerOptions { WriteIndented = true };

// Блок: Обработка консольных команд
try
{
    switch (args)
    {
        
        case [] or ["--help"] or ["-h"]:
            Help();
            break;
        
        case ["list", var directory]:
            foreach (string file in PhotoFolderList.Scan(directory))
                Console.WriteLine(file);
            break;
        
        case ["info", var file]:
            Console.WriteLine(JsonSerializer.Serialize(PhotoReader.Info(file), json));
            break;
        
        case ["histogram", var file]:
            Console.WriteLine(JsonSerializer.Serialize(PhotoReader.Open(file).Histogram, json));
            break;
        
        case ["rename", var file, var name]:
            Console.WriteLine(PhotoFolderList.Rename(file, name));
            break;
        
        case ["delete", var file, "--yes"]:
            PhotoFolderList.Delete(file);
            break;
        // Блок: Обработка неправильной команды
        default:
            Console.Error.WriteLine("Неверная команда. Справка: --help");
            return 2;
    }

    return 0;
}
// Блок: Обработка ошибок программы
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

// Блок: Выводит в консоль список команд и примеры открытия окна и сохранённого сеанса.
static void Help()
{
    Console.WriteLine("""
        ImageSpace · консольные команды

        list "папка"                    Список изображений
        info "файл"                     Свойства и EXIF в JSON
        histogram "файл"                Яркость, R, G, B в JSON
        rename "файл" "новое имя"       Переименование с прежним расширением
        delete "файл" --yes             Удаление в корзину

        Для открытия окна: ImageSpace.Wpf.exe "файл"
        Для загрузки сеанса: ImageSpace.Wpf.exe --state "сеанс.json"
        """);
}
