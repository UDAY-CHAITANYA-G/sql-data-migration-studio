using System.Text.Json;

namespace DatabaseMigrationTool.Web.Services;

public sealed class EngineSettings
{
    public int ChunkSize { get; set; } = 25000;
    public int MaxParallelWorkers { get; set; } = 4;
    public bool AdaptiveParallelism { get; set; } = true;
    public bool CommitPerChunk { get; set; } = true;
    public int CommandTimeoutSeconds { get; set; } = 0;
    public int HealthPollIntervalMs { get; set; } = 3000;
}

public sealed class EngineConfigService
{
    private readonly string _settingsPath;
    private readonly object _lock = new();
    public EngineSettings Settings { get; private set; }

    public EngineConfigService()
    {
        _settingsPath = Path.Combine(AppContext.BaseDirectory, "migration_settings.json");
        if (File.Exists(_settingsPath))
        {
            try
            {
                var json = File.ReadAllText(_settingsPath);
                Settings = JsonSerializer.Deserialize<EngineSettings>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? new EngineSettings();
            }
            catch
            {
                Settings = new EngineSettings();
            }
        }
        else
        {
            Settings = new EngineSettings();
        }
    }

    public void Update(EngineSettings updated)
    {
        lock (_lock)
        {
            updated.ChunkSize = Math.Clamp(updated.ChunkSize, 1000, 250000);
            updated.MaxParallelWorkers = Math.Clamp(updated.MaxParallelWorkers, 1, 16);
            updated.HealthPollIntervalMs = Math.Clamp(updated.HealthPollIntervalMs, 1000, 30000);
            updated.CommandTimeoutSeconds = Math.Max(0, updated.CommandTimeoutSeconds);
            Settings = updated;

            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
    }
}
