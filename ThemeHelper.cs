using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VideoPreviewHandler
{
    internal sealed class ThemeColors
    {
        public Color Background;
        public Color PrimaryText;
        public Color SecondaryText;
        public Color Separator;
        public Color Accent;
        public Color EditorBackground;
        public Color ButtonBackground;
    }

    /// <summary>
    /// Reads the current Windows light/dark app theme from the registry so the preview
    /// panel matches Explorer instead of standing out as a mismatched white box.
    /// </summary>
    internal static class ThemeHelper
    {
        public static ThemeColors GetCurrentTheme()
        {
            if (SystemInformation.HighContrast)
            {
                return new ThemeColors
                {
                    Background = SystemColors.Window,
                    PrimaryText = SystemColors.WindowText,
                    SecondaryText = SystemColors.GrayText,
                    Separator = SystemColors.ControlDark,
                    Accent = SystemColors.Highlight,
                    EditorBackground = SystemColors.Window,
                    ButtonBackground = SystemColors.Control
                };
            }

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
                    Separator = Color.FromArgb(0xE5, 0xE5, 0xE5),
                    Accent = Color.FromArgb(0x00, 0x67, 0xC0),
                    EditorBackground = Color.FromArgb(0xFF, 0xFF, 0xFF),
                    ButtonBackground = Color.FromArgb(0xF3, 0xF3, 0xF3)
                }
                : new ThemeColors
                {
                    Background = Color.FromArgb(0x20, 0x20, 0x20),
                    PrimaryText = Color.FromArgb(0xF0, 0xF0, 0xF0),
                    SecondaryText = Color.FromArgb(0xA0, 0xA0, 0xA0),
                    Separator = Color.FromArgb(0x3A, 0x3A, 0x3A),
                    Accent = Color.FromArgb(0x4C, 0xC2, 0xFF),
                    EditorBackground = Color.FromArgb(0x1B, 0x1B, 0x1B),
                    ButtonBackground = Color.FromArgb(0x2D, 0x2D, 0x2D)
                };
        }
    }
}
