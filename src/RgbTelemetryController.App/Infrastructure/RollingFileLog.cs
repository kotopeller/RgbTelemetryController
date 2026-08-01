using System.Globalization;
using System.Text;
using RgbTelemetryController.App.Runtime;

namespace RgbTelemetryController.App.Infrastructure;

public sealed class RollingFileLog : ISanitizedAppLogger, IDisposable
{
    public const long MaxFileBytes = 1_048_576;

    private const string ActiveFileName = "controller.log";
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _profileDirectory;
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    public RollingFileLog(string directory, TimeProvider timeProvider, string? profileDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _directory = Path.GetFullPath(directory);
        _timeProvider = timeProvider;
        _profileDirectory = profileDirectory is null
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Path.GetFullPath(profileDirectory);
    }

    public void LogError(string eventName, string errorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorType);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            Directory.CreateDirectory(_directory);
            var entry = CreateEntry(eventName, errorType);
            var activePath = Path.Combine(_directory, ActiveFileName);
            var entryBytes = Encoding.UTF8.GetByteCount(entry);
            if (entryBytes > MaxFileBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(errorType), "A log entry cannot exceed the active log file limit.");
            }

            if (File.Exists(activePath) && new FileInfo(activePath).Length + entryBytes > MaxFileBytes)
            {
                Rotate(activePath);
            }

            File.AppendAllText(activePath, entry, Utf8WithoutBom);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }

    private string CreateEntry(string eventName, string errorType)
    {
        var timestamp = _timeProvider.GetUtcNow().ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return $"{timestamp} {RedactProfilePrefix(eventName)} {RedactProfilePrefix(errorType)}{Environment.NewLine}";
    }

    private string RedactProfilePrefix(string value) =>
        string.IsNullOrWhiteSpace(_profileDirectory)
            ? value
            : value.Replace(_profileDirectory, "<profile>", StringComparison.OrdinalIgnoreCase);

    private void Rotate(string activePath)
    {
        var firstArchivePath = $"{activePath}.1";
        var secondArchivePath = $"{activePath}.2";
        var thirdArchivePath = $"{activePath}.3";

        if (File.Exists(thirdArchivePath))
        {
            File.Delete(thirdArchivePath);
        }

        if (File.Exists(firstArchivePath))
        {
            File.Move(firstArchivePath, secondArchivePath, overwrite: true);
        }

        File.Move(activePath, firstArchivePath, overwrite: true);
    }
}
