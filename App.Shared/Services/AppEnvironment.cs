
namespace App.Shared.Services;

public static class AppEnvironment
{
    public static bool IsMaui { get; private set; }

    /// <summary>MAUI desktop (Windows/Linux/Mac) — excludes Android/iOS mobile shells.</summary>
    public static bool IsMauiDesktop =>
        IsMaui && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    public static void SetMaui() => IsMaui = true;
}