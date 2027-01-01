using System;

namespace ShotOverlay.Models;

/// <summary>Девять уровней размера карточки: 1 — минимальный, 6 — исходный, 9 — максимальный.</summary>
public static class CardSize
{
    public const int MinLevel = 1;
    public const int MaxLevel = 9;
    public const int DefaultLevel = 6;

    // Масштаб всей карточки относительно исходного макета (уровень 6).
    private static readonly double[] Scales = { 0.50, 0.58, 0.67, 0.77, 0.88, 1.00, 1.13, 1.28, 1.45 };

    public static int Normalize(int level) => Math.Clamp(level, MinLevel, MaxLevel);

    public static double ScaleFor(int level) => Scales[Normalize(level) - 1];
}
