using System.IO;
using System.Text.Json;

namespace FlashCheck.App.Services;

/// <summary>Настройки приложения. Хранятся в %APPDATA%\FlashCheck\settings.json.</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "dark";
    public string Language { get; set; } = "ru";
    public bool CheckUpdatesOnStart { get; set; } = true;
    public double LowWriteSpeedMbps { get; set; } = 10;
    public int LastModeIndex { get; set; } = 0;
    public string BatchPrefix { get; set; } = "SD";
    public int BatchModeIndex { get; set; } = 1;

    public static string Directory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashCheck");

    private static string FilePath => Path.Combine(Directory, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public FlashCheck.Core.Models.DiagnosticOptions BuildOptions() => new()
    {
        LowWriteSpeedMbps = LowWriteSpeedMbps > 0 ? LowWriteSpeedMbps : null,
    };
}

/// <summary>Хранилище истории проверок в %APPDATA%\FlashCheck\history.db.</summary>
public sealed class HistoryService : IDisposable
{
    public FlashCheck.Core.History.HistoryDatabase Database { get; }
    public string DatabasePath { get; }

    public HistoryService()
    {
        DatabasePath = Path.Combine(AppSettings.Directory, "history.db");
        Database = new FlashCheck.Core.History.HistoryDatabase(DatabasePath);
    }

    public void Dispose() => Database.Dispose();
}
