using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LibVLCSharp.WinForms;
using SharpShell.SharpPreviewHandler;
using Timer = System.Windows.Forms.Timer;

namespace VideoPreviewHandler
{
    /// <summary>
    /// The preview pane UI. It decides how to render the selected file (video/audio via
    /// LibVLC, images and animated GIFs via GDI+, text/code as an editor, and anything
    /// else through Explorer's own thumbnail providers) and always shows the same
    /// property rows Windows' Details pane would show.
    ///
    /// Everything expensive runs off the UI thread so the pane paints immediately.
    /// </summary>
    internal sealed class VideoPreviewHandlerControl : PreviewHandlerControl
    {
        private const int ImageSizeLimitMb = 30;
        private const int ThumbnailWidth = 640;
        private const int ThumbnailHeight = 480;

        // Skimming: cut to a new point every 3 seconds; each cut advances one minute of
        // video content. Clips shorter than a minute are simply played at 2x.
        private const int SkimCutMs = 3000;
        private const int SkimStepMs = 60000;
        private const int ShortVideoMs = 60000;
        private const float ShortVideoRate = 2f;
        private const double SkimEdgeFraction = 0.03;

        private const int InlineTagsMinWidth = 620;
        private const int InlineTagsMinHeight = 340;

        private readonly string _path;
        private readonly bool _hasFile;
        private readonly ThemeColors _theme;

        private readonly Panel _body;
        private readonly DetailsView _details;
        private readonly TagBar _tagBar;
        private readonly InlineTagsView _inlineTags;

        private ImageCanvas _canvas;
        private VideoView _videoView;
        private Playback _playback;
        private Stream _imageStream;
        private TextBox _editor;
        private Panel _editorHost;
        private Panel _editorBar;
        private Font _editorFont;
        private Button _saveButton;
        private Label _statusLabel;
        private TextDocument _document;
        private string _sizeText = string.Empty;

        private Timer _skimTimer;
        private long _skimLengthMs;
        private long _skimPositionMs;
        private bool _skimActive;

        private readonly SemaphoreSlim _thumbnailGate = new SemaphoreSlim(3);

        private bool _started;
        private bool _suppressTextChanged;
        private bool _dirty;
        private bool _isContentsMode;
        private int _contentGeneration;
        private int _detailsGeneration;

        public VideoPreviewHandlerControl(string path)
        {
            _path = NormalizeSelection(path);
            _hasFile = File.Exists(_path);
            _theme = ThemeHelper.GetCurrentTheme();

            BackColor = _theme.Background;
            ForeColor = _theme.PrimaryText;
            Dock = DockStyle.Fill;

            _body = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = _theme.Background
            };

            _details = new DetailsView(_theme)
            {
                Dock = DockStyle.Bottom,
                Height = 0,
                Visible = false
            };

            _tagBar = new TagBar(_theme, TagStore.Shared);
            _tagBar.PreferredHeightChanged += (sender, args) => LayoutDetails();
            _tagBar.TagsChanged += OnTagsEdited;
            _tagBar.SetPath(_hasFile ? _path : null);

            _inlineTags = new InlineTagsView(_theme, TagStore.Shared);
            _inlineTags.TagsChanged += (sender, args) =>
            {
                _tagBar.Reload();
                UpdateInlineTags();
                StartDetailsLoad();
            };
            _inlineTags.SetPath(_hasFile ? _path : null);

            // Docking runs from the last added control backwards: the strip takes the
            // top, details the bottom, the rail the right edge, and the body fills in.
            Controls.Add(_body);
            Controls.Add(_inlineTags);
            Controls.Add(_tagBar);
            Controls.Add(_details);

            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            if (_started)
                return;
            _started = true;

            try
            {
                StartContent();
            }
            catch
            {
                ShowThumbnail("Preview unavailable", null);
            }

            StartDetailsLoad();
            StartTagSync();
            UpdateInlineTags();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateInlineTags();
            LayoutDetails();
        }

        private void OnTagsEdited(object sender, EventArgs e)
        {
            _inlineTags.Reload();
            UpdateInlineTags();
            StartDetailsLoad();
        }

