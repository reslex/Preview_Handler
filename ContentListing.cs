using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using SharpCompress.Archives;

namespace VideoPreviewHandler
{
    /// <summary>
    /// One row of a folder or archive listing.
    /// </summary>
    internal sealed class ContentItem
    {
        public string Name;
        public string FullName;       // file system path, or normalized archive entry key
        public string Extension;      // lower case, including the dot; empty for folders
        public bool IsDirectory;
        public bool IsArchiveFolder;  // folder that only exists inside an archive
        public long Size;
        public int ChildCount;
        public DateTime? Modified;

        public int Index;
        public Bitmap Thumbnail;
        public bool ThumbnailRequested;
        public int ThumbnailAttempts;

        public bool IsVideo => MediaTypes.IsVideo(Extension);
        public bool IsImage => MediaTypes.IsImage(Extension);
        public bool IsIcon => MediaTypes.IsIcon(Extension);

        public string MetaText
        {
            get
            {
                if (IsDirectory)
                {
                    if (IsArchiveFolder && ChildCount > 0)
                        return ChildCount + (ChildCount == 1 ? " file · " : " files · ") + FileSize.Format(Size);
                    return "Folder";
                }

                return FileSize.Format(Size);
            }
        }
    }

    internal sealed class ContentListing
    {
        public string Title;
        public string Note;
        public bool Truncated;
        public bool IsArchive;
        public readonly List<ContentItem> Items = new List<ContentItem>();

        public int FolderCount
        {
            get
            {
                int count = 0;
                foreach (ContentItem item in Items)
                    if (item.IsDirectory) count++;
                return count;
            }
        }

        public int FileCount => Items.Count - FolderCount;
    }

    internal static class FileSize
    {
        public static string Format(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.#") + " GB";
        }
    }

    internal static class ItemOrder
    {
        public static int Compare(ContentItem left, ContentItem right)
        {
            if (left.IsDirectory != right.IsDirectory)
                return left.IsDirectory ? -1 : 1;

            return NaturalCompare(left.Name, right.Name);
        }

        private static int NaturalCompare(string left, string right)
        {
            try
            {
                return StrCmpLogicalW(left ?? string.Empty, right ?? string.Empty);
            }
            catch
            {
                return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string left, string right);
    }

    /// <summary>
    /// Lists the immediate children of a directory (files and folders), the same set
    /// Explorer shows when the folder itself is opened.
    /// </summary>
    internal static class FolderContents
    {
        public static ContentListing List(string path)
        {
            var listing = new ContentListing();

            var directory = new DirectoryInfo(path);
            listing.Title = directory.Name.Length > 0 ? directory.Name : path;

            foreach (FileSystemInfo info in directory.EnumerateFileSystemInfos())
            {
                try
                {
                    bool isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                    var item = new ContentItem
                    {
                        Name = info.Name,
                        FullName = info.FullName,
                        Extension = isDirectory ? string.Empty : info.Extension,
                        IsDirectory = isDirectory,
                        Modified = info.LastWriteTime
                    };

                    if (!isDirectory)
                    {
                        try { item.Size = ((FileInfo)info).Length; } catch { }
                    }

                    listing.Items.Add(item);
                }
                catch (Exception)
                {
                    // An entry can disappear or deny access while we enumerate; skip it.
                }
            }

            listing.Items.Sort(ItemOrder.Compare);
            return listing;
        }
    }

    /// <summary>
    /// Lists the top-level entries of an archive. Only names and sizes are read here;
    /// entry contents are extracted on demand for thumbnails, so huge archives still
    /// list instantly.
    /// </summary>
    internal static class ArchiveContents
    {
        private const int MaxItems = 20000;
        private const long MaxThumbnailBytes = 24L * 1024 * 1024;

        // SharpCompress opens a path itself without delete sharing, which stops the user
        // from renaming or deleting the archive while its contents are previewed.
        private static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        }

        public static ContentListing List(string path)
        {
            TopLevel top = ReadTopLevel(path, null, out int entryCount);

            string note = null;
            if (top.Folders.Count == 1 && top.Files.Count == 0 && top.Folders[0].Name.Length > 0)
            {
                // Most archives wrap everything in one folder; descend into it so the
                // user sees the actual contents instead of a single folder entry.
                TopLevel inner = ReadTopLevel(path, top.Folders[0].Name, out entryCount);
                if (inner.Files.Count > 0 || inner.Folders.Count > 0)
                {
                    top = inner;
                    note = "in " + top.RootName;
                }
            }

            var listing = new ContentListing
            {
                Title = Path.GetFileName(path),
                Note = note,
                Truncated = entryCount >= MaxItems,
                IsArchive = true
            };

            listing.Items.AddRange(top.Folders);
            listing.Items.AddRange(top.Files);
            listing.Items.Sort(ItemOrder.Compare);
            return listing;
        }

