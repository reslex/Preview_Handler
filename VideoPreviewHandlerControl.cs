using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LibVLCSharp.Shared;
using LibVLCSharp.WinForms;
using SharpShell.SharpPreviewHandler;

namespace VideoPreviewHandler
{
    /// <summary>
    /// The control actually rendered inside Explorer's Preview Pane. Layout mirrors
    /// Explorer's own Details pane look: media on top, file name below it, then a
    /// "Details" section with label/value rows - using whatever light/dark colors the
    /// current Windows theme uses, instead of a mismatched plain white box.
    ///
    /// Behaviour for video/GIF: rather than always playing from the start, long videos are
    /// "skimmed" - played back in short evenly-spaced segments (see SegmentPlanner) so you
    /// get a sense of what's in a 20-minute video without watching the first 15 seconds of
    /// it on loop. Very short clips just play sped up instead. GIFs always just loop
    /// normally (they're already a short authored loop, speeding them up looks wrong).
    /// </summary>
    public class VideoPreviewHandlerControl : PreviewHandlerControl
    {
        private static readonly object InitLock = new object();
        private static bool _initialized;

        private static readonly HashSet<string> ImageExtensions = new HashSet<string>
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff", ".tif", ".ico"
        };

        /// <summary>How long each segment is shown before jumping to the next one.</summary>
        private const int SegmentDisplayMs = 1000;

        /// <summary>Skip this % of the video at the very start/end (studio logos, credits, etc.).</summary>
        private const double SkipEdgePercent = 3.0;

        private readonly ThemeColors _theme = ThemeHelper.GetCurrentTheme();

        // --- layout ---
        private Panel _mediaHost;
        private Label _fileNameLabel;
        private PictureBox _fileIconBox;
        private Label _detailsHeaderLabel;
        private Panel _detailsScrollHost;
        private TableLayoutPanel _detailsTable;
        private Label _errorOverlay;
        private PictureBox _imageBox;

        // --- video playback ---
        private LibVLC _libVlc;
        private MediaPlayer _mediaPlayer;
        private VideoView _videoView;
        private FileStream _mediaFileStream;
        private Timer _segmentTimer;
        private long[] _segmentStartsMs;
        private int _segmentIndex;
        private bool _planApplied;
        private bool _isGif;

        private string _currentFilePath;

        public VideoPreviewHandlerControl()
        {
            BackColor = _theme.Background;
            BuildLayout();
        }

        private void BuildLayout()
        {
            var outer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 2,
                ColumnCount = 1,
                BackColor = _theme.Background
            };
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

