using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VideoPreviewHandler
{
    internal sealed class TextDocument
    {
        public string Text;
        public Encoding Encoding;
        public string NewLine;
        public bool IsReadOnly;
        public long FileLength;
    }

    /// <summary>
    /// Reads and writes plain-text files for the editor view. Keeps the original encoding
    /// and line endings so a save never silently rewrites the file in another format.
    /// </summary>
    internal static class TextFileSupport
    {
        public const long MaxEditableSize = 2 * 1024 * 1024;

        private static readonly HashSet<string> TextExtensions = new HashSet<string>(
            new[]
            {
                ".txt", ".text", ".log", ".md", ".markdown", ".rst", ".adoc",
                ".json", ".jsonc", ".json5", ".xml", ".xaml", ".xsd", ".xsl", ".xslt",
                ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf", ".config", ".properties",
                ".env", ".csv", ".tsv", ".diff", ".patch",
                ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".bash", ".zsh", ".fish",
                ".py", ".pyw", ".rb", ".pl", ".php", ".lua", ".r", ".groovy", ".gradle",
                ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".css", ".scss", ".sass", ".less",
                ".html", ".htm", ".xhtml", ".vue", ".svelte",
                ".cs", ".csx", ".vb", ".fs", ".fsx", ".java", ".kt", ".kts", ".swift",
                ".c", ".h", ".cpp", ".hpp", ".cc", ".hh", ".m", ".mm", ".go", ".rs",
                ".sql", ".graphql", ".gql", ".proto", ".asm",
                ".csproj", ".vbproj", ".fsproj", ".sln", ".props", ".targets", ".nuspec",
                ".resx", ".manifest", ".editorconfig", ".gitattributes", ".gitignore",
                ".srt", ".vtt", ".ass", ".ssa", ".tex", ".bib", ".reg", ".inf"
            },
            StringComparer.OrdinalIgnoreCase);

        public static bool IsTextExtension(string extension)
        {
            return !string.IsNullOrEmpty(extension) && TextExtensions.Contains(extension);
        }

        /// <summary>Extensionless or unusual files: sniff the first block for binary bytes.</summary>
        public static bool LooksLikeText(string path)
        {
            try
            {
                using (var stream = OpenRead(path))
                {
                    if (stream == null)
                        return false;

                    var buffer = new byte[4096];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                        return true;

                    if (HasUtf16Bom(buffer, read))
                        return true;

                    int suspicious = 0;
                    for (int i = 0; i < read; i++)
                    {
                        byte b = buffer[i];
                        if (b == 0)
                            return false;
                        if (b < 0x09 || (b > 0x0D && b < 0x20))
                            suspicious++;
                    }

                    return suspicious * 100 / read < 5;
                }
            }
            catch
            {
                return false;
            }
        }

        public static TextDocument Load(string path)
        {
            var document = new TextDocument();

            using (var stream = OpenRead(path))
            {
                if (stream == null)
                    return null;

                document.FileLength = stream.Length;
                if (stream.Length > MaxEditableSize)
                    return null;

                var buffer = new byte[stream.Length];
                int offset = 0;
                while (offset < buffer.Length)
                {
                    int read = stream.Read(buffer, offset, buffer.Length - offset);
                    if (read <= 0)
                        break;
                    offset += read;
                }

                if (offset < buffer.Length)
                    Array.Resize(ref buffer, offset);

                document.Encoding = DetectEncoding(buffer, out int preambleLength, out bool hadBom);
                string raw = document.Encoding.GetString(buffer, preambleLength, buffer.Length - preambleLength);
                document.NewLine = DetectNewLine(raw);
                // A WinForms TextBox needs CRLF to lay out lines; remember the file's own
                // convention and convert back when saving.
                document.Text = raw.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
                document.IsReadOnly = IsFileReadOnly(path);

                return document;
            }
        }

        public static void Save(string path, string text, TextDocument document)
        {
            if (document.IsReadOnly)
                throw new UnauthorizedAccessException("The file is read-only.");

            if (document.NewLine == "\n")
                text = text.Replace("\r\n", "\n");

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write,
                       FileShare.Read, 64 * 1024))
            {
                var preamble = document.Encoding.GetPreamble();
                if (preamble.Length > 0)
                    stream.Write(preamble, 0, preamble.Length);

                byte[] bytes = document.Encoding.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
            }

            document.Text = text;
        }

        private static FileStream OpenRead(string path)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFileReadOnly(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasUtf16Bom(byte[] buffer, int length)
        {
            if (length < 2)
                return false;
            return (buffer[0] == 0xFF && buffer[1] == 0xFE) ||
                   (buffer[0] == 0xFE && buffer[1] == 0xFF);
        }

        private static Encoding DetectEncoding(byte[] bytes, out int preambleLength, out bool hadBom)
        {
            preambleLength = 0;
            hadBom = false;

            if (bytes.Length >= 4)
            {
                if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
                {
                    preambleLength = 4;
                    hadBom = true;
                    return new UTF32Encoding(false, true);
                }
                if (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
                {
                    preambleLength = 4;
                    hadBom = true;
                    return new UTF32Encoding(true, true);
                }
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                preambleLength = 3;
                hadBom = true;
                return new UTF8Encoding(true);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                preambleLength = 2;
                hadBom = true;
                return new UnicodeEncoding(false, true);
            }

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                preambleLength = 2;
                hadBom = true;
                return new UnicodeEncoding(true, true);
            }

            if (LooksLikeUtf16WithoutBom(bytes))
                return new UnicodeEncoding(false, false);

            try
            {
                new UTF8Encoding(false, true).GetString(bytes);
                return new UTF8Encoding(false);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Default;
            }
        }

        private static bool LooksLikeUtf16WithoutBom(byte[] bytes)
        {
            if (bytes.Length < 4)
                return false;

            int sample = Math.Min(bytes.Length, 2048);
            int zerosAtOdd = 0;
            int zerosAtEven = 0;

            for (int i = 0; i < sample - 1; i += 2)
            {
                if (bytes[i] == 0) zerosAtEven++;
                if (bytes[i + 1] == 0) zerosAtOdd++;
            }

            int pairs = sample / 2;
            return pairs > 0 && (zerosAtOdd * 10 > pairs * 6 || zerosAtEven * 10 > pairs * 6);
        }

        private static string DetectNewLine(string text)
        {
            int index = text.IndexOf('\n');
            if (index > 0 && index <= text.Length && text[index - 1] == '\r')
                return "\r\n";
            return index >= 0 ? "\n" : "\r\n";
        }
    }
}