        public static Bitmap GetThumbnail(string archivePath, ContentItem item, int size)
        {
            if (item == null || size <= 0)
                return null;

            try
            {
                using (FileStream stream = OpenShared(archivePath))
                using (IArchive archive = ArchiveFactory.OpenArchive(stream))
                {
                    foreach (IArchiveEntry entry in archive.Entries)
                    {
                        if (entry.IsDirectory)
                            continue;
                        if (!string.Equals(NormalizeKey(entry.Key), item.FullName, StringComparison.Ordinal))
                            continue;
                        if (entry.Size <= 0 || entry.Size > MaxThumbnailBytes)
                            return null;

                        using (Stream entryStream = entry.OpenEntryStream())
                        using (var memory = new MemoryStream((int)Math.Min(entry.Size, MaxThumbnailBytes)))
                        {
                            entryStream.CopyTo(memory);
                            memory.Position = 0;

                            if (item.IsIcon)
                                return LoadIcon(memory, size);

                            using (Image image = Image.FromStream(memory, false, false))
                                return NativeThumbnail.ScaleToFit(image, size, size);
                        }
                    }
                }
            }
            catch
            {
                // Encrypted or damaged entry: fall back to the type icon.
            }

            return null;
        }

        private static Bitmap LoadIcon(Stream stream, int size)
        {
            try
            {
                using (var icon = new Icon(stream, new Size(size, size)))
                    return icon.ToBitmap();
            }
            catch
            {
                stream.Position = 0;
                using (var icon = new Icon(stream))
                    return icon.ToBitmap();
            }
        }

        private sealed class TopLevel
        {
            public string RootName;
            public readonly Dictionary<string, ContentItem> FolderMap =
                new Dictionary<string, ContentItem>(StringComparer.OrdinalIgnoreCase);
            public readonly List<ContentItem> Folders = new List<ContentItem>();
            public readonly List<ContentItem> Files = new List<ContentItem>();
        }

        private static TopLevel ReadTopLevel(string path, string prefix, out int entryCount)
        {
            var top = new TopLevel { RootName = prefix };

            using (FileStream stream = OpenShared(path))
            using (IArchive archive = ArchiveFactory.OpenArchive(stream))
            {
                entryCount = 0;

                foreach (IArchiveEntry entry in archive.Entries)
                {
                    if (entryCount >= MaxItems)
                        break;

                    string key = NormalizeKey(entry.Key);
                    if (key.Length == 0)
                        continue;

                    string relative = key;
                    if (prefix != null)
                    {
                        if (!key.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        relative = key.Substring(prefix.Length + 1);
                    }

                    string[] segments = relative.Split('/');
                    if (segments.Length == 0)
                        continue;

                    string name = segments[0];
                    if (name.Length == 0)
                        continue;

                    entryCount++;

                    if (segments.Length == 1 && !entry.IsDirectory)
                    {
                        top.Files.Add(new ContentItem
                        {
                            Name = name,
                            FullName = key,
                            Extension = Path.GetExtension(name),
                            IsDirectory = false,
                            Size = entry.Size,
                            Modified = entry.LastModifiedTime
                        });
                        continue;
                    }

                    if (!top.FolderMap.TryGetValue(name, out ContentItem folder))
                    {
                        folder = new ContentItem
                        {
                            Name = name,
                            FullName = key,
                            Extension = string.Empty,
                            IsDirectory = true,
                            IsArchiveFolder = true
                        };
                        top.FolderMap[name] = folder;
                        top.Folders.Add(folder);
                    }

                    if (!entry.IsDirectory)
                    {
                        folder.Size += entry.Size;
                        folder.ChildCount++;
                        DateTime? modified = entry.LastModifiedTime;
                        if (modified.HasValue &&
                            (!folder.Modified.HasValue || modified.Value > folder.Modified.Value))
                        {
                            folder.Modified = modified;
                        }
                    }
                }
            }

            return top;
        }

        private static string NormalizeKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return string.Empty;

            string normalized = key.Replace('\\', '/').TrimStart('/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized.Substring(2);
            return normalized.TrimEnd('/');
        }
    }
}
