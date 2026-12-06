using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Asks Explorer's own thumbnail providers for an image of a file. This is what makes
    /// "preview anything" possible: for types this handler cannot render itself (PDF,
    /// Office documents, archives, fonts, ...) the shell supplies the same thumbnail
    /// Explorer shows in its icon/thumbnail view, and the preview panel displays it large.
    /// </summary>
    internal static class NativeThumbnail
    {
        private const uint SiigbfBiggerSizeOk = 0x00000001;
        private const uint SiigbfThumbnailOnly = 0x00000008;

        public static Bitmap Get(string path, int width, int height)
        {
            IntPtr bitmapHandle = IntPtr.Zero;
            IShellItemImageFactory factory = null;

            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) >= 0 && factory != null)
                {
                    var size = new NativeSize { Width = width, Height = height };
                    if (factory.GetImage(size, SiigbfBiggerSizeOk | SiigbfThumbnailOnly,
                            out bitmapHandle) >= 0 && bitmapHandle != IntPtr.Zero)
                    {
                        Bitmap thumbnail = Convert(bitmapHandle);
                        if (thumbnail != null)
                            return thumbnail;
                    }
                }
            }
            catch
            {
                // Fall through to the icon fallback below.
            }
            finally
            {
                if (bitmapHandle != IntPtr.Zero)
                    DeleteObject(bitmapHandle);
                if (factory != null)
                    Marshal.ReleaseComObject(factory);
            }

            return GetIcon(path);
        }

        private static Bitmap GetIcon(string path)
        {
            try
            {
                var info = new ShellFileInfo();
                IntPtr result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(typeof(ShellFileInfo)),
                    ShgfiSysIconIndex);
                if (result == IntPtr.Zero)
                    return null;

                return GetSystemIconBitmap(info.IconIndex);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The real icon Windows shows for this path (custom folder icons included),
        /// scaled into a square of the requested size.
        /// </summary>
        public static Bitmap GetIcon(string path, bool isDirectory, int size)
        {
            try
            {
                var info = new ShellFileInfo();
                IntPtr result = SHGetFileInfo(path, isDirectory ? FileAttributeDirectory : 0,
                    ref info, (uint)Marshal.SizeOf(typeof(ShellFileInfo)), ShgfiSysIconIndex);
                if (result == IntPtr.Zero)
                    return null;

                using (Bitmap icon = GetSystemIconBitmap(info.IconIndex))
                    return icon == null ? null : ScaleToFit(icon, size, size);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Generic folder icon, used for folders that only exist inside an archive.
        /// </summary>
        public static Bitmap GetFolderIcon(int size)
        {
            return GetCachedTypeIcon("folder|" + size, "folder", FileAttributeDirectory, size);
        }

        /// <summary>
        /// Icon for a file type without touching the disk, used for archive entries.
        /// Cached per extension and size.
        /// </summary>
        public static Bitmap GetTypeIcon(string extension, int size)
        {
            string ext = (extension ?? string.Empty).ToLowerInvariant();
            return GetCachedTypeIcon("type|" + ext + "|" + size, "file" + ext, FileAttributeNormal, size);
        }

        private static readonly ConcurrentDictionary<string, Bitmap> TypeIconCache =
            new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        // The system image list is a single shared COM object; concurrent GetIcon calls
        // from preview worker threads occasionally fail, so icon extraction is serialized.
        private static readonly object IconGate = new object();

        private static Bitmap GetCachedTypeIcon(string cacheKey, string fakeName, uint attributes, int size)
        {
            if (size <= 0)
                return null;

            Bitmap cached;
            if (TypeIconCache.TryGetValue(cacheKey, out cached))
                return cached;

            try
            {
                var info = new ShellFileInfo();
                IntPtr result = SHGetFileInfo(fakeName, attributes,
                    ref info, (uint)Marshal.SizeOf(typeof(ShellFileInfo)),
                    ShgfiSysIconIndex | ShgfiUseFileAttributes);
                if (result == IntPtr.Zero)
                    return null;

                using (Bitmap icon = GetSystemIconBitmap(info.IconIndex))
                {
                    Bitmap scaled = icon == null ? null : ScaleToFit(icon, size, size);
                    if (scaled != null)
                        TypeIconCache[cacheKey] = scaled;
                    return scaled;
                }
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap GetSystemIconBitmap(int iconIndex)
        {
            lock (IconGate)
            {
                Guid iid = typeof(IImageList).GUID;
                IImageList list;
                if (SHGetImageList(ShilJumbo, ref iid, out list) < 0 || list == null)
                    return null;

                try
                {
                    IntPtr iconHandle;
                    if (list.GetIcon(iconIndex, IldTransparent, out iconHandle) < 0 ||
                        iconHandle == IntPtr.Zero)
                    {
                        return null;
                    }

                    try
                    {
                        using (var icon = Icon.FromHandle(iconHandle))
                            return icon.ToBitmap();
                    }
                    finally
                    {
                        DestroyIcon(iconHandle);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(list);
                }
            }
        }

        /// <summary>
        /// Fits an image into a transparent square, preserving the aspect ratio.
        /// Used by both the shell thumbnails and the archive-entry thumbnails.
        /// </summary>
        public static Bitmap ScaleToFit(Image source, int width, int height)
        {
            if (source == null || width <= 0 || height <= 0)
                return null;

            var target = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(target))
            {
                graphics.Clear(Color.Transparent);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = SmoothingMode.HighQuality;

                float scale = Math.Min((float)width / source.Width, (float)height / source.Height);
                int drawWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
                int drawHeight = Math.Max(1, (int)Math.Round(source.Height * scale));
                var destination = new Rectangle(
                    (width - drawWidth) / 2,
                    (height - drawHeight) / 2,
                    drawWidth,
                    drawHeight);

                graphics.DrawImage(source, destination);
            }

            return target;
        }

        // Image.FromHbitmap() drops the alpha plane, which turns the transparent
        // padding around shell icons into a solid black block. Read the DIB bits
        // ourselves so the thumbnail composites cleanly onto the themed background.
        private static Bitmap Convert(IntPtr bitmapHandle)
        {
            NativeBitmap info;
            if (GetObject(bitmapHandle, Marshal.SizeOf(typeof(NativeBitmap)), out info) == 0 ||
                info.BitsPixel != 32)
            {
                using (var source = Image.FromHbitmap(bitmapHandle))
                    return new Bitmap(source);
            }

            int width = info.Width;
            int height = Math.Abs(info.Height);

            if (width <= 0 || height <= 0)
                return null;

            var header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf(typeof(BitmapInfoHeader)),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0
            };

            var pixels = new byte[width * height * 4];
            if (GetDIBits(IntPtr.Zero, bitmapHandle, 0, (uint)height, pixels, ref header, 0) == 0)
            {
                using (var source = Image.FromHbitmap(bitmapHandle))
                    return new Bitmap(source);
            }

            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(pixels, y * width * 4, data.Scan0 + y * data.Stride, width * 4);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            return bitmap;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBitmap
        {
            public int Type;
            public int Width;
            public int Height;
            public int WidthBytes;
            public ushort Planes;
            public ushort BitsPixel;
            public IntPtr Bits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint Size;
            public int Width;
            public int Height;
            public ushort Planes;
            public ushort BitCount;
            public uint Compression;
            public uint SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public uint ClrUsed;
            public uint ClrImportant;
        }

        [DllImport("gdi32.dll")]
        private static extern int GetObject(IntPtr handle, int size, out NativeBitmap bitmap);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr deviceContext, IntPtr bitmap, uint start,
            uint lines, byte[] bits, ref BitmapInfoHeader header, uint usage);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;
        }

        private const uint ShgfiSysIconIndex = 0x00004000;
        private const uint ShgfiUseFileAttributes = 0x00000010;
        private const uint FileAttributeDirectory = 0x00000010;
        private const uint FileAttributeNormal = 0x00000080;
        private const int ShilJumbo = 0x4;
        private const int IldTransparent = 0x1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellFileInfo
        {
            public IntPtr Icon;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string TypeName;
        }

        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            [PreserveSig] int Add(IntPtr image, IntPtr mask, out int index);
            [PreserveSig] int ReplaceIcon(int index, IntPtr icon, out int result);
            [PreserveSig] int SetOverlayImage(int index, int overlay);
            [PreserveSig] int Replace(int index, IntPtr image, IntPtr mask);
            [PreserveSig] int AddMasked(IntPtr image, int maskColor, out int index);
            [PreserveSig] int Draw(IntPtr drawParams);
            [PreserveSig] int Remove(int index);
            [PreserveSig] int GetIcon(int index, int flags, out IntPtr icon);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes,
            ref ShellFileInfo info, uint infoSize, uint flags);

        [DllImport("shell32.dll")]
        private static extern int SHGetImageList(int imageList, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IImageList list);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        [ComImport]
        [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(NativeSize size, uint flags, out IntPtr bitmapHandle);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            string path, IntPtr bindContext, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);
    }
}
