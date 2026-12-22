using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Windows.Storage;

/// <summary>
/// 以 JSON 檔案保存應用程式設定。
/// </summary>
public sealed class JsonSettingsRepository : ISettingsRepository {
    private const string FilePath = "settings.json";
    private readonly JsonSettingsStore<AppSettings> settingsStore;

    /// <summary>
    /// 初始化設定儲存庫。
    /// </summary>
    /// <param name="fileStore">原子檔案儲存體。</param>
    /// <param name="logger">設定儲存體使用的記錄器。</param>
    public JsonSettingsRepository(AtomicFileStore fileStore, ILogger<JsonSettingsStore<AppSettings>> logger) {
        ArgumentNullException.ThrowIfNull(logger);
        JsonSettingsStoreOptions<AppSettings> options = new() {
            SerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) {
                WriteIndented = true
            },
            Validate = settings => settings.IsValid(out _),
            Versioning = new JsonSettingsVersioning(AppSettings.CurrentSchemaVersion) {
                VersionPath = ["schemaVersion"]
            }
        };
        settingsStore = new JsonSettingsStore<AppSettings>(fileStore, FilePath, () => AppSettings.Defaults, options, logger);
    }

    /// <inheritdoc />
    public async Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken) {
        JsonSettingsLoadResult<AppSettings> load = await settingsStore.LoadAsync(cancellationToken);
        switch (load.Status) {
            case JsonSettingsLoadStatus.Loaded:
            case JsonSettingsLoadStatus.Migrated:
                return new ISettingsRepository.Snapshot(load.Value!, load.Sha256!);
            case JsonSettingsLoadStatus.NotFound:
                return await CreateDefaultsAsync(cancellationToken);
            case JsonSettingsLoadStatus.Corrupt:
            case JsonSettingsLoadStatus.UnsupportedVersion:
            case JsonSettingsLoadStatus.MigrationFailed:
                if (load.Error is JsonException parseFailure) {
                    // 解析失敗一律以確切型別 JsonException 回報；套件回報的可能是其內部子類別，保留為內部例外。
                    throw new JsonException(
                        parseFailure.Message,
                        parseFailure.Path,
                        parseFailure.LineNumber,
                        parseFailure.BytePositionInLine,
                        parseFailure
                    );
                }

                throw new InvalidDataException("設定檔內容無效。", load.Error);
            default:
                throw new InvalidDataException("無法載入設定檔。", load.Error);
        }
    }

    /// <inheritdoc />
    public async Task<ISettingsRepository.SaveResult> SaveAsync(
        AppSettings settings,
        string expectedSha256,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.IsValid(out string validationError)) {
            throw new ArgumentException(validationError, nameof(settings));
        }

        JsonSettingsSaveResult<AppSettings> save = await settingsStore.SaveAsync(settings, expectedSha256, cancellationToken);
        if (save.Status != JsonSettingsSaveStatus.Saved) {
            return new ISettingsRepository.SaveResult(false, null, save.Status == JsonSettingsSaveStatus.Conflict);
        }

        return new ISettingsRepository.SaveResult(true, new ISettingsRepository.Snapshot(settings, save.Sha256!), false);
    }

    private async Task<ISettingsRepository.Snapshot> CreateDefaultsAsync(CancellationToken cancellationToken) {
        JsonSettingsSaveResult<AppSettings> save = await settingsStore
            .SaveAsync(AppSettings.Defaults, null, cancellationToken);
        if (save.Status == JsonSettingsSaveStatus.Conflict) {
            return await LoadAsync(cancellationToken);
        }

        if (save.Status != JsonSettingsSaveStatus.Saved) {
            throw new InvalidDataException("無法建立預設設定檔。", save.Error);
        }

        return new ISettingsRepository.Snapshot(AppSettings.Defaults, save.Sha256!);
    }
}
