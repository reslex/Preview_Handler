using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VideoPreviewHandler
{
    internal sealed class PropertyRow
    {
        public string Label;
        public string Value;
    }

    internal sealed class FileMetadata
    {
        public string FileName;
        public string TypeText;
        public List<PropertyRow> Rows = new List<PropertyRow>();
    }

    /// <summary>
    /// Builds the property list Explorer shows in its Details pane for a given file.
    ///
    /// The set of properties is not hardcoded: Shell exposes, per file type, the very
    /// list the Details pane uses through the System.PropList.PreviewDetails property.
    /// Values come from the property system's own formatters, so they match Explorer's
    /// text (sizes, dates, durations, dimensions, ...) exactly; labels are derived from
    /// the canonical property names (with overrides for names that differ from their
    /// label), because IPropertyDescription::GetDisplayName returns localized resource
    /// IDs rather than strings on current Windows builds.
    ///
    /// This runs entirely in-process (propsys), which is far cheaper than the old
    /// approach of making ~300 cross-process Shell.Application calls per selection.
    /// </summary>
    internal static class ShellDetailsReader
    {
        private const uint GpsDefault = 0;
        private const uint PdfDefault = 0;
        private const ushort VtEmpty = 0;
        private const ushort VtBstr = 8;
        private const ushort VtLpwstr = 31;
        private const ushort VtVectorLpwstr = 0x101F;

        private static readonly ConcurrentDictionary<string, string> LabelCache =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, PropertyKey?> KeyCache =
            new ConcurrentDictionary<string, PropertyKey?>(StringComparer.OrdinalIgnoreCase);

        public static FileMetadata GetDetails(string filePath)
        {
            var metadata = new FileMetadata { FileName = GetDisplayName(filePath) };
            IPropertyStore store = null;
            var iid = typeof(IPropertyStore).GUID;

            try
            {
                if (SHGetPropertyStoreFromParsingName(filePath, IntPtr.Zero, GpsDefault, ref iid, out store) < 0)
                    store = null;
            }
            catch
            {
                store = null;
            }

            if (store == null)
            {
                AddFallbackRows(metadata, filePath);
                return metadata;
            }

            try
            {
                metadata.TypeText = FormatValue(store, "System.ItemTypeText");

                string list = ReadRawString(store, "System.PropList.PreviewDetails");
                if (string.IsNullOrWhiteSpace(list))
                    list = "System.DateModified;System.Size;System.DateCreated";

                AddRows(store, list, metadata.Rows);
            }
            catch
            {
                // Keep whatever was gathered; a details failure must never break preview.
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }

            if (metadata.Rows.Count == 0)
                AddFallbackRows(metadata, filePath);

            if (string.IsNullOrEmpty(metadata.TypeText) && Directory.Exists(filePath))
                metadata.TypeText = "File folder";

            return metadata;
        }

        private static string GetDisplayName(string path)
        {
            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? path : name;
        }

        private static void AddRows(IPropertyStore store, string list, List<PropertyRow> rows)
        {
            var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string rawToken in list.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = rawToken.Trim();
                if (name.Length == 0)
                    continue;
                if (name[0] == '*')
                    name = name.Substring(1);
                if (name.StartsWith("prop:", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(5);
                name = name.Trim().Trim('"');
                if (name.Length == 0)
                    continue;

                if (name.StartsWith("System.PropGroup.", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.StartsWith("System.PropList.", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.Equals("System.ItemNameDisplay", StringComparison.OrdinalIgnoreCase))
                    continue;

                string value = FormatValue(store, name);
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                if (value.Equals("Unrated", StringComparison.OrdinalIgnoreCase))
                    continue;

                string label = GetLabel(name);
                if (string.IsNullOrEmpty(label) || !seenLabels.Add(label))
                    continue;

                rows.Add(new PropertyRow { Label = label, Value = value });
            }
        }

        private static void AddFallbackRows(FileMetadata metadata, string filePath)
        {
            try
            {
                if (Directory.Exists(filePath))
                {
                    var directory = new DirectoryInfo(filePath);
                    metadata.Rows.Add(new PropertyRow
                    {
                        Label = "Date modified",
                        Value = directory.LastWriteTime.ToString("g")
                    });
                    metadata.Rows.Add(new PropertyRow
                    {
                        Label = "Date created",
                        Value = directory.CreationTime.ToString("g")
                    });
                    return;
                }

                var info = new FileInfo(filePath);
                metadata.Rows.Add(new PropertyRow { Label = "Size", Value = FormatFileSize(info.Length) });
                metadata.Rows.Add(new PropertyRow
                {
                    Label = "Date modified",
                    Value = info.LastWriteTime.ToString("g")
                });
            }
            catch
            {
                // Nothing useful to show.
            }
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return bytes + " bytes";
            if (bytes < 1024 * 1024) return (bytes / 1024) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("0.##") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.##") + " GB";
        }

        private static string FormatValue(IPropertyStore store, string canonicalName)
        {
            PropertyKey? resolved = ResolveKey(canonicalName);
            if (resolved == null)
                return null;

            PropertyKey key = resolved.Value;
            PropVariant variant;
            if (store.GetValue(ref key, out variant) < 0)
                return null;

            try
            {
                if (variant.Vt == VtEmpty)
                    return null;

                var buffer = new StringBuilder(512);
                if (PSFormatForDisplay(ref key, ref variant, PdfDefault, buffer, (uint)buffer.Capacity) < 0)
                    return null;

                return RemoveDirectionalMarks(buffer.ToString()).Trim();
            }
            finally
            {
                PropVariantClear(ref variant);
            }
        }

        /// <summary>
        /// Tags already embedded in the file, exactly as Explorer's Details pane shows
        /// them ("Tags" row). Reads System.Keywords, which the shell photo/media property
        /// handlers project from EXIF XPKeywords, XMP dc:subject and similar fields.
        /// </summary>
        public static string[] GetKeywords(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || Directory.Exists(filePath))
                return new string[0];

            IPropertyStore store = null;
            var iid = typeof(IPropertyStore).GUID;

            try
            {
                if (SHGetPropertyStoreFromParsingName(filePath, IntPtr.Zero, GpsDefault, ref iid, out store) < 0)
                    store = null;
            }
            catch
            {
                store = null;
            }

            if (store == null)
                return new string[0];

            try
            {
                string[] keywords = ReadStringArray(store, "System.Keywords");
                if (keywords.Length > 0)
                    return keywords;
            }
            catch
            {
                // Fall through to reading the metadata directly.
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }

            // The shell ignores EXIF XPKeywords for JPEGs, which is what most taggers
            // (and Explorer's own Tags field) write, so look inside the file.
            return EmbeddedTagsReader.Read(filePath);
        }

        private static string[] ReadStringArray(IPropertyStore store, string canonicalName)
        {
            PropertyKey? resolved = ResolveKey(canonicalName);
            if (resolved == null)
                return new string[0];

            PropertyKey key = resolved.Value;
            PropVariant variant;
            if (store.GetValue(ref key, out variant) < 0)
                return new string[0];

            try
            {
                if (variant.Vt == VtVectorLpwstr && variant.VectorElements != IntPtr.Zero)
                {
                    int count = (int)variant.VectorCount;
                    if (count <= 0)
                        return new string[0];
                    if (count > 4096)
                        count = 4096;

                    var values = new List<string>(count);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr element = Marshal.ReadIntPtr(
                            variant.VectorElements, i * IntPtr.Size);
                        if (element == IntPtr.Zero)
                            continue;

                        string text = Marshal.PtrToStringUni(element);
                        if (!string.IsNullOrWhiteSpace(text))
                            values.Add(text.Trim());
                    }
                    return values.ToArray();
                }

                if (variant.Vt == VtLpwstr && variant.Pointer != IntPtr.Zero)
                    return SplitKeywords(Marshal.PtrToStringUni(variant.Pointer));

                if (variant.Vt == VtBstr && variant.Pointer != IntPtr.Zero)
                    return SplitKeywords(Marshal.PtrToStringBSTR(variant.Pointer));

                return new string[0];
            }
            finally
            {
                PropVariantClear(ref variant);
            }
        }

        // Some property handlers flatten the list into one delimited string.
        private static string[] SplitKeywords(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new string[0];

            var values = new List<string>();
            foreach (string part in text.Split(';'))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0)
                    values.Add(trimmed);
            }
            return values.ToArray();
        }

        private static string ReadRawString(IPropertyStore store, string canonicalName)
        {
            PropertyKey? resolved = ResolveKey(canonicalName);
            if (resolved == null)
                return null;

            PropertyKey key = resolved.Value;
            PropVariant variant;
            if (store.GetValue(ref key, out variant) < 0)
                return null;

            try
            {
                if (variant.Vt == VtLpwstr && variant.Pointer != IntPtr.Zero)
                    return Marshal.PtrToStringUni(variant.Pointer);
                return null;
            }
            finally
            {
                PropVariantClear(ref variant);
            }
        }

        private static string GetLabel(string canonicalName)
        {
            string cached;
            if (LabelCache.TryGetValue(canonicalName, out cached))
                return cached;

            string overridden;
            string label = LabelOverrides.TryGetValue(canonicalName, out overridden)
                ? overridden
                : SentenceCase(Humanize(canonicalName));

            LabelCache[canonicalName] = label;
            return label;
        }

        private static readonly Dictionary<string, string> LabelOverrides =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "System.Media.Duration", "Length" },
                { "System.Document.DateCreated", "Content created" },
                { "System.Photo.CameraManufacturer", "Camera maker" },
                { "System.Photo.PeopleNames", "People" },
                { "System.Photo.FNumber", "F-stop" },
                { "System.Keywords", "Tags" },
                { "System.Comment", "Comments" },
                { "System.Author", "Authors" },
                { "System.Music.Artist", "Contributing artists" },
                { "System.Music.AlbumTitle", "Album" },
                { "System.Music.Genre", "Genre" },
                { "System.Media.Year", "Year" },
                { "System.Media.SubTitle", "Subtitle" },
                { "System.Video.EncodingBitrate", "Data rate" },
                { "System.Video.TotalBitrate", "Total bitrate" },
                { "System.Audio.EncodingBitrate", "Bit rate" },
                { "System.Audio.SampleRate", "Sample rate" },
                { "System.Audio.ChannelCount", "Channels" },
                { "System.Image.HorizontalSize", "Width" },
                { "System.Image.VerticalSize", "Height" },
                { "System.OfflineAvailability", "Availability" },
                { "System.OfflineStatus", "Status" },
                { "System.StorageProviderState", "Status" }
            };

        private static PropertyKey? ResolveKey(string canonicalName)
        {
            PropertyKey? cached;
            if (KeyCache.TryGetValue(canonicalName, out cached))
                return cached;

            PropertyKey key;
            if (PSGetPropertyKeyFromName(canonicalName, out key) < 0 || key.FormatId == Guid.Empty)
            {
                KeyCache[canonicalName] = null;
                return null;
            }

            KeyCache[canonicalName] = key;
            return key;
        }

        /// <summary>
        /// The property formatters wrap numbers and dates in invisible bidi controls
        /// (e.g. U+202A) for right-to-left layouts. Explorer hides them, WinForms text
        /// rendering does not always, so drop them.
        /// </summary>
        private static string RemoveDirectionalMarks(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\u200E' || c == '\u200F' ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069'))
                    continue;
                builder.Append(c);
            }

            return builder.ToString();
        }

        private static string Humanize(string canonicalName)
        {
            int dot = canonicalName.LastIndexOf('.');
            string name = dot >= 0 ? canonicalName.Substring(dot + 1) : canonicalName;

            var builder = new StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (i > 0 && char.IsUpper(c))
                {
                    char previous = name[i - 1];
                    bool afterLower = char.IsLower(previous) || char.IsDigit(previous);
                    bool endOfAcronym = char.IsUpper(previous) &&
                                        i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (afterLower || endOfAcronym)
                        builder.Append(' ');
                }

                builder.Append(c);
            }

            return builder.ToString();
        }

        /// <summary>
        /// Explorer labels use sentence case ("Date modified", "Shared with", "Frame rate"),
        /// not title case, so lowercase the words after the first unless they are acronyms.
        /// </summary>
        private static string SentenceCase(string text)
        {
            int firstSpace = text.IndexOf(' ');
            if (firstSpace < 0)
                return text;

            var builder = new StringBuilder(text.Length);
            builder.Append(text, 0, firstSpace + 1);

            int index = firstSpace + 1;
            while (index < text.Length)
            {
                int end = text.IndexOf(' ', index);
                if (end < 0)
                    end = text.Length;

                string word = text.Substring(index, end - index);
                builder.Append(IsAcronym(word) ? word : word.ToLowerInvariant());

                if (end < text.Length)
                    builder.Append(' ');

                index = end + 1;
            }

            return builder.ToString();
        }

        private static bool IsAcronym(string word)
        {
            if (word.Length < 2)
                return false;

            foreach (char c in word)
            {
                if (!char.IsUpper(c) && !char.IsDigit(c))
                    return false;
            }

            return true;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
        }

        // 24 bytes on x64 (16 on x86); the only union members read here are the
        // LPWSTR pointer and numeric payloads, both living at offset 8.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Vt;
            [FieldOffset(2)] public ushort Reserved1;
            [FieldOffset(4)] public ushort Reserved2;
            [FieldOffset(6)] public ushort Reserved3;
            [FieldOffset(8)] public IntPtr Pointer;
            [FieldOffset(8)] public long Int64;
            [FieldOffset(8)] public double Double;
            [FieldOffset(8)] public uint VectorCount;
            // x64 layout of a CA* vector: count at 8, element array padded to 16.
            [FieldOffset(16)] public IntPtr VectorElements;
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint propertyCount);
            [PreserveSig] int GetAt(uint propertyIndex, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHGetPropertyStoreFromParsingName(
            string path, IntPtr bindContext, uint flags, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("propsys.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);

        [DllImport("propsys.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int PSFormatForDisplay(
            ref PropertyKey key, ref PropVariant value, uint formatFlags,
            [Out] StringBuilder text, uint textLength);

        [DllImport("ole32.dll", PreserveSig = true)]
        private static extern int PropVariantClear(ref PropVariant value);
    }
}
