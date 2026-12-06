using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Grouped, checkable tag list beside the preview. The pane only shows the rail when
    /// it is wide enough, so narrow preview panes keep the media area intact.
    /// </summary>
    internal sealed class InlineTagsView : ScrollableControl
    {
        private const int PadX = 10;
        private const int CaptionTop = 8;
        private const int CaptionHeight = 22;
        private const int HeaderHeight = 24;
        private const int RowHeight = 24;
        private const int SectionGap = 6;
        private const int BoxSize = 14;
        private const int TextIndent = 24;

        private readonly ThemeColors _theme;
        private readonly TagStore _store;
        private readonly Font _captionFont;
        private readonly Font _groupFont;
        private readonly Font _tagFont;
        private readonly List<Row> _rows = new List<Row>();

        private HashSet<string> _assigned =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _path;
        private int _hover = -1;

        public InlineTagsView(ThemeColors theme, TagStore store)
        {
            _theme = theme;
            _store = store;

            Dock = DockStyle.Right;
            Width = 208;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            Visible = false;
            TabStop = false;
            AutoScroll = true;
            AccessibleName = "Tag picker";

            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);

            _captionFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _groupFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _tagFont = new Font("Segoe UI", 8.5f);
        }

        /// <summary>Raised after a tag was toggled for the selected file.</summary>
        public event EventHandler TagsChanged;

        public bool HasTags
        {
            get { return _rows.Any(row => !row.Header); }
        }

        public void SetPath(string path)
        {
            _path = path;
            Reload();
        }

        public void Reload()
        {
            _rows.Clear();
            _assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(_path))
            {
                foreach (string id in _store.GetTagIds(_path))
                    _assigned.Add(id);
            }

            int top = CaptionTop + CaptionHeight;

            if (!string.IsNullOrEmpty(_path))
            {
                foreach (TagGroup group in _store.Groups)
                {
                    TagDefinition[] tags = TagStore.SortTags(group.Tags);
                    if (tags.Length == 0)
                        continue;

                    _rows.Add(new Row
                    {
                        Header = true,
                        Text = group.Name,
                        Top = top,
                        Height = HeaderHeight
                    });
                    top += HeaderHeight;

                    foreach (TagDefinition tag in tags)
                    {
                        _rows.Add(new Row
                        {
                            Tag = tag,
                            Text = tag.Name,
                            Checked = _assigned.Contains(tag.Id),
                            Top = top,
                            Height = RowHeight
                        });
                        top += RowHeight;
                    }

                    top += SectionGap;
                }
            }

            AutoScrollMinSize = new Size(0, top + 4);
            _hover = -1;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);

            using (var pen = new Pen(_theme.Separator))
                graphics.DrawLine(pen, 0, 0, 0, ClientSize.Height);

            // TextRenderer draws through GDI, which ignores a GDI+ transform, so the
            // scroll offset is applied to every rectangle instead of to the surface.
            Point scroll = AutoScrollPosition;

            var caption = new Rectangle(PadX + scroll.X, CaptionTop + scroll.Y,
                Math.Max(20, ClientSize.Width - PadX * 2), CaptionHeight);
            TextRenderer.DrawText(graphics, "Add tags", _captionFont, caption,
                _theme.SecondaryText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                Rectangle bounds = BoundsOf(row);
                bounds.Offset(scroll);

                if (row.Header)
                {
                    TextRenderer.DrawText(graphics, row.Text, _groupFont,
                        new Rectangle(bounds.X, bounds.Y + 4, bounds.Width,
                            bounds.Height - 4),
                        _theme.SecondaryText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    continue;
                }

                if (i == _hover)
                    FillHover(graphics, bounds);

                DrawCheckBox(graphics, bounds, row.Checked);

                TextRenderer.DrawText(graphics, row.Text, _tagFont,
                    new Rectangle(bounds.X + TextIndent, bounds.Y,
                        Math.Max(8, bounds.Width - TextIndent), bounds.Height),
                    _theme.PrimaryText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        private void FillHover(Graphics graphics, Rectangle bounds)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            var fill = new Rectangle(bounds.X - 4, bounds.Y + 1, bounds.Width + 8,
                bounds.Height - 2);

            using (GraphicsPath path = RoundedRect(fill, 4))
            using (var brush = new SolidBrush(_theme.ButtonBackground))
                graphics.FillPath(brush, path);
        }

        private void DrawCheckBox(Graphics graphics, Rectangle bounds, bool isChecked)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            var box = new Rectangle(bounds.X + 2,
                bounds.Y + (bounds.Height - BoxSize) / 2, BoxSize, BoxSize);

            using (GraphicsPath path = RoundedRect(box, 3))
            {
                using (var brush = new SolidBrush(
                    isChecked ? _theme.Accent : _theme.EditorBackground))
                    graphics.FillPath(brush, path);

                using (var pen = new Pen(isChecked ? _theme.Accent : _theme.Separator))
                    graphics.DrawPath(pen, path);
            }

            if (!isChecked)
                return;

            using (var pen = new Pen(_theme.Background, 2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                graphics.DrawLines(pen, new[]
                {
                    new Point(box.Left + 3, box.Top + 7),
                    new Point(box.Left + 6, box.Top + 10),
                    new Point(box.Left + 11, box.Top + 4)
                });
            }
        }

        private Rectangle BoundsOf(Row row)
        {
            return new Rectangle(PadX, row.Top,
                Math.Max(40, ClientSize.Width - PadX * 2), row.Height);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            int hit = RowAt(e.Location);
            bool overTag = hit >= 0 && !_rows[hit].Header;

            if (hit != _hover)
            {
                _hover = hit;
                Cursor = overTag ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);

            if (_hover != -1)
            {
                _hover = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left)
                return;

            Focus();

            int hit = RowAt(e.Location);
            if (hit < 0 || _rows[hit].Header)
                return;

            Toggle(_rows[hit]);
        }

        private void Toggle(Row row)
        {
            if (row.Tag == null || string.IsNullOrEmpty(_path))
                return;

            var ids = new List<string>(_assigned);
            if (_assigned.Contains(row.Tag.Id))
            {
                ids.RemoveAll(id => string.Equals(id, row.Tag.Id,
                    StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                ids.Add(row.Tag.Id);
            }

            string fileError;
            if (!_store.SaveAssignments(_path, ids, out fileError))
            {
                MessageBox.Show(this,
                    "Could not save the tags file." + Environment.NewLine +
                    (_store.LastError ?? string.Empty),
                    "Tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Reload();
                return;
            }

            if (fileError != null)
            {
                MessageBox.Show(this,
                    "The tags were changed in this pane, but they could not be written " +
                    "into the file itself." + Environment.NewLine + fileError,
                    "Tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Reload();
            RaiseTagsChanged();
        }

        private void RaiseTagsChanged()
        {
            EventHandler handler = TagsChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private int RowAt(Point point)
        {
            point.Offset(-AutoScrollPosition.X, -AutoScrollPosition.Y);

            for (int i = 0; i < _rows.Count; i++)
            {
                if (BoundsOf(_rows[i]).Contains(point))
                    return i;
            }
            return -1;
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int diameter = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _captionFont.Dispose();
                _groupFont.Dispose();
                _tagFont.Dispose();
            }

            base.Dispose(disposing);
        }

        private sealed class Row
        {
            public bool Header;
            public string Text;
            public TagDefinition Tag;
            public bool Checked;
            public int Top;
            public int Height;
        }
    }
}
