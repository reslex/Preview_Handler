using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Paints an image scaled to fit and animates GIFs, or shows a short message when
    /// there is nothing to draw yet.
    ///
    /// GIF frames are advanced by a WinForms timer calling SelectActiveFrame instead of
    /// ImageAnimator: on current Windows builds ImageAnimator raises frame events but
    /// leaves the GDI+ image on its first frame.
    /// </summary>
    internal sealed class ImageCanvas : Control
    {
        private const int FrameDelayTag = 0x5100;

        private readonly ThemeColors _theme;
        private Image _image;
        private bool _animated;
        private int _frameCount;
        private int[] _frameDelays;
        private int _frameIndex;
        private Timer _frameTimer;
        private string _message;
        private string _messageDetail;

        public ImageCanvas(ThemeColors theme)
        {
            _theme = theme;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public bool HasImage => _image != null;

        public void SetImage(Image image, bool animate)
        {
            ClearImage();

            _image = image;
            _message = null;
            _messageDetail = null;

            if (animate && image != null && TryReadFrames(image))
            {
                _animated = true;
                _frameIndex = 0;
                ApplyDelay();
                EnsureFrameTimer().Start();
            }

            Invalidate();
        }

        public void SetMessage(string message, string detail = null)
        {
            ClearImage();
            _message = message;
            _messageDetail = detail;
            Invalidate();
        }

        public void ClearImage()
        {
            if (_frameTimer != null)
                _frameTimer.Stop();

            _animated = false;
            _frameCount = 0;
            _frameDelays = null;
            _frameIndex = 0;

            if (_image == null)
                return;

            _image.Dispose();
            _image = null;
        }

        private bool TryReadFrames(Image image)
        {
            try
            {
                if (image.FrameDimensionsList.Length == 0)
                    return false;

                int count = image.GetFrameCount(FrameDimension.Time);
                if (count <= 1)
                    return false;

                _frameCount = count;
                _frameDelays = new int[count];
                for (int i = 0; i < count; i++)
                    _frameDelays[i] = 100;

                try
                {
                    byte[] raw = image.GetPropertyItem(FrameDelayTag).Value;
                    int available = Math.Min(count, raw.Length / 4);
                    for (int i = 0; i < available; i++)
                    {
                        int milliseconds = BitConverter.ToInt32(raw, i * 4) * 10;
                        // Browsers treat 0-1 hundredths as "unset" and substitute 100 ms.
                        if (milliseconds < 20)
                            milliseconds = 100;
                        _frameDelays[i] = milliseconds;
                    }
                }
                catch
                {
                    // No timing metadata: keep the 100 ms default.
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private Timer EnsureFrameTimer()
        {
            if (_frameTimer == null)
            {
                _frameTimer = new Timer { Interval = 100 };
                _frameTimer.Tick += OnFrameTick;
            }

            return _frameTimer;
        }

        private void ApplyDelay()
        {
            if (_frameTimer != null && _frameDelays != null && _frameIndex < _frameDelays.Length)
                _frameTimer.Interval = _frameDelays[_frameIndex];
        }

        private void OnFrameTick(object sender, EventArgs e)
        {
            if (!_animated || _image == null || _frameCount <= 1)
            {
                _frameTimer.Stop();
                return;
            }

            _frameIndex = (_frameIndex + 1) % _frameCount;

            try
            {
                _image.SelectActiveFrame(FrameDimension.Time, _frameIndex);
            }
            catch
            {
                _frameTimer.Stop();
                return;
            }

            ApplyDelay();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);

            if (_image != null)
            {
                DrawFittedImage(graphics);
                return;
            }

            DrawMessage(graphics);
        }

        private void DrawFittedImage(Graphics graphics)
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;
            if (width <= 0 || height <= 0)
                return;

            float scale = Math.Min((float)width / _image.Width, (float)height / _image.Height);
            scale = Math.Min(scale, 1f);

            int drawWidth = Math.Max(1, (int)(_image.Width * scale));
            int drawHeight = Math.Max(1, (int)(_image.Height * scale));
            int x = (width - drawWidth) / 2;
            int y = (height - drawHeight) / 2;

            graphics.InterpolationMode = scale < 1f ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var attributes = new ImageAttributes();
            try
            {
                graphics.DrawImage(_image, new Rectangle(x, y, drawWidth, drawHeight),
                    0, 0, _image.Width, _image.Height, GraphicsUnit.Pixel, attributes);
            }
            finally
            {
                attributes.Dispose();
            }
        }

        private void DrawMessage(Graphics graphics)
        {
            if (string.IsNullOrEmpty(_message))
                return;

            int width = ClientSize.Width - 48;
            if (width <= 0)
                return;

            var detailFont = new Font("Segoe UI", 8.5f);
            try
            {
                int detailHeight = string.IsNullOrEmpty(_messageDetail)
                    ? 0
                    : TextRenderer.MeasureText(_messageDetail, detailFont,
                        new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height + 4;

                int messageHeight = TextRenderer.MeasureText(_message, Font,
                    new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;

                int totalHeight = messageHeight + detailHeight;
                int y = (ClientSize.Height - totalHeight) / 2;
                if (y < 12)
                    y = 12;

                TextRenderer.DrawText(graphics, _message, Font,
                    new Rectangle(24, y, width, messageHeight), _theme.SecondaryText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak |
                    TextFormatFlags.NoPrefix);

                if (!string.IsNullOrEmpty(_messageDetail))
                {
                    TextRenderer.DrawText(graphics, _messageDetail, detailFont,
                        new Rectangle(24, y + messageHeight + 4, width, detailHeight),
                        _theme.SecondaryText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak |
                        TextFormatFlags.NoPrefix);
                }
            }
            finally
            {
                detailFont.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_frameTimer != null)
                {
                    _frameTimer.Stop();
                    _frameTimer.Tick -= OnFrameTick;
                    _frameTimer.Dispose();
                    _frameTimer = null;
                }

                ClearImage();
            }

            base.Dispose(disposing);
        }
    }
}
