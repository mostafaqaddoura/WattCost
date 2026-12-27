using System.Globalization;

namespace WattCost.App.Services;

/// <summary>Unexpected errors go to a file the user can attach to a bug report. It holds no personal content.</summary>
internal static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WattCost", "logs");

    public static void Error(Exception e)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var file = Path.Combine(Folder, "app.log");
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes) File.Move(file, file + ".old", overwrite: true);
                File.AppendAllText(file, string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:O} {e}\n\n"));
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { /* Logging must never cause a crash. */ }
        }
    }
}
