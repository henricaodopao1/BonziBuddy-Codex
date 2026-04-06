using System.Drawing.Imaging;

namespace BonzoBuddo.Helpers;

/// <summary>
///     Utilities for capturing screenshots that can be passed to Codex.
/// </summary>
public static class ScreenWatchHelper
{
    public static string CaptureVirtualScreen(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);

        var bounds = SystemInformation.VirtualScreen;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("No screen was detected.");

        using var bitmap = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }

        var filePath = Path.Combine(directoryPath, $"watch-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        bitmap.Save(filePath, ImageFormat.Png);
        CleanupOldFiles(directoryPath);
        return filePath;
    }

    private static void CleanupOldFiles(string directoryPath)
    {
        var directory = new DirectoryInfo(directoryPath);
        if (!directory.Exists)
            return;

        foreach (var file in directory.GetFiles("watch-*.png").OrderByDescending(file => file.CreationTimeUtc).Skip(12))
        {
            try
            {
                file.Delete();
            }
            catch
            {
                // Ignore cleanup failures for temporary screenshots.
            }
        }
    }
}
