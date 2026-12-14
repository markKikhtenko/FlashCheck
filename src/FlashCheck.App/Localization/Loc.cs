namespace FlashCheck.App.Localization;

/// <summary>
/// Локализация интерфейса: русский — основной язык, английский — переключаемый.
/// Ключи применяются в XAML через {x:Static loc:Loc.T} невозможен синтаксис привязки,
/// поэтому тексты устанавливаются в конструкторах и при переключении языка через событие.
/// </summary>
public static class Loc
{
    public static event Action? LanguageChanged;

    /// <summary>Текущий язык интерфейса.</summary>
    public static string Language { get; private set; } = "ru";

    private static readonly Dictionary<string, string> Ru = new()
    {
        // Общие
        ["app.title"] = "FlashCheck — диагностика накопителей",
        ["ok"] = "ОК", ["cancel"] = "Отмена", ["close"] = "Закрыть", ["yes"] = "Да", ["no"] = "Нет",
        ["refresh"] = "Обновить", ["remove"] = "Убрать", ["demo.add"] = "Демо-накопитель",

        // Режимы
        ["mode.quick"] = "Быстрая диагностика",
        ["mode.quick.desc"] = "Файловая система без изменений, выборочные чтения, запись небольшого объёма тестовых данных, оценка производительности. Данные не затрагиваются.",
        ["mode.safefull"] = "Полная безопасная",
        ["mode.safefull.desc"] = "Заполнение свободного места тестовыми файлами с последующей проверкой. Существующие файлы не изменяются, тестовые файлы удаляются.",
        ["mode.destructive"] = "Полная с уничтожением данных",
        ["mode.destructive.desc"] = "Запись тестовых данных по всей ёмкости, побайтовая проверка, карта ошибок и подтверждённая ёмкость. ВСЕ ДАННЫЕ УНИЧТОЖАЮТСЯ.",
        ["mode.benchmark"] = "Тест производительности",
        ["mode.benchmark.desc"] = "Последовательная и случайная (4K) запись/чтение, IOPS, задержки, стабильность при длительной записи. Без обхода кэша ОС.",

        // Диагностика
        ["run"] = "Начать проверку", ["stop"] = "Остановить",
        ["stage"] = "Этап", ["progress"] = "Прогресс", ["eta"] = "Осталось", ["elapsed"] = "Прошло",
        ["write.speed"] = "Запись", ["read.speed"] = "Чтение", ["errors"] = "Ошибки",
        ["tab.chart"] = "График", ["tab.map"] = "Карта", ["tab.log"] = "Журнал", ["tab.verdict"] = "Заключение",
        ["verdict.none"] = "Проверка не выполнялась",
        ["device"] = "Устройство", ["capacity"] = "Ёмкость", ["filesystem"] = "Файловая система",
        ["serial.number"] = "Серийный номер", ["bus"] = "Подключение", ["sector"] = "Сектор",
        ["free"] = "Свободно", ["identity"] = "Идентификатор", ["smart"] = "SMART",
        ["verified"] = "Проверено", ["confirmed"] = "Подтверждено", ["coverage"] = "Охват",

        // Карта
        ["map.legend.ok"] = "проверено", ["map.legend.written"] = "записано",
        ["map.legend.corrupted"] = "повреждено", ["map.legend.overwritten"] = "перезапись",
        ["map.legend.readerror"] = "ошибка чтения", ["map.legend.writeerror"] = "ошибка записи",
        ["map.legend.writeprotected"] = "защита от записи", ["map.legend.unchecked"] = "не проверено",

        // Серийный режим
        ["serial.title"] = "Серийная проверка",
        ["serial.desc"] = "Один профиль проверки для партии карт: подключайте карты по одной, приложение определяет новое устройство, выполняет проверку и сохраняет результат в историю.",
        ["serial.prefix"] = "Приставка метки", ["serial.mode"] = "Режим проверки",
        ["serial.start"] = "Начать партию", ["serial.stop"] = "Завершить партию",
        ["serial.current"] = "Следующая карта:", ["serial.done"] = "Проверено в партии:",
        ["serial.stats"] = "Статистика:", ["serial.label"] = "Метка", ["serial.comment"] = "Комментарий",
        ["serial.batchresults"] = "Результаты партии",

        // История
        ["history.title"] = "История проверок",
        ["history.device"] = "Устройство", ["history.date"] = "Дата", ["history.mode"] = "Режим",
        ["history.verdict"] = "Вердикт", ["history.capacity"] = "Ёмкость", ["history.speeds"] = "Скорости",
        ["history.errors"] = "Ошибок", ["history.coverage"] = "Охват", ["history.compare"] = "Сравнить",
        ["history.export.html"] = "HTML", ["history.export.csv"] = "CSV", ["history.export.json"] = "JSON",
        ["history.export.all"] = "Экспорт всей истории:", ["history.export.selected"] = "Экспорт выбранного:",
        ["history.clear"] = "Очистить историю", ["history.same.device"] = "Только это устройство",

        // Настройки
        ["settings.title"] = "Настройки",
        ["settings.theme"] = "Тема", ["settings.theme.light"] = "Светлая", ["settings.theme.dark"] = "Тёмная",
        ["settings.language"] = "Язык / Language",
        ["settings.updates"] = "Проверять обновления при запуске (GitHub Releases)",
        ["settings.low.write"] = "Порог медленной записи, МБ/с (0 — не проверять):",
        ["settings.data.location"] = "Расположение данных",

        // Обновления
        ["update.check"] = "Проверить обновления",
        ["update.latest"] = "Установлена последняя версия",
        ["update.available"] = "Доступна версия", ["update.download"] = "Скачать",
        ["update.checking"] = "Проверка…",

        // Диалоги
        ["confirm.destructive.title"] = "Уничтожение данных",
        ["confirm.destructive.text"] = "Полная проверка с уничтожением данных запишет тестовые данные по ВСЕЙ ёмкости накопителя. Все файлы, фотографии и разделы будут утрачены безвозвратно.",
        ["confirm.destructive.type"] = "Для подтверждения введите слово УДАЛИТЬ:",
        ["confirm.external.title"] = "Подтверждение",
        ["format.offer.title"] = "Форматирование после проверки",
        ["format.offer.text"] = "После полной проверки накопитель не отформатирован. Отформатируйте его, чтобы использовать дальше.",
        ["format.fs"] = "Файловая система", ["format.label"] = "Метка тома", ["format.quick"] = "Быстрое форматирование",
        ["format.size.limit"] = "Размер раздела по подтверждённой ёмкости (для поддельных накопителей)",
        ["format.run"] = "Форматировать",
        ["elevation.title"] = "Требуются права администратора",
        ["elevation.text"] = "Для этой операции нужен полный доступ к накопителю. Перезапустить FlashCheck от имени администратора?",

        // Сообщения
        ["msg.no.device"] = "Выберите накопитель",
        ["msg.confirmation.word"] = "УДАЛИТЬ",
        ["msg.session.done"] = "Проверка завершена",
        ["msg.saved"] = "Сохранено в историю",
        ["msg.batch.active"] = "Партия активна",
        ["msg.demo.note"] = "Демо-накопители моделируют реальные сценарии (исправный, поддельный, повреждённый, медленный) и помечены как эмулятор.",
        ["demo.healthy"] = "Демо: исправная карта",
        ["demo.fake"] = "Демо: поддельная ёмкость",
        ["demo.corrupted"] = "Демо: повреждённые блоки",
        ["demo.slow"] = "Демо: медленная запись",
    };

