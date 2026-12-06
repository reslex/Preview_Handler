using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VideoPreviewHandler
{
    internal sealed class ImportedTagGroup
    {
        public string Name;
        public List<string> Tags = new List<string>();
    }

    /// <summary>
    /// Reads a tag catalog out of an SQLite database using the winsqlite3.dll that
    /// ships with Windows, so importing needs no extra dependency. Files are opened
    /// read-only; nothing in the catalog is built into the app itself.
    ///
    /// Recognised layout (the common "groups + tags" shape):
    ///   groups(id, name, order_idx) and tags(id, group_id, name, use_count)
    /// </summary>
    internal static class TagDbImporter
    {
        private const int SqliteOk = 0;
        private const int SqliteRow = 100;
        private const int SqliteDone = 101;
        private const int OpenReadOnly = 0x00000001;

        public static ImportedTagGroup[] Read(string path, out string error)
        {
            error = null;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = "The database file was not found.";
                return null;
            }

            IntPtr db = IntPtr.Zero;
            try
            {
                int result = sqlite3_open_v2(Utf8(path), out db, OpenReadOnly, IntPtr.Zero);
                if (result != SqliteOk)
                {
                    error = "Could not open the database: " + ErrorMessage(db);
                    Close(ref db);
                    return null;
                }

                if (!HasTable(db, "groups") || !HasTable(db, "tags"))
                {
                    error = "This database has no groups/tags tables.";
                    Close(ref db);
                    return null;
                }

                ImportedTagGroup[] groups =
                    ReadJoined(db) ?? ReadSeparate(db);

                if (groups == null)
                {
                    error = "The tags table could not be read.";
                    Close(ref db);
                    return null;
                }

                Close(ref db);
                return groups;
            }
            catch (Exception ex)
            {
                Close(ref db);
                error = ex.Message;
                return null;
            }
        }

        // One pass keeps the group order from the "groups" table.
        private static ImportedTagGroup[] ReadJoined(IntPtr db)
        {
            const string sql =
                "SELECT g.name, t.name FROM groups g JOIN tags t ON t.group_id = g.id " +
                "ORDER BY g.order_idx, g.id, t.use_count DESC, t.id";

            ImportedTagGroup[] groups = Collect(db, sql);
            if (groups != null)
                return groups;

            return Collect(db,
                "SELECT g.name, t.name FROM groups g JOIN tags t ON t.group_id = g.id " +
                "ORDER BY g.id, t.id");
        }

        private static ImportedTagGroup[] ReadSeparate(IntPtr db)
        {
            return Collect(db,
                "SELECT g.name, t.name FROM tags t JOIN groups g ON g.id = t.group_id " +
                "ORDER BY g.id, t.id");
        }

        private static ImportedTagGroup[] Collect(IntPtr db, string sql)
        {
            IntPtr statement = IntPtr.Zero;
            try
            {
                if (sqlite3_prepare_v2(db, Utf8(sql), -1, out statement, IntPtr.Zero) != SqliteOk)
                    return null;

                var groups = new List<ImportedTagGroup>();
                ImportedTagGroup current = null;

                while (sqlite3_step(statement) == SqliteRow)
                {
                    string groupName = ColumnText(statement, 0);
                    string tagName = ColumnText(statement, 1);

                    if (string.IsNullOrEmpty(groupName))
                        groupName = TagStore.ImportedGroupName;

                    if (current == null ||
                        !string.Equals(current.Name, groupName, StringComparison.Ordinal))
                    {
                        current = new ImportedTagGroup { Name = groupName };
                        groups.Add(current);
                    }

                    if (!string.IsNullOrEmpty(tagName))
                        current.Tags.Add(tagName);
                }

                return groups.ToArray();
            }
            finally
            {
                if (statement != IntPtr.Zero)
                    sqlite3_finalize(statement);
            }
        }

        private static bool HasTable(IntPtr db, string table)
        {
            IntPtr statement = IntPtr.Zero;
            try
            {
                if (sqlite3_prepare_v2(db,
                        Utf8("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?"),
                        -1, out statement, IntPtr.Zero) != SqliteOk)
                    return false;

                // SQLITE_TRANSIENT: sqlite copies the text before returning.
                if (sqlite3_bind_text(statement, 1, Utf8(table), -1, new IntPtr(-1)) != SqliteOk)
                    return false;

                return sqlite3_step(statement) == SqliteRow;
            }
            finally
            {
                if (statement != IntPtr.Zero)
                    sqlite3_finalize(statement);
            }
        }

        private static string ColumnText(IntPtr statement, int index)
        {
            IntPtr text = sqlite3_column_text(statement, index);
            if (text == IntPtr.Zero)
                return null;

            int length = sqlite3_column_bytes(statement, index);
            if (length <= 0)
                return null;

            var bytes = new byte[length];
            Marshal.Copy(text, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        private static void Close(ref IntPtr db)
        {
            if (db == IntPtr.Zero)
                return;

            try { sqlite3_close(db); } catch { }
            db = IntPtr.Zero;
        }

        private static string ErrorMessage(IntPtr db)
        {
            if (db == IntPtr.Zero)
                return "unknown error";

            try
            {
                IntPtr message = sqlite3_errmsg(db);
                if (message == IntPtr.Zero)
                    return "unknown error";

                return Marshal.PtrToStringAnsi(message) ?? "unknown error";
            }
            catch
            {
                return "unknown error";
            }
        }

        private static byte[] Utf8(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            var terminated = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, terminated, 0, bytes.Length);
            return terminated;
        }

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_open_v2(
            byte[] fileName, out IntPtr db, int flags, IntPtr vfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_close(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_prepare_v2(
            IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_bind_text(
            IntPtr statement, int index, byte[] value, int bytes, IntPtr destructor);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_step(IntPtr statement);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_finalize(IntPtr statement);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern IntPtr sqlite3_column_text(IntPtr statement, int index);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern int sqlite3_column_bytes(IntPtr statement, int index);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, PreserveSig = true)]
        private static extern IntPtr sqlite3_errmsg(IntPtr db);
    }
}
