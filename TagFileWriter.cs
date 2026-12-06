using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Writes the assigned tag names into the file's own metadata through the Windows
    /// Property System (System.Keywords) - the same property Explorer's Tags field and
    /// the Details pane edit. Formats without a writable property handler fail with a
    /// readable message instead of silently keeping the tags only in this pane.
    /// </summary>
    internal static class TagFileWriter
    {
        private const uint GpsReadWrite = 0x2;
        private const ushort VtVectorLpwstr = 0x101F;

        /// <summary>
        /// Replaces the file's keyword list with <paramref name="tags"/>. An empty list
        /// clears the property. Returns false and sets <paramref name="error"/> when
        /// Windows cannot write this file type or the file cannot be opened.
        /// </summary>
        public static bool TryWrite(string path, IList<string> tags, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path))
                return true;

            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name))
                name = path;

            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                {
                    error = "\"" + name + "\" has the read-only attribute set. " +
                            "Clear it in the file's Properties and try again.";
                    return false;
                }
            }
            catch
            {
                // Let the property system produce the real error below.
            }

            IPropertyStore store = null;
            Guid iid = typeof(IPropertyStore).GUID;
            int hr;

            try
            {
                hr = SHGetPropertyStoreFromParsingName(
                    path, IntPtr.Zero, GpsReadWrite, ref iid, out store);
            }
            catch (Exception ex)
            {
                hr = ex.HResult;
                store = null;
            }

            if (hr < 0 || store == null)
            {
                error = Describe(hr, path);
                return false;
            }

            try
            {
                PropertyKey key;
                hr = PSGetPropertyKeyFromName("System.Keywords", out key);
                if (hr < 0)
                {
                    error = Describe(hr, path);
                    return false;
                }

                PropVariant value = CreateStringVector(tags);
                try
                {
                    hr = store.SetValue(ref key, ref value);
                }
                finally
                {
                    // SetValue copies the value into the store, so our buffer is still ours.
                    PropVariantClear(ref value);
                }

                if (hr < 0)
                {
                    error = Describe(hr, path);
                    return false;
                }

                hr = store.Commit();
                if (hr < 0)
                {
                    error = Describe(hr, path);
                    return false;
                }

                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        private static PropVariant CreateStringVector(IList<string> tags)
        {
            var value = new PropVariant();

            if (tags == null || tags.Count == 0)
                return value; // VT_EMPTY removes the property

            int count = tags.Count;
            IntPtr elements = Marshal.AllocCoTaskMem(count * IntPtr.Size);
            for (int i = 0; i < count; i++)
            {
                IntPtr text = Marshal.StringToCoTaskMemUni(tags[i] ?? string.Empty);
                Marshal.WriteIntPtr(elements, i * IntPtr.Size, text);
            }

            value.Vt = VtVectorLpwstr;
            value.VectorCount = (uint)count;
            value.VectorElements = elements;
            return value;
        }

        private static string Describe(int hr, string path)
        {
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name))
                name = path;

            switch ((uint)hr)
            {
                case 0x80070005:
                    return "Windows denied write access to \"" + name + "\". The file or " +
                           "its folder is protected, or the preview host is still running " +
                           "in Windows' restricted container.";
                case 0x80070020:
                case 0x80070021:
                    return "\"" + name + "\" is open in another program that keeps it locked.";
                case 0x80070032:
                case 0x80004005:
                case 0x80070057:
                case 0x8007000D:
                    return "Windows has no writable tag support for this file type (\"" +
                           name + "\").";
            }

            return "Windows could not write tags into \"" + name + "\" (0x" +
                   hr.ToString("X8") + ").";
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
        }

        // x64 PROPVARIANT, 24 bytes; a CA* vector stores its count at 8 and the
        // element array at 16.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Vt;
            [FieldOffset(8)] public IntPtr Pointer;
            [FieldOffset(8)] public uint VectorCount;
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

        [DllImport("ole32.dll", PreserveSig = true)]
        private static extern int PropVariantClear(ref PropVariant value);
    }
}
