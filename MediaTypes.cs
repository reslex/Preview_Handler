using System;
using System.Collections.Generic;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Extension tables shared by the preview decision logic and the folder/archive
    /// contents view.
    /// </summary>
    internal static class MediaTypes
    {
        public static readonly HashSet<string> Video = new HashSet<string>(
            new[]
            {
                ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".flv", ".f4v",
                ".mpg", ".mpeg", ".mpe", ".m2v", ".m2ts", ".mts", ".ts", ".3gp", ".3g2",
                ".vob", ".ogv", ".ogm", ".rm", ".rmvb", ".divx", ".asf", ".mxf", ".y4m",
                ".h264", ".h265", ".hevc", ".264", ".265", ".ivf"
            },
            StringComparer.OrdinalIgnoreCase);

        public static readonly HashSet<string> Audio = new HashSet<string>(
            new[]
            {
                ".mp3", ".m4a", ".m4b", ".aac", ".ac3", ".eac3", ".flac", ".wav", ".wma",
                ".ogg", ".oga", ".opus", ".aiff", ".aif", ".alac", ".ape", ".wv", ".mid",
                ".midi", ".mka", ".amr", ".au", ".snd", ".ra", ".dts", ".caf", ".spx"
            },
            StringComparer.OrdinalIgnoreCase);

        public static readonly HashSet<string> Image = new HashSet<string>(
            new[]
            {
                ".jpg", ".jpeg", ".jpe", ".png", ".bmp", ".dib", ".tif", ".tiff", ".gif",
                ".wmf", ".emf"
            },
            StringComparer.OrdinalIgnoreCase);

        public static readonly HashSet<string> Icon = new HashSet<string>(
            new[] { ".ico", ".cur" },
            StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Formats SharpCompress can read. Compressed tar variants are listed by their
        /// outer extension (.gz, .bz2, ...); see ArchiveContents for the single-entry
        /// handling of those.
        /// </summary>
        public static readonly HashSet<string> Archive = new HashSet<string>(
            new[]
            {
                ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2",
                ".xz", ".txz", ".lz", ".lzma", ".z", ".zst", ".tzst",
                ".jar", ".apk", ".aar", ".cbz", ".cbr", ".cb7", ".nupkg", ".whl", ".ipa",
                ".crx", ".xpi", ".vsix"
            },
            StringComparer.OrdinalIgnoreCase);

        public static bool IsVideo(string extension) => Video.Contains(extension ?? string.Empty);
        public static bool IsAudio(string extension) => Audio.Contains(extension ?? string.Empty);
        public static bool IsImage(string extension) => Image.Contains(extension ?? string.Empty);
        public static bool IsIcon(string extension) => Icon.Contains(extension ?? string.Empty);
        public static bool IsArchive(string extension) => Archive.Contains(extension ?? string.Empty);
        public static bool IsArchivePath(string path) => IsArchive(GetExtension(path));

        public static string GetExtension(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            try
            {
                return System.IO.Path.GetExtension(path) ?? string.Empty;
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
        }
    }
}