    private static readonly Dictionary<string, string> En = new()
    {
        ["app.title"] = "FlashCheck — drive diagnostics",
        ["ok"] = "OK", ["cancel"] = "Cancel", ["close"] = "Close", ["yes"] = "Yes", ["no"] = "No",
        ["refresh"] = "Refresh", ["remove"] = "Remove", ["demo.add"] = "Demo drive",

        ["mode.quick"] = "Quick diagnostics",
        ["mode.quick.desc"] = "Read-only file system check, spot reads, a small test write, performance estimate. User data is untouched.",
        ["mode.safefull"] = "Full safe",
        ["mode.safefull.desc"] = "Fills free space with test files and verifies them. Existing files are not modified; test files are removed afterwards.",
        ["mode.destructive"] = "Full (erases data)",
        ["mode.destructive.desc"] = "Writes test data across the entire capacity, verifies every block, builds an error map and measures confirmed capacity. ALL DATA WILL BE ERASED.",
        ["mode.benchmark"] = "Performance benchmark",
        ["mode.benchmark.desc"] = "Sequential and random (4K) read/write, IOPS, latencies, sustained write stability. No OS cache.",

        ["run"] = "Start check", ["stop"] = "Stop",
        ["stage"] = "Stage", ["progress"] = "Progress", ["eta"] = "Remaining", ["elapsed"] = "Elapsed",
        ["write.speed"] = "Write", ["read.speed"] = "Read", ["errors"] = "Errors",
        ["tab.chart"] = "Chart", ["tab.map"] = "Map", ["tab.log"] = "Log", ["tab.verdict"] = "Verdict",
        ["verdict.none"] = "No check has been run",
        ["device"] = "Device", ["capacity"] = "Capacity", ["filesystem"] = "File system",
        ["serial.number"] = "Serial number", ["bus"] = "Connection", ["sector"] = "Sector",
        ["free"] = "Free", ["identity"] = "Identity", ["smart"] = "SMART",
        ["verified"] = "Verified", ["confirmed"] = "Confirmed", ["coverage"] = "Coverage",

        ["map.legend.ok"] = "verified", ["map.legend.written"] = "written",
        ["map.legend.corrupted"] = "corrupted", ["map.legend.overwritten"] = "overwritten",
        ["map.legend.readerror"] = "read error", ["map.legend.writeerror"] = "write error",
        ["map.legend.writeprotected"] = "write-protected", ["map.legend.unchecked"] = "unchecked",

        ["serial.title"] = "Serial testing",
        ["serial.desc"] = "One test profile for a batch of cards: plug them in one by one; FlashCheck detects the new device, runs the check and stores the result in history.",
        ["serial.prefix"] = "Label prefix", ["serial.mode"] = "Check mode",
        ["serial.start"] = "Start batch", ["serial.stop"] = "Finish batch",
        ["serial.current"] = "Next card:", ["serial.done"] = "Tested in batch:",
        ["serial.stats"] = "Statistics:", ["serial.label"] = "Label", ["serial.comment"] = "Comment",
        ["serial.batchresults"] = "Batch results",

        ["history.title"] = "Check history",
        ["history.device"] = "Device", ["history.date"] = "Date", ["history.mode"] = "Mode",
        ["history.verdict"] = "Verdict", ["history.capacity"] = "Capacity", ["history.speeds"] = "Speeds",
        ["history.errors"] = "Errors", ["history.coverage"] = "Coverage", ["history.compare"] = "Compare",
        ["history.export.html"] = "HTML", ["history.export.csv"] = "CSV", ["history.export.json"] = "JSON",
        ["history.export.all"] = "Export all history:", ["history.export.selected"] = "Export selected:",
        ["history.clear"] = "Clear history", ["history.same.device"] = "This device only",

        ["settings.title"] = "Settings",
        ["settings.theme"] = "Theme", ["settings.theme.light"] = "Light", ["settings.theme.dark"] = "Dark",
        ["settings.language"] = "Language / Язык",
        ["settings.updates"] = "Check for updates at startup (GitHub Releases)",
        ["settings.low.write"] = "Slow write threshold, MB/s (0 — don't check):",
        ["settings.data.location"] = "Data location",

        ["update.check"] = "Check for updates",
        ["update.latest"] = "You have the latest version",
        ["update.available"] = "New version available", ["update.download"] = "Download",
        ["update.checking"] = "Checking…",

        ["confirm.destructive.title"] = "Data erasure",
        ["confirm.destructive.text"] = "The full destructive check writes test data across the ENTIRE drive capacity. All files, photos and partitions will be irrecoverably lost.",
        ["confirm.destructive.type"] = "Type ERASE to confirm:",
        ["confirm.external.title"] = "Confirmation",
        ["format.offer.title"] = "Format after check",
        ["format.offer.text"] = "After the full check the drive is not formatted. Format it to use it again.",
        ["format.fs"] = "File system", ["format.label"] = "Volume label", ["format.quick"] = "Quick format",
        ["format.size.limit"] = "Limit partition size to confirmed capacity (for fake drives)",
        ["format.run"] = "Format",
        ["elevation.title"] = "Administrator rights required",
        ["elevation.text"] = "This operation requires full drive access. Restart FlashCheck as administrator?",

        ["msg.no.device"] = "Select a drive",
        ["msg.confirmation.word"] = "ERASE",
        ["msg.session.done"] = "Check finished",
        ["msg.saved"] = "Saved to history",
        ["msg.batch.active"] = "Batch is active",
        ["msg.demo.note"] = "Demo drives simulate real scenarios (healthy, fake, corrupted, slow) and are marked as emulated.",
        ["demo.healthy"] = "Demo: healthy card",
        ["demo.fake"] = "Demo: fake capacity",
        ["demo.corrupted"] = "Demo: corrupted blocks",
        ["demo.slow"] = "Demo: slow writes",
    };

    /// <summary>Возвращает локализованную строку по ключу.</summary>
    public static string T(string key)
    {
        var table = Language == "en" ? En : Ru;
        return table.TryGetValue(key, out var text) ? text : key;
    }

    /// <summary>Устанавливает язык ("ru" или "en") и уведомляет подписчиков.</summary>
    public static void SetLanguage(string language)
    {
        if (Language == language) return;
        Language = language == "en" ? "en" : "ru";
        System.Threading.Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(Language);
        LanguageChanged?.Invoke();
    }
}
