using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShotOverlay.Services;

public static class ImageLoader
{
    /// <summary>Последняя ошибка загрузки — для журнала и диагностики.</summary>
    public static string? LastError { get; private set; }

    /// <summary>Загружает изображение целиком в память, чтобы файл не блокировался на диске.</summary>
    public static BitmapSource? Load(string path, int decodePixelWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }
}