            _mediaHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };

            var infoPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 3,
                ColumnCount = 1,
                BackColor = _theme.Background,
                Padding = new Padding(12, 10, 12, 6)
            };
            infoPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            infoPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            infoPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // --- file name row (small icon + name, like Explorer's Details pane) ---
            var nameRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = _theme.Background,
                Margin = new Padding(0, 0, 0, 8)
            };
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _fileIconBox = new PictureBox
            {
                Width = 24,
                Height = 24,
                SizeMode = PictureBoxSizeMode.StretchImage,
                Margin = new Padding(0, 2, 6, 0)
            };
            _fileNameLabel = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = _theme.PrimaryText,
                BackColor = _theme.Background,
                Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold)
            };
            nameRow.Controls.Add(_fileIconBox, 0, 0);
            nameRow.Controls.Add(_fileNameLabel, 1, 0);

            // --- "Details" header ---
            _detailsHeaderLabel = new Label
            {
                Text = "Details",
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = _theme.PrimaryText,
                BackColor = _theme.Background,
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, 4)
            };

            // --- scrollable label/value rows ---
            _detailsScrollHost = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = _theme.Background
            };
            _detailsTable = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = _theme.Background
            };
            _detailsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            _detailsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            _detailsScrollHost.Controls.Add(_detailsTable);
            _detailsScrollHost.Resize += (s, e) => _detailsTable.Width = _detailsScrollHost.ClientSize.Width;

            infoPanel.Controls.Add(nameRow, 0, 0);
            infoPanel.Controls.Add(_detailsHeaderLabel, 0, 1);
            infoPanel.Controls.Add(_detailsScrollHost, 0, 2);

            outer.Controls.Add(_mediaHost, 0, 0);
            outer.Controls.Add(infoPanel, 0, 1);

            Controls.Add(outer);
        }

        /// <summary>Called by VideoPreviewHandler once the file to preview is known.</summary>
        public void DoPreview(string selectedFilePath)
        {
            _currentFilePath = selectedFilePath;

            _fileNameLabel.Text = Path.GetFileName(selectedFilePath);
            try { _fileIconBox.Image = Icon.ExtractAssociatedIcon(selectedFilePath)?.ToBitmap(); }
            catch { /* not fatal if we can't get an icon */ }

            LoadDetailsAsync(selectedFilePath);

            string ext = Path.GetExtension(selectedFilePath).ToLowerInvariant();

            try
            {
                if (ImageExtensions.Contains(ext))
                    ShowImage(selectedFilePath);
                else
                    ShowVideo(selectedFilePath, isGif: ext == ".gif");
            }
            catch
            {
                // A bad/locked/unsupported file should never crash Explorer's preview
                // host process (prevhost.exe) - fail silently into a blank pane.
            }
        }

        // ------------------------------------------------------------------
        // Images
        // ------------------------------------------------------------------

        private void ShowImage(string path)
        {
            if (_videoView != null) _videoView.Visible = false;
            HideErrorOverlay();

            if (_imageBox == null)
            {
                _imageBox = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
                _mediaHost.Controls.Add(_imageBox);
            }
            _imageBox.Visible = true;

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                {
                    _imageBox.Image = new Bitmap(Image.FromStream(fs));
                }
            }
            catch
            {
                ShowErrorOverlay("Couldn't open this image (unsupported or corrupt file).");
            }
        }

        // ------------------------------------------------------------------
        // Video / GIF playback
        // ------------------------------------------------------------------

        private void ShowVideo(string path, bool isGif)
        {
            if (_imageBox != null) _imageBox.Visible = false;
            HideErrorOverlay();

            _isGif = isGif;
            _planApplied = false;
            _segmentTimer?.Stop();

            EnsurePlayerCreated();
            _videoView.Visible = true;

            CloseMediaFileStream();

            Media media;
            try
            {
                // Opening our own handle with FileShare.ReadWrite | Delete means the file
                // can still be renamed, moved, edited, or deleted by other programs (or
                // Explorer itself) while it's showing in this preview - unlike handing
                // LibVLC a bare path, which tends to keep a more exclusive lock on it for
                // as long as the pane stays open.
                _mediaFileStream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                media = new Media(_libVlc, new StreamMediaInput(_mediaFileStream));
            }
            catch
            {
                // Fall back to the simple path-based approach if the stream route fails
                // for any reason (e.g. an unusual file system/driver).
                CloseMediaFileStream();
                media = new Media(_libVlc, new Uri(path));
            }

            _mediaPlayer.Mute = true;
            _mediaPlayer.Play(media);
        }

        private void CloseMediaFileStream()
        {
            try { _mediaFileStream?.Dispose(); }
            catch { /* ignore */ }
            _mediaFileStream = null;
        }

        private void EnsurePlayerCreated()
        {
            if (_videoView != null) return;

            lock (InitLock)
            {
                if (!_initialized)
                {
                    Core.Initialize(); // locates the native libvlc binaries next to the DLL
                    _initialized = true;
                }
            }

            _libVlc = new LibVLC("--no-video-title-show", "--quiet");
            _mediaPlayer = new MediaPlayer(_libVlc);

            _mediaPlayer.LengthChanged += OnLengthChanged;

            // Only a genuine playback failure (bad codec, corrupt stream, etc.) - NOT the
            // Windows "could harm your computer" security block, which never lets us get
            // this far at all - lands here. Show a clear reason instead of a blank pane.
            _mediaPlayer.EncounteredError += (s, e) =>
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() => ShowErrorOverlay("Playback failed - this format/codec may not be supported.")));
            };

            _mediaPlayer.EndReached += (s, e) =>
            {
                var mp = _mediaPlayer;
                if (mp == null) return;
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        mp.Play();
                        _segmentIndex = 0;
                    }
                    catch { /* control may have been disposed */ }
                });
            };

            _videoView = new VideoView { Dock = DockStyle.Fill, MediaPlayer = _mediaPlayer };
            _mediaHost.Controls.Add(_videoView);
        }

        private void OnLengthChanged(object sender, MediaPlayerLengthChangedEventArgs e)
        {
            if (_planApplied || e.Length <= 0) return;
            _planApplied = true;

            if (_isGif) return;

            var duration = TimeSpan.FromMilliseconds(e.Length);
            var plan = SegmentPlanner.GetPlan(duration);

            if (!plan.Split)
            {
                try { _mediaPlayer.SetRate(plan.PlaybackRate); }
                catch { /* not fatal if the rate can't be changed for this format */ }
                return;
            }

            _segmentStartsMs = BuildSegmentStarts(e.Length, plan.SegmentCount);
            _segmentIndex = 0;

            if (IsHandleCreated)
                BeginInvoke(new Action(StartSegmentTimer));
        }

        private long[] BuildSegmentStarts(long totalMs, int count)
        {
            double skipMs = totalMs * (SkipEdgePercent / 100.0);
            double start = skipMs;
            double end = totalMs - skipMs;
            if (end <= start) { start = 0; end = totalMs; }

            var result = new long[count];
            double step = (end - start) / count;
            for (int i = 0; i < count; i++)
                result[i] = (long)(start + step * i);
            return result;
        }

        private void StartSegmentTimer()
        {
            if (_segmentStartsMs == null || _segmentStartsMs.Length == 0) return;

            SeekToCurrentSegment();

            _segmentTimer = new Timer { Interval = SegmentDisplayMs };
            _segmentTimer.Tick += (s, e) =>
            {
                _segmentIndex = (_segmentIndex + 1) % _segmentStartsMs.Length;
                SeekToCurrentSegment();
            };
            _segmentTimer.Start();
        }

        private void SeekToCurrentSegment()
        {
            try { _mediaPlayer.Time = _segmentStartsMs[_segmentIndex]; }
            catch { /* ignore - e.g. player disposed mid-tick */ }
        }

        // ------------------------------------------------------------------
        // Error overlay (genuine playback failures only)
        // ------------------------------------------------------------------

        private void ShowErrorOverlay(string message)
        {
            if (_errorOverlay == null)
            {
                _errorOverlay = new Label
                {
                    Dock = DockStyle.Fill,
                    ForeColor = Color.Gainsboro,
                    BackColor = Color.Black,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font("Segoe UI", 9f),
                    Padding = new Padding(16)
                };
                _mediaHost.Controls.Add(_errorOverlay);
            }
            _errorOverlay.Text = message;
            _errorOverlay.BringToFront();
            _errorOverlay.Visible = true;
        }

        private void HideErrorOverlay()
        {
            if (_errorOverlay != null) _errorOverlay.Visible = false;
        }

        // ------------------------------------------------------------------
        // Details panel
        // ------------------------------------------------------------------

        private void LoadDetailsAsync(string path)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                List<(string Label, string Value)> details;
                try { details = ShellDetailsReader.GetDetails(path); }
                catch { details = new List<(string, string)>(); }

                if (IsHandleCreated)
                {
                    try { BeginInvoke(new Action(() => PopulateDetails(details))); }
                    catch { /* control may have been disposed already */ }
                }
            });
        }

        private void PopulateDetails(List<(string Label, string Value)> items)
        {
            _detailsTable.SuspendLayout();
            _detailsTable.Controls.Clear();
            _detailsTable.RowStyles.Clear();
            _detailsTable.RowCount = Math.Max(items.Count, 1);

            for (int i = 0; i < items.Count; i++)
            {
                _detailsTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                var label = new Label
                {
                    Text = items[i].Label,
                    AutoSize = true,
                    ForeColor = _theme.SecondaryText,
                    BackColor = _theme.Background,
                    Font = new Font("Segoe UI", 9f),
                    Margin = new Padding(0, 3, 6, 3)
                };
                var value = new Label
                {
                    Text = items[i].Value,
                    Dock = DockStyle.Fill,
                    AutoEllipsis = true,
                    TextAlign = ContentAlignment.MiddleRight,
                    ForeColor = _theme.PrimaryText,
                    BackColor = _theme.Background,
                    Font = new Font("Segoe UI", 9f),
                    Margin = new Padding(0, 3, 0, 3)
                };
                _detailsTable.Controls.Add(label, 0, i);
                _detailsTable.Controls.Add(value, 1, i);
            }

            _detailsTable.Width = _detailsScrollHost.ClientSize.Width;
            _detailsTable.ResumeLayout();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _segmentTimer?.Stop();
                _segmentTimer?.Dispose();

                try { _mediaPlayer?.Stop(); } catch { /* ignore */ }
                _videoView?.Dispose();
                _mediaPlayer?.Dispose();
                _libVlc?.Dispose();
                CloseMediaFileStream();
                _imageBox?.Image?.Dispose();
                _fileIconBox?.Image?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Decides how a video should be skimmed based on its total duration:
    /// very short clips just play sped up; longer ones are split into evenly-spaced
    /// segments so the preview gives a sense of the whole video, not just its first
    /// few seconds. Segment counts grow more slowly for very long videos so the
    /// preview cycle doesn't itself become a lengthy thing to sit through.
    /// </summary>
    internal static class SegmentPlanner
    {
        public class Plan
        {
            public bool Split;
            public int SegmentCount;
            public float PlaybackRate = 1.0f;
        }

        public static Plan GetPlan(TimeSpan duration)
        {
            double s = duration.TotalSeconds;

            if (s <= 30)
                return new Plan { Split = false, PlaybackRate = 2.0f };

            if (s <= 60)
                return new Plan { Split = false, PlaybackRate = 1.5f };

            if (s <= 5 * 60)
                return new Plan { Split = true, SegmentCount = 5 };

            if (s <= 20 * 60)
                return new Plan { Split = true, SegmentCount = 15 };

            if (s <= 40 * 60)
                return new Plan { Split = true, SegmentCount = 22 };

            if (s <= 60 * 60)
                return new Plan { Split = true, SegmentCount = 28 };

            return new Plan { Split = true, SegmentCount = 30 };
        }
    }
}
