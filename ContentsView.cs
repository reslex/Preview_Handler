using System;
using System.Drawing;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Scrollable grid of a folder's or archive's immediate children. Icons and
    /// thumbnails are requested lazily for the tiles that are on screen, so listing a
    /// directory with thousands of photos stays instant.
    /// </summary>
    internal sealed class ContentsView : ScrollableControl
    {
        private const int Pad = 10;
        private const int HeaderHeight = 30;
        private const int TileWidth = 96;
        private const int TileHeight = 118;
        public const int ThumbnailSize = 64;
        private const int ThumbTop = 6;
        private const int NameTop = 72;
        private const int NameHeight = 28;
        private const int MetaTop = 101;
        private const int MetaHeight = 14;

        private readonly ThemeColors _theme;
        private readonly Font _headerFont;
        private readonly Font _nameFont;
        private readonly Font _metaFont;
        private readonly ToolTip _toolTip;

        private ContentListing _listing;
        private string _toolTipText;

        public ContentsView(ThemeColors theme)
        {
            _theme = theme;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            AutoScroll = true;
            TabStop = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _headerFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            _nameFont = new Font("Segoe UI", 9f);
            _metaFont = new Font("Segoe UI", 8f);
            _toolTip = new ToolTip { InitialDelay = 500, ReshowDelay = 100 };
        }

        /// <summary>Raised on the UI thread when a visible tile needs its icon/thumbnail.</summary>
        public event Action<ContentItem> ThumbnailNeeded;

        public void SetListing(ContentListing listing)
        {
            _listing = listing;
            if (listing != null)
            {
                for (int i = 0; i < listing.Items.Count; i++)
                    listing.Items[i].Index = i;
            }

            AutoScrollPosition = Point.Empty;
            UpdateScrollExtent();
            Invalidate();
        }

        public void SetThumbnail(ContentItem item, Bitmap image)
        {
            if (item == null || image == null)
                return;

            item.Thumbnail = image;
            if (item.Index >= 0)
            {
                Rectangle bounds = TileBounds(item.Index);
                bounds.Offset(AutoScrollPosition);
                Invalidate(bounds);
            }
        }

        private int ColumnCount
        {
            get
            {
                int usable = Math.Max(TileWidth, ClientSize.Width - Pad * 2 - SystemInformation.VerticalScrollBarWidth);
                return Math.Max(1, usable / TileWidth);
            }
        }

        private void UpdateScrollExtent()
        {
            int count = _listing == null ? 0 : _listing.Items.Count;
            int columns = ColumnCount;
            int rows = count == 0 ? 0 : (count + columns - 1) / columns;
            int height = HeaderHeight + rows * TileHeight + Pad;

            AutoScrollMinSize = new Size(0, height);
        }

        private Rectangle TileBounds(int index)
        {
            int columns = ColumnCount;
            int row = index / columns;
            int column = index % columns;

            return new Rectangle(
                Pad + column * TileWidth,
                HeaderHeight + row * TileHeight,
                TileWidth,
                TileHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);

            if (_listing == null)
                return;

            DrawHeader(graphics);

            if (_listing.Items.Count == 0)
            {
                string text = _listing.IsArchive ? "This archive is empty" : "This folder is empty";
                var bounds = new Rectangle(Pad, HeaderHeight + Pad, Math.Max(40, ClientSize.Width - Pad * 2), 40);
                TextRenderer.DrawText(graphics, text, _nameFont, bounds, _theme.SecondaryText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            int firstIndex = FirstVisibleIndex();
            int lastIndex = LastVisibleIndex();

            // TextRenderer draws through GDI, which ignores a GDI+ transform, so the
            // scroll offset is applied per tile instead of to the whole surface.
            Point scroll = AutoScrollPosition;
            graphics.SetClip(new Rectangle(0, HeaderHeight,
                ClientSize.Width, Math.Max(0, ClientSize.Height - HeaderHeight)));

            for (int i = firstIndex; i <= lastIndex && i < _listing.Items.Count; i++)
            {
                ContentItem item = _listing.Items[i];
                if (item.Thumbnail == null && ThumbnailNeeded != null)
                    ThumbnailNeeded(item);

                Rectangle bounds = TileBounds(i);
                bounds.Offset(scroll);
                DrawTile(graphics, item, bounds);
            }
        }

        private int FirstVisibleIndex()
        {
            int scrollY = -AutoScrollPosition.Y;
            int row = Math.Max(0, (scrollY - HeaderHeight) / TileHeight);
            return row * ColumnCount;
        }

        private int LastVisibleIndex()
        {
            int scrollY = -AutoScrollPosition.Y;
            int row = Math.Max(0, (scrollY + ClientSize.Height - HeaderHeight) / TileHeight);
            return (row + 1) * ColumnCount - 1;
        }

        private void DrawHeader(Graphics graphics)
        {
            int folders = _listing.FolderCount;
            int files = _listing.FileCount;

            string summary = (folders + files) + (folders + files == 1 ? " item" : " items");
            if (folders > 0)
                summary += "  ·  " + folders + (folders == 1 ? " folder" : " folders");
            if (!string.IsNullOrEmpty(_listing.Note))
                summary += "  ·  " + _listing.Note;
            if (_listing.Truncated)
                summary += "  ·  first 20,000 entries";

            TextRenderer.DrawText(graphics, summary, _headerFont,
                new Rectangle(Pad, 0, Math.Max(40, ClientSize.Width - Pad * 2), HeaderHeight),
                _theme.SecondaryText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix);

            using (var pen = new Pen(_theme.Separator))
                graphics.DrawLine(pen, Pad, HeaderHeight - 1, ClientSize.Width - Pad, HeaderHeight - 1);
        }

        private void DrawTile(Graphics graphics, ContentItem item, Rectangle bounds)
        {
            var thumbBox = new Rectangle(
                bounds.X + (TileWidth - ThumbnailSize) / 2,
                bounds.Y + ThumbTop,
                ThumbnailSize,
                ThumbnailSize);

            if (item.Thumbnail != null)
            {
                Image image = item.Thumbnail;
                float scale = Math.Min((float)ThumbnailSize / image.Width, (float)ThumbnailSize / image.Height);
                int width = Math.Max(1, (int)Math.Round(image.Width * scale));
                int height = Math.Max(1, (int)Math.Round(image.Height * scale));
                var destination = new Rectangle(
                    thumbBox.X + (ThumbnailSize - width) / 2,
                    thumbBox.Y + (ThumbnailSize - height) / 2,
                    width,
                    height);

                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(image, destination);
            }

            TextRenderer.DrawText(graphics, item.Name, _nameFont,
                new Rectangle(bounds.X + 2, bounds.Y + NameTop, TileWidth - 4, NameHeight),
                _theme.PrimaryText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(graphics, item.MetaText, _metaFont,
                new Rectangle(bounds.X + 2, bounds.Y + MetaTop, TileWidth - 4, MetaHeight),
                _theme.SecondaryText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            ContentItem item = ItemAt(e.Location);
            string text = item == null ? null : item.Name + "\n" + item.MetaText;

            if (text != _toolTipText)
            {
                _toolTipText = text;
                _toolTip.SetToolTip(this, text);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _toolTipText = null;
            _toolTip.SetToolTip(this, null);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
        }

        private ContentItem ItemAt(Point point)
        {
            if (_listing == null)
                return null;

            int contentY = point.Y - AutoScrollPosition.Y;
            if (contentY < HeaderHeight)
                return null;

            int columns = ColumnCount;
            int column = (point.X - Pad) / TileWidth;
            int row = (contentY - HeaderHeight) / TileHeight;
            if (column < 0 || column >= columns)
                return null;

            int index = row * columns + column;
            return index >= 0 && index < _listing.Items.Count ? _listing.Items[index] : null;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            int page = Math.Max(TileHeight, ClientSize.Height - HeaderHeight - TileHeight);
            int target = -AutoScrollPosition.Y;

            switch (e.KeyCode)
            {
                case Keys.Up: target -= TileHeight; break;
                case Keys.Down: target += TileHeight; break;
                case Keys.PageUp: target -= page; break;
                case Keys.PageDown: target += page; break;
                case Keys.Home: target = 0; break;
                case Keys.End: target = int.MaxValue; break;
                default: return;
            }

            int max = Math.Max(0, AutoScrollMinSize.Height - ClientSize.Height);
            target = Math.Max(0, Math.Min(max, target));
            AutoScrollPosition = new Point(0, target);
            Invalidate();
            e.Handled = true;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScrollExtent();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headerFont.Dispose();
                _nameFont.Dispose();
                _metaFont.Dispose();
                _toolTip.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
