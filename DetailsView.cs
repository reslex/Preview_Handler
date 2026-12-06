using System;
using System.Drawing;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Draws the file name/type header plus the exact rows Windows' own Details pane
    /// shows for the selected file. Owner-drawn so it stays fast and matches the
    /// current light/dark theme.
    /// </summary>
    internal sealed class DetailsView : ScrollableControl
    {
        private const int PadX = 14;
        private const int PadTop = 10;
        private const int PadBottom = 10;

        private readonly ThemeColors _theme;
        private readonly Font _titleFont;
        private readonly Font _typeFont;
        private readonly Font _labelFont;

        private FileMetadata _metadata;
        private int _rowHeight;

        public DetailsView(ThemeColors theme)
        {
            _theme = theme;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            AutoScroll = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _titleFont = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            _typeFont = new Font("Segoe UI", 9f);
            _labelFont = new Font("Segoe UI", 9f);
        }

        public void SetMetadata(FileMetadata metadata)
        {
            _metadata = metadata;
            _rowHeight = TextRenderer.MeasureText("Xg", _labelFont).Height + 7;
            AutoScrollMinSize = new Size(0, MeasurePreferredHeight());
            Invalidate();
        }

        public int MeasurePreferredHeight()
        {
            int titleHeight = TextRenderer.MeasureText("Xg", _titleFont).Height;
            int typeHeight = TextRenderer.MeasureText("Xg", _typeFont).Height;

            int height = PadTop + titleHeight + 2 + typeHeight + 10;
            if (_metadata != null && _metadata.Rows.Count > 0)
                height += 1 + 8 + _metadata.Rows.Count * _rowHeight + PadBottom;
            else
                height += PadBottom;

            return height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);

            if (_metadata == null)
                return;

            graphics.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);

            int width = ClientSize.Width;
            int available = Math.Max(40, width - PadX * 2);

            int titleHeight = TextRenderer.MeasureText("Xg", _titleFont).Height;
            int y = PadTop;

            TextRenderer.DrawText(graphics, _metadata.FileName,
                _titleFont, new Rectangle(PadX, y, available, titleHeight),
                _theme.PrimaryText,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left);

            y += titleHeight + 2;

            if (!string.IsNullOrEmpty(_metadata.TypeText))
            {
                int typeHeight = TextRenderer.MeasureText("Xg", _typeFont).Height;
                TextRenderer.DrawText(graphics, _metadata.TypeText,
                    _typeFont, new Rectangle(PadX, y, available, typeHeight),
                    _theme.SecondaryText,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left);
                y += typeHeight;
            }

            y += 10;

            if (_metadata.Rows.Count > 0)
            {
                using (var pen = new Pen(_theme.Separator))
                    graphics.DrawLine(pen, PadX, y, width - PadX, y);

                y += 9;

                foreach (PropertyRow row in _metadata.Rows)
                {
                    var rowBounds = new Rectangle(PadX, y, available, _rowHeight);
                    DrawRow(graphics, row, rowBounds);
                    y += _rowHeight;
                }
            }
        }

        private void DrawRow(Graphics graphics, PropertyRow row, Rectangle bounds)
        {
            int labelWidth = Math.Min(bounds.Width / 2, TextRenderer.MeasureText(row.Label, _labelFont).Width + 12);
            int gap = 12;

            TextRenderer.DrawText(graphics, row.Label, _labelFont,
                new Rectangle(bounds.X, bounds.Y, labelWidth, bounds.Height),
                _theme.SecondaryText,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left |
                TextFormatFlags.VerticalCenter);

            int valueX = bounds.X + labelWidth + gap;
            int valueWidth = bounds.Right - valueX;
            if (valueWidth <= 0)
                return;

            TextRenderer.DrawText(graphics, row.Value, _labelFont,
                new Rectangle(valueX, bounds.Y, valueWidth, bounds.Height),
                _theme.PrimaryText,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Right |
                TextFormatFlags.VerticalCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont.Dispose();
                _typeFont.Dispose();
                _labelFont.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
