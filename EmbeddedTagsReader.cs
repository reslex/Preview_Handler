using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Reads tags straight out of image metadata when Windows' property handler reports
    /// none. The shell maps XMP dc:subject to System.Keywords, but it ignores the EXIF
    /// XPKeywords tag that many taggers (and Explorer's own "Tags" field) write, so a
    /// JPEG can carry tags that the Details pane's property store does not surface.
    /// Supported: JPEG EXIF XPKeywords, JPEG/PNG XMP dc:subject.
    /// </summary>
    internal static class EmbeddedTagsReader
    {
        private const int MaxMetadataBytes = 16 * 1024 * 1024;
        private const ushort XpKeywordsTag = 0x9C9B;
        private const string XmpKeyword = "XML:com.adobe.xmp";

        public static string[] Read(string path)
        {
            string extension = Path.GetExtension(path);
            try
            {
                if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".jpe", StringComparison.OrdinalIgnoreCase))
                    return ReadJpeg(path);

                if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                    return ReadPng(path);

                return new string[0];
            }
            catch
            {
                return new string[0];
            }
        }

        // ---------------------------------------------------------------------- JPEG

        private static string[] ReadJpeg(string path)
        {
            var values = new List<string>();

            using (var stream = OpenShared(path))
            {
                if (stream.Length < 4 || ReadByte(stream) != 0xFF || ReadByte(stream) != 0xD8)
                    return new string[0];

                while (stream.Position < stream.Length)
                {
                    int prefix = ReadByte(stream);
                    if (prefix != 0xFF)
                        break;

                    int marker;
                    do { marker = ReadByte(stream); } while (marker == 0xFF);
                    if (marker < 0)
                        break;

                    if (marker == 0xD9 || marker == 0xDA)
                        break;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
                        continue;

                    int length = ReadBigEndian16(stream);
                    if (length < 2)
                        break;

                    int available = length - 2;
                    if (available > MaxMetadataBytes)
                    {
                        Skip(stream, available);
                        continue;
                    }

                    byte[] payload = ReadBytes(stream, available);
                    if (payload == null)
                        break;

                    if (marker == 0xE1)
                        ReadApp1(payload, values);
                }
            }

            return Clean(values);
        }

        private static void ReadApp1(byte[] payload, List<string> values)
        {
            const string ExifPrefix = "Exif\0\0";
            const string XmpPrefix = "http://ns.adobe.com/xap/1.0/\0";

            if (HasPrefix(payload, ExifPrefix))
            {
                ReadExif(payload, ExifPrefix.Length, values);
                return;
            }

            if (HasPrefix(payload, XmpPrefix))
            {
                string xmp = Encoding.UTF8.GetString(
                    payload, XmpPrefix.Length, payload.Length - XmpPrefix.Length);
                values.AddRange(ExtractXmpSubjects(xmp));
            }
        }

        private static void ReadExif(byte[] payload, int tiffStart, List<string> values)
        {
            int tiffLength = payload.Length - tiffStart;
            if (tiffLength < 8)
                return;

            if (payload[tiffStart] == 'M' && payload[tiffStart + 1] == 'M')
                ReadExifDirectory(payload, tiffStart, tiffLength, bigEndian: true, values);
            else if (payload[tiffStart] == 'I' && payload[tiffStart + 1] == 'I')
                ReadExifDirectory(payload, tiffStart, tiffLength, bigEndian: false, values);
        }

        private static void ReadExifDirectory(
            byte[] payload, int tiffStart, int tiffLength, bool bigEndian, List<string> values)
        {
            int ifd = ReadInt32(payload, tiffStart + 4, bigEndian);
            if (ifd < 8 || ifd + 2 > tiffLength)
                return;

            int count = ReadUInt16(payload, tiffStart + ifd, bigEndian);
            if (count <= 0 || count > 4096)
                return;

            int entry = tiffStart + ifd + 2;
            for (int i = 0; i < count; i++, entry += 12)
            {
                if (entry + 12 > tiffStart + tiffLength)
                    return;

                int tag = ReadUInt16(payload, entry, bigEndian);
                if (tag != XpKeywordsTag)
                    continue;

                int type = ReadUInt16(payload, entry + 2, bigEndian);
                int length = ReadInt32(payload, entry + 4, bigEndian);
                if (type != 1 || length <= 0 || length > MaxMetadataBytes)
                    return;

                int dataOffset = length <= 4
                    ? entry + 8
                    : tiffStart + ReadInt32(payload, entry + 8, bigEndian);

                if (dataOffset < 0 || dataOffset + length > payload.Length)
                    return;

                string text = Encoding.Unicode.GetString(payload, dataOffset, length);
                int end = text.IndexOf('\0');
                if (end >= 0)
                    text = text.Substring(0, end);

                foreach (string part in text.Split(';'))
                {
                    string trimmed = part.Trim();
                    if (trimmed.Length > 0)
                        values.Add(trimmed);
                }

                return;
            }
        }

        // ----------------------------------------------------------------------- PNG

        private static string[] ReadPng(string path)
        {
            var values = new List<string>();

            using (var stream = OpenShared(path))
            {
                var signature = ReadBytes(stream, 8);
                if (signature == null ||
                    signature[0] != 0x89 || signature[1] != 'P' || signature[2] != 'N' ||
                    signature[3] != 'G')
                    return new string[0];

                while (stream.Position + 8 <= stream.Length)
                {
                    uint length = ReadBigEndian32(stream);
                    string type = ReadAscii(stream, 4);
                    if (type == null)
                        break;

                    if (type == "IEND")
                        break;

                    if (length > MaxMetadataBytes)
                    {
                        Skip(stream, (int)length + 4);
                        continue;
                    }

                    byte[] data = ReadBytes(stream, (int)length);
                    Skip(stream, 4); // CRC
                    if (data == null)
                        break;

                    if (type == "iTXt")
                        ReadPngTextChunk(data, international: true, values);
                    else if (type == "zTXt")
                        ReadPngTextChunk(data, international: false, values);
                    else if (type == "tEXt")
                        ReadPngPlainTextChunk(data, values);
                }
            }

            return Clean(values);
        }

        private static void ReadPngTextChunk(byte[] data, bool international, List<string> values)
        {
            int zero = Array.IndexOf(data, (byte)0);
            if (zero <= 0)
                return;

            string keyword = Encoding.UTF8.GetString(data, 0, zero);
            if (!string.Equals(keyword, XmpKeyword, StringComparison.Ordinal))
                return;

            int position = zero + 1;
            string xmp;

            if (international)
            {
                // compression flag, compression method, language tag, translated keyword
                if (position + 2 > data.Length)
                    return;

                bool compressed = data[position] != 0;
                position += 2;

                int language = Array.IndexOf(data, (byte)0, position);
                if (language < 0)
                    return;
                position = language + 1;

                int translated = Array.IndexOf(data, (byte)0, position);
                if (translated < 0)
                    return;
                position = translated + 1;

                xmp = compressed
                    ? Inflate(data, position, data.Length - position)
                    : Encoding.UTF8.GetString(data, position, data.Length - position);
            }
            else
            {
                // zTXt: compression method byte, then a deflate stream.
                if (position >= data.Length || data[position] != 0)
                    return;

                xmp = Inflate(data, position + 1, data.Length - position - 1);
            }

            if (xmp != null)
                values.AddRange(ExtractXmpSubjects(xmp));
        }

        private static void ReadPngPlainTextChunk(byte[] data, List<string> values)
        {
            int zero = Array.IndexOf(data, (byte)0);
            if (zero <= 0)
                return;

            string keyword = Encoding.UTF8.GetString(data, 0, zero);
            if (string.Equals(keyword, XmpKeyword, StringComparison.Ordinal))
            {
                string xmp = Encoding.UTF8.GetString(data, zero + 1, data.Length - zero - 1);
                values.AddRange(ExtractXmpSubjects(xmp));
            }
        }

        private static string Inflate(byte[] data, int offset, int count)
        {
            // PNG text chunks hold zlib streams (RFC 1950): skip the two-byte header and
            // hand the raw deflate payload to DeflateStream.
            if (count < 6 || (data[offset] & 0x0F) != 8)
                return null;

            try
            {
                using (var input = new MemoryStream(data, offset + 2, count - 2))
                using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    deflate.CopyTo(output);
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
            catch
            {
                return null;
            }
        }

        // ----------------------------------------------------------------------- XMP

        private static IEnumerable<string> ExtractXmpSubjects(string xmp)
        {
            if (string.IsNullOrEmpty(xmp))
                return new string[0];

            const string closingTag = "</dc:subject>";

            var values = new List<string>();
            int search = 0;

            while (search < xmp.Length)
            {
                int subject = xmp.IndexOf("dc:subject", search, StringComparison.Ordinal);
                if (subject < 0)
                    break;

                int end = xmp.IndexOf(closingTag, subject, StringComparison.Ordinal);
                int limit = end < 0 ? xmp.Length : end;

                int cursor = subject;
                while (true)
                {
                    int li = xmp.IndexOf("<rdf:li", cursor, StringComparison.Ordinal);
                    if (li < 0 || li >= limit)
                        break;

                    int open = xmp.IndexOf('>', li);
                    if (open < 0 || open >= limit)
                        break;

                    int close = xmp.IndexOf("</rdf:li>", open, StringComparison.Ordinal);
                    if (close < 0 || close > limit)
                        break;

                    string value = DecodeXml(
                        xmp.Substring(open + 1, close - open - 1)).Trim();
                    if (value.Length > 0)
                        values.Add(value);

                    cursor = close + "</rdf:li>".Length;
                }

                if (end < 0)
                    break;

                search = end + closingTag.Length;
            }

            return values;
        }

        private static string DecodeXml(string text)
        {
            if (text.IndexOf('&') < 0)
                return text;

            return text
                .Replace("&lt;", "<")
                .Replace("&gt;", ">")
                .Replace("&quot;", "\"")
                .Replace("&apos;", "'")
                .Replace("&amp;", "&");
        }

        // ------------------------------------------------------------------- helpers

        private static string[] Clean(List<string> values)
        {
            if (values.Count == 0)
                return new string[0];

            var result = new List<string>(values.Count);
            foreach (string value in values)
            {
                string trimmed = value.Trim();
                if (trimmed.Length == 0)
                    continue;
                if (result.Exists(v => string.Equals(v, trimmed, StringComparison.OrdinalIgnoreCase)))
                    continue;
                result.Add(trimmed);
            }
            return result.ToArray();
        }

        private static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 14);
        }

        private static bool HasPrefix(byte[] data, string prefix)
        {
            if (data.Length < prefix.Length)
                return false;

            for (int i = 0; i < prefix.Length; i++)
            {
                if (data[i] != (byte)prefix[i])
                    return false;
            }
            return true;
        }

        private static int ReadByte(Stream stream)
        {
            return stream.ReadByte();
        }

        private static int ReadBigEndian16(Stream stream)
        {
            int high = stream.ReadByte();
            int low = stream.ReadByte();
            if (high < 0 || low < 0)
                return -1;
            return (high << 8) | low;
        }

        private static uint ReadBigEndian32(Stream stream)
        {
            int a = stream.ReadByte();
            int b = stream.ReadByte();
            int c = stream.ReadByte();
            int d = stream.ReadByte();
            if (a < 0 || b < 0 || c < 0 || d < 0)
                return 0;
            return ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | (uint)d;
        }

        private static ushort ReadUInt16(byte[] data, int offset, bool bigEndian)
        {
            if (bigEndian)
                return (ushort)((data[offset] << 8) | data[offset + 1]);
            return (ushort)(data[offset] | (data[offset + 1] << 8));
        }

        private static int ReadInt32(byte[] data, int offset, bool bigEndian)
        {
            if (bigEndian)
            {
                return (data[offset] << 24) | (data[offset + 1] << 16) |
                       (data[offset + 2] << 8) | data[offset + 3];
            }

            return data[offset] | (data[offset + 1] << 8) |
                   (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }

        private static string ReadAscii(Stream stream, int count)
        {
            byte[] bytes = ReadBytes(stream, count);
            return bytes == null ? null : Encoding.ASCII.GetString(bytes);
        }

        private static byte[] ReadBytes(Stream stream, int count)
        {
            if (count < 0)
                return null;

            var bytes = new byte[count];
            int read = 0;
            while (read < count)
            {
                int chunk = stream.Read(bytes, read, count - read);
                if (chunk <= 0)
                    return null;
                read += chunk;
            }
            return bytes;
        }

        private static void Skip(Stream stream, long count)
        {
            if (count <= 0)
                return;

            if (stream.CanSeek)
            {
                stream.Seek(Math.Min(count, stream.Length - stream.Position), SeekOrigin.Current);
                return;
            }

            for (long i = 0; i < count; i++)
            {
                if (stream.ReadByte() < 0)
                    return;
            }
        }
    }
}
