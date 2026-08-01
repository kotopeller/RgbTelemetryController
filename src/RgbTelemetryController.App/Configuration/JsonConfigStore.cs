using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.App.Configuration;

public interface IControllerConfigStore
{
    Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken);

    Task SaveAsync(ControllerConfig config, CancellationToken cancellationToken);
}

internal interface IConfigFileSystem
{
    bool FileExists(string path);

    void MoveFile(string sourcePath, string destinationPath, bool overwrite);

    void DeleteFile(string path);
}

public sealed class JsonConfigStore : IControllerConfigStore
{
    private const string ConfigFileName = "config.json";
    private readonly string _configPath;
    private readonly string _temporaryPath;
    private readonly TimeProvider _timeProvider;
    private readonly IConfigFileSystem _fileSystem;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public JsonConfigStore(string directoryPath, TimeProvider timeProvider)
        : this(directoryPath, timeProvider, PhysicalConfigFileSystem.Instance)
    {
    }

    internal JsonConfigStore(
        string directoryPath,
        TimeProvider timeProvider,
        IConfigFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _configPath = Path.Combine(directoryPath, ConfigFileName);
        _temporaryPath = Path.Combine(directoryPath, $"{ConfigFileName}.tmp");
        _timeProvider = timeProvider;
        _fileSystem = fileSystem;
    }

    public async Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);

        if (!_fileSystem.FileExists(_configPath))
        {
            var defaults = ControllerConfig.CreateDefault();
            await SaveAsync(defaults, cancellationToken);
            return defaults;
        }

        try
        {
            var (config, migrated) = await LoadAsync(cancellationToken);
            if (migrated)
            {
                await SaveAsync(config, cancellationToken);
            }

            return config;
        }
        catch (JsonException)
        {
            return await ReplaceInvalidConfigurationAsync(cancellationToken);
        }
        catch (FormatException)
        {
            return await ReplaceInvalidConfigurationAsync(cancellationToken);
        }
        catch (ArgumentException)
        {
            return await ReplaceInvalidConfigurationAsync(cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return await ReplaceInvalidConfigurationAsync(cancellationToken);
        }
        catch (NotSupportedException)
        {
            return await ReplaceInvalidConfigurationAsync(cancellationToken);
        }
    }

    public async Task SaveAsync(ControllerConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        await _saveGate.WaitAsync(cancellationToken);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);

            Exception? primaryFailure = null;
            try
            {
                await using (var stream = new FileStream(
                    _temporaryPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, config, _jsonOptions, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                    stream.Flush(flushToDisk: true);
                }

                _fileSystem.MoveFile(_temporaryPath, _configPath, overwrite: true);
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
                throw;
            }
            finally
            {
                try
                {
                    if (_fileSystem.FileExists(_temporaryPath))
                    {
                        _fileSystem.DeleteFile(_temporaryPath);
                    }
                }
                catch when (primaryFailure is not null)
                {
                    // Preserve the primary save failure after making a best-effort cleanup attempt.
                }
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task<(ControllerConfig Config, bool Migrated)> LoadAsync(CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            _configPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The configuration root must be an object.");
        }

        var sourceVersion = GetSourceVersion(document.RootElement);
        if (sourceVersion < 0 || sourceVersion > ControllerConfig.CurrentSchemaVersion)
        {
            throw new InvalidOperationException("The configuration schema version is unsupported.");
        }

        var config = document.RootElement.Deserialize<ControllerConfig>(_jsonOptions)
            ?? throw new JsonException("The configuration is empty.");

        var migrated = sourceVersion == 0;
        if (migrated)
        {
            config = config with { SchemaVersion = ControllerConfig.CurrentSchemaVersion };
        }

        config.Validate();
        return (config, migrated);
    }

    private async Task<ControllerConfig> ReplaceInvalidConfigurationAsync(CancellationToken cancellationToken)
    {
        MoveInvalidConfigurationToBackup();
        var defaults = ControllerConfig.CreateDefault();
        await SaveAsync(defaults, cancellationToken);
        return defaults;
    }

    private void MoveInvalidConfigurationToBackup()
    {
        var timestamp = _timeProvider.GetUtcNow().ToUniversalTime()
            .ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(Path.GetDirectoryName(_configPath)!, $"config.invalid-{timestamp}.json");
        var suffix = 0;

        while (true)
        {
            var candidate = suffix == 0
                ? backupPath
                : Path.Combine(
                    Path.GetDirectoryName(_configPath)!,
                    $"config.invalid-{timestamp}-{suffix}.json");

            try
            {
                _fileSystem.MoveFile(_configPath, candidate, overwrite: false);
                return;
            }
            catch (IOException) when (_fileSystem.FileExists(_configPath) && _fileSystem.FileExists(candidate))
            {
                suffix++;
            }
        }
    }

    private static int GetSourceVersion(JsonElement root)
    {
        int? sourceVersion = null;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, nameof(ControllerConfig.SchemaVersion), StringComparison.OrdinalIgnoreCase))
            {
                if (sourceVersion is not null)
                {
                    throw new FormatException("The configuration contains duplicate schema version properties.");
                }

                sourceVersion = property.Value.GetInt32();
            }
        }

        return sourceVersion ?? 0;
    }

    private sealed class PhysicalConfigFileSystem : IConfigFileSystem
    {
        public static PhysicalConfigFileSystem Instance { get; } = new();

        public bool FileExists(string path) => File.Exists(path);

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite) =>
            File.Move(sourcePath, destinationPath, overwrite);

        public void DeleteFile(string path) => File.Delete(path);
    }
}
