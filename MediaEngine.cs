using System;
using System.IO;
using LibVLCSharp.Shared;
using LibVLCSharp.WinForms;

namespace VideoPreviewHandler
{
    internal sealed class Playback : IDisposable
    {
        public MediaPlayer Player;
        public Media Media;
        public SharedMediaInput Input;

        public void Dispose()
        {
            try { Player?.Stop(); } catch { }
            try { Player?.Dispose(); } catch { }
            try { Media?.Dispose(); } catch { }
            try { Input?.Dispose(); } catch { }
            Player = null;
            Media = null;
            Input = null;
        }
    }

    /// <summary>
    /// One LibVLC instance is shared by every preview the handler shows in this process.
    /// Creating a LibVLC instance is by far the most expensive part of starting playback,
    /// so reusing it makes switching between files feel instant.
    /// </summary>
    internal static class MediaEngine
    {
        private static readonly object Gate = new object();
        private static LibVLC _libVlc;
        private static MediaPlayer _activePlayer;
        private static bool _initializationFailed;

        public static LibVLC GetLibVlc()
        {
            lock (Gate)
            {
                if (_libVlc != null)
                    return _libVlc;
                if (_initializationFailed)
                    return null;

                try
                {
                    Core.Initialize(Path.Combine(GetAssemblyDirectory(), "libvlc", "win-x64"));

                    _libVlc = new LibVLC(
                        "--no-video-title-show",
                        "--no-osd",
                        "--no-sub-autodetect-file",
                        "--no-stats",
                        "--no-media-library",
                        "--avcodec-hw=any",
                        "--file-caching=150");

                    return _libVlc;
                }
                catch
                {
                    _initializationFailed = true;
                    return null;
                }
            }
        }

        public static Playback PlayVideo(VideoView view, string path)
        {
            LibVLC libVlc = GetLibVlc();
            if (libVlc == null)
                return null;

            Playback playback = CreatePlayback(libVlc, path, loop: true);
            if (playback == null)
                return null;

            playback.Player = new MediaPlayer(libVlc) { Mute = true };

            Activate(playback.Player);
            view.MediaPlayer = playback.Player;
            playback.Player.Play(playback.Media);
            return playback;
        }

        public static Playback PlayAudio(string path)
        {
            LibVLC libVlc = GetLibVlc();
            if (libVlc == null)
                return null;

            Playback playback = CreatePlayback(libVlc, path, loop: false);
            if (playback == null)
                return null;

            playback.Player = new MediaPlayer(libVlc) { Volume = 70 };

            Activate(playback.Player);
            playback.Player.Play(playback.Media);
            return playback;
        }

        public static void Stop(MediaPlayer player)
        {
            if (player == null)
                return;

            lock (Gate)
            {
                if (ReferenceEquals(_activePlayer, player))
                    _activePlayer = null;
            }

            try { player.Stop(); } catch { }
        }

        private static Playback CreatePlayback(LibVLC libVlc, string path, bool loop)
        {
            var input = new SharedMediaInput(path);
            Media media;
            try
            {
                media = new Media(libVlc, input, new string[0]);
            }
            catch
            {
                input.Dispose();
                return null;
            }

            media.AddOption(":no-sub-autodetect-file");
            if (loop)
                media.AddOption(":input-repeat=65535");

            return new Playback { Media = media, Input = input };
        }

        // Only one preview should play at a time while the user arrow-keys through
        // files; the previous handler may still be alive for a moment.
        private static void Activate(MediaPlayer player)
        {
            MediaPlayer previous;
            lock (Gate)
            {
                previous = _activePlayer;
                _activePlayer = player;
            }

            if (previous != null && !ReferenceEquals(previous, player))
            {
                try { previous.Stop(); } catch { }
            }
        }

        private static string GetAssemblyDirectory()
        {
            string location = typeof(MediaEngine).Assembly.Location;
            return string.IsNullOrEmpty(location)
                ? AppDomain.CurrentDomain.BaseDirectory
                : Path.GetDirectoryName(location);
        }
    }
}
