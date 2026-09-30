using System.Drawing;
using Microsoft.Win32;

namespace VideoPreviewHandler
{
    internal class ThemeColors
    {
        public Color Background;
        public Color PrimaryText;
        public Color SecondaryText;
        public Color Separator;
    }

    /// <summary>
    /// Reads the current Windows light/dark app theme from the registry so the details
    /// panel can match Explorer's own colors instead of standing out as a mismatched
    /// white box.
    /// </summary>
    internal static class ThemeHelper
    {
        public static ThemeColors GetCurrentTheme()
        {
            bool isLight = true; // Windows' historical default if the key is missing
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key?.GetValue("AppsUseLightTheme");
                    if (value is int i) isLight = i != 0;
                }
            }
            catch
            {
                // fall back to light theme colors
            }

            return isLight
                ? new ThemeColors
                {
                    Background = Color.FromArgb(0xFB, 0xFB, 0xFB),
                    PrimaryText = Color.FromArgb(0x1A, 0x1A, 0x1A),
                    SecondaryText = Color.FromArgb(0x5F, 0x5F, 0x5F),
                    Separator = Color.FromArgb(0xE0, 0xE0, 0xE0)
                }
                : new ThemeColors
                {
                    Background = Color.FromArgb(0x20, 0x20, 0x20),
                    PrimaryText = Color.FromArgb(0xF0, 0xF0, 0xF0),
                    SecondaryText = Color.FromArgb(0xA0, 0xA0, 0xA0),
                    Separator = Color.FromArgb(0x35, 0x35, 0x35)
                };
        }
    }
}
