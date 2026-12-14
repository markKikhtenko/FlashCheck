using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>Проверка обновлений через GitHub Releases с проверкой целостности (SHA-256).</summary>
public sealed class UpdateViewModel : ViewModelBase
{
    private const string Owner = "markKikhtenko";
    private const string Repo = "flashcheck";
    private const string CurrentVersion = "1.0.0";

    private readonly AppSettings _settings;
    private string _status = string.Empty;
    private string? _downloadUrl;
    private string? _downloadShaUrl;
    private string? _availableVersion;
    private bool _downloading;

    public UpdateViewModel(AppSettings settings) => _settings = settings;

    public string VersionLabel => $"v{CurrentVersion}";

    public string Status { get => _status; private set => Set(ref _status, value); }

    public string? AvailableVersion { get => _availableVersion; private set => Set(ref _availableVersion, value); }

    public bool DownloadVisible => _downloadUrl is not null && !_downloading;

    public async void Check()
    {
        Status = Loc.T("update.checking");
        AvailableVersion = null;
        OnPropertyChanged(nameof(DownloadVisible));
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FlashCheck-Updater/1.0");
            var release = await GithubClient.GetLatestReleaseAsync(http, Owner, Repo);
            if (release is null)
            {
                Status = Loc.T("update.latest");
                return;
            }
            string? version = GithubClient.TrimTag(release.TagName);
            if (version is null || string.CompareOrdinal(version, CurrentVersion) <= 0)
            {
                Status = Loc.T("update.latest");
                return;
            }
            string assetName = $"FlashCheck-Setup-{version}.exe";
            var asset = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, assetName, StringComparison.OrdinalIgnoreCase))
                ?? release.Assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (asset is null)
            {
                Status = $"{Loc.T("update.available")} {version}, но файл установки не найден в релизе";
                return;
            }
            AvailableVersion = version;
            _downloadUrl = asset.BrowserDownloadUrl;
            _downloadShaUrl = _downloadUrl + ".sha256";
            Status = $"{Loc.T("update.available")}: v{version}";
            OnPropertyChanged(nameof(DownloadVisible));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            Status = "не удалось проверить обновления: " + e.Message;
        }
    }

    /// <summary>Скачивает установщик, проверяет SHA-256 и запускает установку.</summary>
    public async void Download()
    {
        if (_downloadUrl is null || _downloading) return;
        _downloading = true;
        OnPropertyChanged(nameof(DownloadVisible));
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FlashCheck-Updater/1.0");
            string tempDirectory = Path.Combine(Path.GetTempPath(), "FlashCheck-Update");
            Directory.CreateDirectory(tempDirectory);
            string installer = Path.Combine(tempDirectory, Path.GetFileName(_downloadUrl));

            Status = "Загрузка…";
            await GithubClient.DownloadAsync(http, _downloadUrl, installer, percent => Status = $"Загрузка… {percent} %");

            Status = "Проверка целостности…";
            if (_downloadShaUrl is not null)
            {
                string? expected = await GithubClient.FetchSha256Async(http, _downloadShaUrl);
                if (expected is not null)
                {
                    string actual = await ComputeSha256(installer);
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(installer);
                        Status = "файл обновления повреждён (SHA-256 не совпал), установка отменена";
                        return;
                    }
                }
            }

            Status = "Запуск установки…";
            using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = installer,
                UseShellExecute = true,
            }))
            {
                if (process is not null) Application.Current?.MainWindow?.Close();
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Status = "не удалось загрузить обновление: " + e.Message;
        }
        finally
        {
            _downloading = false;
            OnPropertyChanged(nameof(DownloadVisible));
        }
    }

    private static async Task<string> ComputeSha256(string path)
    {
        await using var stream = File.OpenRead(path);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        return hash;
    }
}

/// <summary>Клиент GitHub Releases API.</summary>
public static class GithubClient
{
    public sealed record GithubRelease(string TagName, string HtmlUrl, List<GithubAsset> Assets);
    public sealed record GithubAsset(string Name, string BrowserDownloadUrl, long Size);

    public static async Task<GithubRelease?> GetLatestReleaseAsync(HttpClient http, string owner, string repo)
    {
        await using var stream = await http.GetStreamAsync($"https://api.github.com/repos/{owner}/{repo}/releases/latest");
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
        if (root.TryGetProperty("message", out var message)) return null; // релизов ещё нет
        var assets = new List<GithubAsset>();
        if (root.TryGetProperty("assets", out var array))
        {
            foreach (var item in array.EnumerateArray())
            {
                assets.Add(new GithubAsset(
                    item.GetProperty("name").GetString() ?? string.Empty,
                    item.GetProperty("browser_download_url").GetString() ?? string.Empty,
                    item.TryGetProperty("size", out var size) ? size.GetInt64() : 0));
            }
        }
        return new GithubRelease(
            root.GetProperty("tag_name").GetString() ?? string.Empty,
            root.TryGetProperty("html_url", out var url) ? url.GetString() ?? string.Empty : string.Empty,
            assets);
    }

    public static string? TrimTag(string tag) =>
        tag.StartsWith('v') ? tag[1..] : tag;

    public static async Task DownloadAsync(HttpClient http, string url, string destination, Action<int>? progress)
    {
        await using var response = await http.GetStreamAsync(url);
        await using var file = File.Create(destination);
        byte[] buffer = new byte[1 << 16];
        long total = 0;
        int n;
        while ((n = await response.ReadAsync(buffer)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, n));
            total += n;
            progress?.Invoke(-1); // размер заранее неизвестен; индикация — сам процесс загрузки
        }
        progress?.Invoke(100);
    }

    /// <summary>Читает SHA-256 из файла *.sha256 (шестнадцатеричная строка или "<hash>  <имя>").</summary>
    public static async Task<string?> FetchSha256Async(HttpClient http, string url)
    {
        try
        {
            string text = (await http.GetStringAsync(url)).Trim();
            if (text.Length < 64) return null;
            int space = text.IndexOfAny([' ', '\t']);
            string hash = space > 0 ? text[..space] : text[..64];
            return hash.Length == 64 && hash.All(Uri.IsHexDigit) ? hash : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}
