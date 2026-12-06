using System;
using System.IO;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Feeds LibVLC from a handle we own. LibVLC's own file access opens media without
    /// FILE_SHARE_DELETE, which blocks deleting or moving the file while it plays. The
    /// MediaInput callbacks let the engine read through this stream instead, opened with
    /// full sharing, so Explorer can rename or delete the file mid-playback.
    /// </summary>
    internal sealed class SharedMediaInput : MediaInput
    {
        private const int BufferSize = 1 << 20;

        private readonly string _path;
        private readonly object _gate = new object();
        private FileStream _stream;
        private byte[] _buffer;

        public SharedMediaInput(string path)
        {
            _path = path;
        }

        public override bool Open(out ulong size)
        {
            size = 0;
            Close();

            try
            {
                _stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                size = (ulong)_stream.Length;
                return true;
            }
            catch
            {
                _stream = null;
                return false;
            }
        }

        public override int Read(IntPtr buffer, uint length)
        {
            lock (_gate)
            {
                if (_stream == null)
                    return -1;

                int want = (int)Math.Min(length, BufferSize);
                if (want <= 0)
                    return 0;

                if (_buffer == null)
                    _buffer = new byte[BufferSize];

                int read = _stream.Read(_buffer, 0, want);
                if (read > 0)
                    Marshal.Copy(_buffer, 0, buffer, read);
                return read;
            }
        }

        public override bool Seek(ulong offset)
        {
            lock (_gate)
            {
                if (_stream == null)
                    return false;

                _stream.Seek((long)offset, SeekOrigin.Begin);
                return true;
            }
        }

        public override void Close()
        {
            lock (_gate)
            {
                if (_stream == null)
                    return;

                _stream.Dispose();
                _stream = null;
            }
        }
    }
}
