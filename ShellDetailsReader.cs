using System;
using System.Collections.Generic;
using System.IO;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Reads the same "detail" properties Explorer's own Details pane/view shows for a
    /// file, by asking the Shell.Application COM object directly (Folder.GetDetailsOf) -
    /// the same mechanism Explorer itself uses. This means the fields that come back are
    /// automatically appropriate for the file's type (video gets Duration/Frame rate/
    /// Dimensions, photos get camera info, etc.) without us hardcoding a field list per type.
    /// </summary>
    internal static class ShellDetailsReader
    {
        public static List<(string Label, string Value)> GetDetails(string filePath)
        {
            var result = new List<(string, string)>();
            try
            {
                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return result;

                dynamic shell = Activator.CreateInstance(shellType);
                dynamic folder = shell.NameSpace(Path.GetDirectoryName(filePath));
                if (folder == null) return result;

                dynamic item = folder.ParseName(Path.GetFileName(filePath));
                if (item == null) return result;

                // Explorer exposes up to ~300 possible detail columns; only the ones
                // relevant to this particular file's type actually return a value.
                // Column 0 (Name) is skipped - we show the file name separately, above.
                for (int i = 1; i < 300; i++)
                {
                    string header;
                    string value;
                    try
                    {
                        header = folder.GetDetailsOf(null, i);
                        value = folder.GetDetailsOf(item, i);
                    }
                    catch
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(value))
                        continue;

                    result.Add((header, value));
                }
            }
            catch
            {
                // Shell.Application unavailable or the COM call failed - return whatever
                // (possibly nothing) was gathered so far rather than throw.
            }

            return result;
        }
    }
}