        /// <summary>
        /// The rail only earns its 208 pixels when the pane is wide enough; a narrow
        /// preview keeps the whole area for the media.
        /// </summary>
        private void UpdateInlineTags()
        {
            if (_inlineTags == null || _inlineTags.IsDisposed)
                return;

            bool show = _hasFile && _inlineTags.HasTags &&
                        ClientSize.Width >= InlineTagsMinWidth &&
                        ClientSize.Height >= InlineTagsMinHeight;

            if (_inlineTags.Visible != show)
                _inlineTags.Visible = show;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateInlineTags();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S) && _editor != null && _document != null)
            {
                SaveText();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);

            if (_editor != null)
                _editor.Focus();
        }

        private void StartContent()
        {
            if (string.IsNullOrEmpty(_path))
            {
                ShowThumbnail("Nothing selected", null);
                return;
            }

            if (Directory.Exists(_path))
            {
                StartContents(isFolder: true);
                return;
            }

            if (!File.Exists(_path))
            {
                ShowThumbnail("File not found", _path);
                return;
            }

            string extension = Path.GetExtension(_path);

            if (MediaTypes.IsArchive(extension))
            {
                StartContents(isFolder: false);
            }
            else if (MediaTypes.IsVideo(extension))
            {
                StartVideo();
            }
            else if (MediaTypes.IsAudio(extension))
            {
                StartAudio();
            }
            else if (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                StartImage();
            }
            else if (MediaTypes.IsImage(extension) || MediaTypes.IsIcon(extension))
            {
                StartImage();
            }
            else if (TextFileSupport.IsTextExtension(extension) ||
                     (!IsKnownBinary(extension) && TextFileSupport.LooksLikeText(_path)))
            {
                StartText();
            }
            else
            {
                ShowThumbnail(null, null);
            }
        }

        private static string NormalizeSelection(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            try
            {
                if (!Directory.Exists(path))
                    return path;

                string root = Path.GetPathRoot(path);
                if (!string.IsNullOrEmpty(root) && path.Length > root.Length)
                    path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                return path;
            }
            catch
            {
                return path;
            }
        }

        private static bool IsKnownBinary(string extension)
        {
            switch (extension.ToLowerInvariant())
            {
                case ".zip": case ".rar": case ".7z": case ".tar": case ".gz": case ".bz2":
                case ".xz": case ".cab": case ".iso": case ".msi": case ".exe": case ".dll":
                case ".sys": case ".drv": case ".ocx": case ".so": case ".dylib": case ".bin":
                case ".dat": case ".db": case ".sqlite": case ".pak": case ".apk": case ".jar":
                case ".class": case ".pyc": case ".pdb": case ".obj": case ".lib": case ".a":
                case ".ttf": case ".otf": case ".woff": case ".woff2": case ".eot":
                case ".doc": case ".docx": case ".xls": case ".xlsx": case ".ppt": case ".pptx":
                case ".pdf": case ".odt": case ".ods": case ".odp": case ".vsd": case ".vsdx":
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------- contents

        private void StartContents(bool isFolder)
        {
            _isContentsMode = true;

            var view = new ContentsView(_theme) { Dock = DockStyle.Fill };
            SetBody(view);

            int generation = _contentGeneration;
            view.ThumbnailNeeded += item => QueueThumbnail(view, item, isFolder, generation);

            Task.Run(() =>
            {
                ContentListing listing = null;
                Exception error = null;

                try
                {
                    listing = isFolder ? FolderContents.List(_path) : ArchiveContents.List(_path);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed)
                        return;

                    if (listing == null)
                    {
                        ShowThumbnail(isFolder ? "Cannot open folder" : "Cannot open archive",
                            error?.Message);
                        return;
                    }

                    view.SetListing(listing);
                });
            });
        }

        private void QueueThumbnail(ContentsView view, ContentItem item, bool folderMode, int generation)
        {
            if (item.ThumbnailRequested)
                return;
            item.ThumbnailRequested = true;
            item.ThumbnailAttempts++;

            Task.Run(() =>
            {
                try
                {
                    _thumbnailGate.Wait();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                Bitmap image = null;
                try
                {
                    if (generation != _contentGeneration)
                        return;

                    image = folderMode ? LoadFileThumbnail(item) : LoadArchiveThumbnail(item);
                }
                catch
                {
                    image = null;
                }
                finally
                {
                    try { _thumbnailGate.Release(); } catch (ObjectDisposedException) { }
                }

                if (image == null)
                {
                    // Shell icon extraction can fail transiently; allow another paint to
                    // retry a couple of times before settling on a blank tile.
                    Post(() =>
                    {
                        if (generation == _contentGeneration && !view.IsDisposed &&
                            item.ThumbnailAttempts < 3)
                        {
                            item.ThumbnailRequested = false;
                            view.Invalidate();
                        }
                    });
                    return;
                }

                Post(() =>
                {
                    // Cached type icons are shared between tiles, so a rejected image is
                    // left to the GC instead of being disposed here.
                    if (generation == _contentGeneration && !IsDisposed && !view.IsDisposed)
                        view.SetThumbnail(item, image);
                });
            });
        }

        private static Bitmap LoadFileThumbnail(ContentItem item)
        {
            if (item.IsDirectory)
                return NativeThumbnail.GetIcon(item.FullName, true, ContentsView.ThumbnailSize)
                       ?? NativeThumbnail.GetFolderIcon(ContentsView.ThumbnailSize);

            if (item.IsImage || item.IsVideo || item.IsIcon)
            {
                Bitmap thumbnail = NativeThumbnail.Get(item.FullName,
                    ContentsView.ThumbnailSize * 2, ContentsView.ThumbnailSize * 2);
                if (thumbnail != null)
                    return thumbnail;
            }

            return NativeThumbnail.GetIcon(item.FullName, false, ContentsView.ThumbnailSize)
                   ?? NativeThumbnail.GetTypeIcon(item.Extension, ContentsView.ThumbnailSize);
        }

        private Bitmap LoadArchiveThumbnail(ContentItem item)
        {
            if (item.IsDirectory)
                return NativeThumbnail.GetFolderIcon(ContentsView.ThumbnailSize);

            if (item.IsImage || item.IsIcon)
            {
                Bitmap thumbnail = ArchiveContents.GetThumbnail(_path, item,
                    ContentsView.ThumbnailSize * 2);
                if (thumbnail != null)
                    return thumbnail;
            }

            return NativeThumbnail.GetTypeIcon(item.Extension, ContentsView.ThumbnailSize);
        }

        // ---------------------------------------------------------------- video / audio

        private void StartVideo()
        {
            _videoView = new VideoView
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black
            };

            SetBody(_videoView);

            VideoView view = _videoView;
            int generation = _contentGeneration;

            Task.Run(() =>
            {
                Playback playback = null;
                Exception error = null;

                try
                {
                    if (MediaEngine.GetLibVlc() == null)
                        error = new InvalidOperationException("The LibVLC engine could not be loaded.");
                    else
                        playback = MediaEngine.PlayVideo(view, _path);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed)
                    {
                        playback?.Dispose();
                        return;
                    }

                    if (playback == null)
                    {
                        ShowThumbnail("Playback unavailable", error?.Message);
                        return;
                    }

                    _playback = playback;

                    try
                    {
                        playback.Player.EncounteredError += OnPlaybackError;
                    }
                    catch
                    {
                        // Older LibVLC builds may not expose the event; ignore.
                    }

                    StartSkimming();
                });
            });
        }

        private void StartAudio()
        {
            ShowThumbnail("Playing audio", null, requestThumbnail: true);

            int generation = _contentGeneration;

            Task.Run(() =>
            {
                Playback playback = null;
                Exception error = null;

                try
                {
                    if (MediaEngine.GetLibVlc() == null)
                        error = new InvalidOperationException("The LibVLC engine could not be loaded.");
                    else
                        playback = MediaEngine.PlayAudio(_path);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed)
                    {
                        playback?.Dispose();
                        return;
                    }

                    if (playback == null)
                    {
                        if (_canvas != null)
                            _canvas.SetMessage("Audio playback unavailable", error?.Message);
                        return;
                    }

                    _playback = playback;
                });
            });
        }

        private void OnPlaybackError(object sender, EventArgs e)
        {
            Post(() =>
            {
                if (IsDisposed)
                    return;

                ShowThumbnail("Playback failed", "This format or codec may not be supported.");
            });
        }

        /// <summary>
        /// Skim loop: once the duration is known, cut to a new position every 3 seconds,
        /// advancing one minute of content per cut. Clips shorter than a minute play at
        /// 2x speed instead.
        /// </summary>
        private void StartSkimming()
        {
            StopSkimming();

            _skimTimer = new Timer { Interval = 200 };
            _skimTimer.Tick += OnSkimTick;
            _skimTimer.Start();
        }

        private void SeekTo(long positionMs)
        {
            if (_playback == null)
                return;

            try
            {
                _playback.Player.Time = positionMs;
            }
            catch
            {
                // A failed seek must not stop the preview.
            }
        }

        private void OnSkimTick(object sender, EventArgs e)
        {
            if (_playback == null || IsDisposed)
            {
                StopSkimming();
                return;
            }

            if (!_skimActive)
            {
                long length = _playback.Player.Length;
                if (length <= 0)
                    return;

                if (length < ShortVideoMs)
                {
                    try
                    {
                        _playback.Player.SetRate(ShortVideoRate);
                    }
                    catch
                    {
                        // Keep normal speed if the rate cannot be set.
                    }

                    StopSkimming();
                    return;
                }

                _skimLengthMs = length;
                _skimActive = true;
                _skimPositionMs = (long)(length * SkimEdgeFraction);
                SeekTo(_skimPositionMs);
                _skimTimer.Interval = SkimCutMs;
                return;
            }

            _skimPositionMs += SkimStepMs;
            long last = (long)(_skimLengthMs * (1 - SkimEdgeFraction));
            if (_skimPositionMs > last)
                _skimPositionMs = (long)(_skimLengthMs * SkimEdgeFraction);

            SeekTo(_skimPositionMs);
        }

        private void StopSkimming()
        {
            if (_skimTimer != null)
            {
                _skimTimer.Stop();
                _skimTimer.Tick -= OnSkimTick;
                _skimTimer.Dispose();
                _skimTimer = null;
            }

            _skimPositionMs = 0;
            _skimLengthMs = 0;
            _skimActive = false;
        }

        // --------------------------------------------------------------------- images

        private void StartImage()
        {
            ImageCanvas canvas = EnsureCanvas();
            canvas.SetMessage("Loading…");

            int generation = _contentGeneration;

            Task.Run(() =>
            {
                Image image = null;
                Stream stream = null;
                bool animated = false;
                Exception error = null;

                try
                {
                    image = LoadImage(_path, out stream, out animated);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed)
                    {
                        image?.Dispose();
                        stream?.Dispose();
                        return;
                    }

                    if (image == null)
                    {
                        ShowThumbnail("Preview unavailable", error?.Message);
                        return;
                    }

                    _imageStream = stream;
                    canvas.SetImage(image, animated);
                });
            });
        }

        private static Image LoadImage(string path, out Stream keepAlive, out bool animated)
        {
            keepAlive = null;
            animated = false;

            var info = new FileInfo(path);
            if (info.Length > ImageSizeLimitMb * 1024L * 1024L)
                return null;

            var memory = new MemoryStream((int)Math.Min(info.Length, int.MaxValue));
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                file.CopyTo(memory);
            }

            memory.Position = 0;
            Image image = Image.FromStream(memory, false, false);

            if (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                animated = ImageAnimator.CanAnimate(image);
            }
            else
            {
                ApplyExifOrientation(image);
            }

            keepAlive = memory;
            return image;
        }

        private static void ApplyExifOrientation(Image image)
        {
            try
            {
                const int OrientationTag = 0x0112;
                if (Array.IndexOf(image.PropertyIdList, OrientationTag) < 0)
                    return;

                int orientation = image.GetPropertyItem(OrientationTag).Value[0];
                switch (orientation)
                {
                    case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                    case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                    case 4: image.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                    case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                    case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                    case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                    case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
                }
            }
            catch
            {
                // Malformed EXIF must not prevent the image from showing.
            }
        }

        // ----------------------------------------------------------------- thumbnails

        private void ShowThumbnail(string message, string detail, bool requestThumbnail = true)
        {
            StopPlayback();

            ImageCanvas canvas = EnsureCanvas();
            if (!string.IsNullOrEmpty(message))
                canvas.SetMessage(message, detail);
            else
                canvas.SetMessage("Loading…");

            if (!requestThumbnail)
                return;

            int generation = _contentGeneration;

            Task.Run(() =>
            {
                Bitmap thumbnail = null;
                try
                {
                    thumbnail = NativeThumbnail.Get(_path, ThumbnailWidth, ThumbnailHeight);
                }
                catch
                {
                    thumbnail = null;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed)
                    {
                        thumbnail?.Dispose();
                        return;
                    }

                    if (thumbnail != null)
                        canvas.SetImage(thumbnail, false);
                    else if (string.IsNullOrEmpty(message))
                        canvas.SetMessage("No preview available");
                });
            });
        }

        // ----------------------------------------------------------------------- text

        private void StartText()
        {
            _editorHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = _theme.EditorBackground,
                Padding = new Padding(12, 10, 12, 10)
            };

            _editor = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                BorderStyle = BorderStyle.None,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                AcceptsTab = true,
                HideSelection = false,
                ReadOnly = true,
                BackColor = _theme.EditorBackground,
                ForeColor = _theme.PrimaryText,
                Font = _editorFont = new Font("Consolas", 10.5f)
            };
            _editor.TextChanged += OnEditorTextChanged;

            _editorHost.Controls.Add(_editor);

            _editorBar = BuildEditorBar();

            SetBody(_editorHost, _editorBar);

            _suppressTextChanged = true;
            _editor.Text = "Loading…";
            _suppressTextChanged = false;

            int generation = _contentGeneration;

            Task.Run(() =>
            {
                TextDocument document = null;
                Exception error = null;

                try
                {
                    document = TextFileSupport.Load(_path);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Post(() =>
                {
                    if (generation != _contentGeneration || IsDisposed || _editor == null)
                        return;

                    ApplyText(document, error);
                });
            });
        }

        private void ApplyText(TextDocument document, Exception error)
        {
            if (_editor == null)
                return;

            if (document == null)
            {
                _suppressTextChanged = true;
                _editor.Text = string.Empty;
                _suppressTextChanged = false;
                _editor.ReadOnly = true;
                if (_saveButton != null)
                    _saveButton.Enabled = false;
                SetStatus(error != null
                    ? "Could not read file: " + error.Message
                    : "File is too large to open here (limit 2 MB).");
                return;
            }

            _document = document;
            _sizeText = FormatSize(document.FileLength);

            _suppressTextChanged = true;
            _editor.Text = document.Text;
            _suppressTextChanged = false;

            _dirty = false;
            _editor.ReadOnly = document.IsReadOnly;
            if (_saveButton != null)
                _saveButton.Enabled = !document.IsReadOnly;

            SetStatus(null);
        }

        private Panel BuildEditorBar()
        {
            var bar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 34,
                BackColor = _theme.Background,
                Padding = new Padding(10, 4, 10, 4)
            };

            _saveButton = new Button
            {
                Text = "Save",
                Dock = DockStyle.Right,
                Width = 78,
                Enabled = false,
                FlatStyle = FlatStyle.Flat,
                BackColor = _theme.ButtonBackground,
                ForeColor = _theme.PrimaryText,
                TabStop = true
            };
            _saveButton.FlatAppearance.BorderColor = _theme.Separator;
            _saveButton.Click += (sender, args) => SaveText();

            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = _theme.SecondaryText,
                BackColor = Color.Transparent
            };

            bar.Controls.Add(_statusLabel);
            bar.Controls.Add(_saveButton);

            return bar;
        }

        private void OnEditorTextChanged(object sender, EventArgs e)
        {
            if (_suppressTextChanged || _document == null)
                return;

            _dirty = true;
            SetStatus(null);
        }

        private void SetStatus(string overrideText)
        {
            if (_statusLabel == null)
                return;

            if (overrideText != null)
            {
                _statusLabel.Text = overrideText;
                return;
            }

            if (_document == null)
                return;

            string encoding = _document.Encoding.WebName.ToUpperInvariant();
            string text = encoding + "  ·  " + _sizeText;

            if (_document.IsReadOnly)
                text += "  ·  Read-only";
            else if (_dirty)
                text += "  ·  Unsaved changes  ·  Ctrl+S to save";

            _statusLabel.Text = text;
        }

        private void SaveText()
        {
            if (_document == null || _editor == null)
                return;

            try
            {
                TextFileSupport.Save(_path, _editor.Text, _document);
                _dirty = false;

                try
                {
                    _sizeText = FormatSize(new FileInfo(_path).Length);
                }
                catch
                {
                    // Keep the previous size label.
                }

                SetStatus(null);
                StartDetailsLoad();
            }
            catch (Exception ex)
            {
                SetStatus("Save failed: " + ex.Message);
            }
        }

        private static string FormatSize(long bytes)
        {
            return FileSize.Format(bytes);
        }

        // -------------------------------------------------------------------- details

        private void StartDetailsLoad()
        {
            int generation = ++_detailsGeneration;

            Task.Run(() =>
            {
                FileMetadata metadata = null;
                try
                {
                    metadata = ShellDetailsReader.GetDetails(_path);
                }
                catch
                {
                    metadata = null;
                }

                Post(() =>
                {
                    if (generation != _detailsGeneration || IsDisposed)
                        return;

                    _details.SetMetadata(metadata ?? new FileMetadata
                    {
                        FileName = Path.GetFileName(_path)
                    });
                    _details.Visible = true;
                    LayoutDetails();
                });
            });
        }

        /// <summary>
        /// Pulls tags already stored inside the file (the same "Tags" row Explorer's
        /// Details pane shows) into the tag strip. Runs off the UI thread because the
        /// property handler can open the file.
        /// </summary>
        private void StartTagSync()
        {
            if (!_tagBar.Visible || string.IsNullOrEmpty(_path))
                return;

            int generation = _detailsGeneration;

            Task.Run(() =>
            {
                string[] keywords;
                try
                {
                    keywords = ShellDetailsReader.GetKeywords(_path);
                }
                catch
                {
                    return;
                }

                if (keywords == null || keywords.Length == 0)
                    return;

                bool changed;
                try
                {
                    changed = TagStore.Shared.MergeEmbeddedTags(_path, keywords);
                }
                catch
                {
                    return;
                }

                if (!changed)
                    return;

                Post(() =>
                {
                    if (generation != _detailsGeneration || IsDisposed)
                        return;

                    _tagBar.Reload();
                    _inlineTags.Reload();
                    UpdateInlineTags();
                    LayoutDetails();
                });
            });
        }

        private void LayoutDetails()
        {
            if (_details == null || _details.IsDisposed)
                return;

            int preferred = _details.MeasurePreferredHeight();
            int reserved = _isContentsMode ? 170 : 96;
            if (_tagBar.Visible)
                reserved += _tagBar.Height;
            int max = Math.Max(64, ClientSize.Height - reserved);
            _details.Height = Math.Min(preferred, max);
        }

        // -------------------------------------------------------------------- plumbing

        private ImageCanvas EnsureCanvas()
        {
            StopPlayback();

            if (_canvas == null)
                _canvas = new ImageCanvas(_theme) { Dock = DockStyle.Fill };

            if (!_body.Controls.Contains(_canvas))
                SetBody(_canvas);

            return _canvas;
        }

        private void SetBody(params Control[] content)
        {
            Control[] previous = new Control[_body.Controls.Count];
            _body.Controls.CopyTo(previous, 0);

            _body.SuspendLayout();
            _body.Controls.Clear();
            if (content.Length > 0)
                _body.Controls.AddRange(content);
            _body.ResumeLayout();

            foreach (Control control in previous)
            {
                if (control == _canvas) _canvas = null;
                if (control == _videoView) _videoView = null;
                if (control == _editorHost) { _editorHost = null; _editor = null; }
                if (control == _editorBar) { _editorBar = null; _saveButton = null; _statusLabel = null; }
                control.Dispose();
            }
        }

        private void StopPlayback()
        {
            StopSkimming();

            Playback playback = _playback;
            _playback = null;

            if (playback != null)
            {
                try { playback.Player.EncounteredError -= OnPlaybackError; } catch { }
                MediaEngine.Stop(playback.Player);
            }

            if (_videoView != null)
            {
                try { _videoView.MediaPlayer = null; } catch { }
            }

            playback?.Dispose();
        }

        private void Post(Action action)
        {
            if (IsDisposed || Disposing)
                return;

            try
            {
                if (IsHandleCreated && InvokeRequired)
                    BeginInvoke(action);
                else if (IsHandleCreated)
                    action();
            }
            catch (InvalidOperationException) { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _contentGeneration++;
                _detailsGeneration++;
                StopPlayback();
            }

            base.Dispose(disposing);

            if (disposing)
            {
                if (_imageStream != null)
                {
                    try { _imageStream.Dispose(); } catch { }
                    _imageStream = null;
                }

                if (_editorFont != null)
                {
                    try { _editorFont.Dispose(); } catch { }
                    _editorFont = null;
                }

                _thumbnailGate.Dispose();
            }
        }
    }
}
