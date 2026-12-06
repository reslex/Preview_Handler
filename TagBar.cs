using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Compact tag strip above the preview. Assigned tags are chips; clicking a chip
    /// removes it, and the Edit link opens the grouped tag editor.
    /// </summary>
    internal sealed class TagBar : Control
    {
        private const int PadX = 12;
        private const int PadTop = 8;
        private const int PadBottom = 8;
        private const int HeaderHeight = 20;
        private const int ChipHeight = 23;
        private const int ChipGap = 6;
        private const int ChipPadX = 8;
        private const int RemoveWidth = 14;

        private readonly ThemeColors _theme;
        private readonly TagStore _store;
        private readonly Font _headerFont;
        private readonly Font _chipFont;
        private readonly List<ChipInfo> _chips = new List<ChipInfo>();

        private string _path;
        private string[] _assigned = new string[0];
        private TagDefinition[] _tagDefinitions = new TagDefinition[0];
        private Rectangle _editBounds;
        private int _hoverChip = -1;
        private bool _hoverEdit;

        public TagBar(ThemeColors theme, TagStore store)
        {
            _theme = theme;
            _store = store;

            Dock = DockStyle.Top;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            Visible = false;
            TabStop = true;
            AccessibleName = "Tags";

            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _headerFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            _chipFont = new Font("Segoe UI", 8.5f);
            Height = MeasureHeight(240);
        }

        public event EventHandler PreferredHeightChanged;

        /// <summary>Raised after chips change, so the pane can re-read the Details row.</summary>
        public event EventHandler TagsChanged;

        public void SetPath(string path)
        {
            _path = path;
            Visible = !string.IsNullOrEmpty(path);
            Reload();
        }

        public void Reload()
        {
            if (string.IsNullOrEmpty(_path))
            {
                _assigned = new string[0];
                _tagDefinitions = new TagDefinition[0];
            }
            else
            {
                _assigned = _store.GetTagIds(_path);
                _tagDefinitions = TagStore.SortTags(_assigned
                    .Select(id => _store.FindTag(id))
                    .Where(tag => tag != null));
            }

            UpdateHeight();
            Invalidate();
        }

        public int MeasureHeight(int width)
        {
            int height = PadTop + HeaderHeight + 2;
            var chips = new List<ChipInfo>();
            height = ArrangeChips(Math.Max(width, 120), height, chips);
            return height + PadBottom;
        }

        private int ArrangeChips(int width, int top, List<ChipInfo> chips)
        {
            if (_tagDefinitions.Length == 0)
                return top + ChipHeight;

            int x = PadX;
            int y = top;

            foreach (TagDefinition tag in _tagDefinitions)
            {
                int available = Math.Max(60, width - PadX * 2);
                int measured = TextRenderer.MeasureText(tag.Name, _chipFont).Width +
                               ChipPadX * 2 + RemoveWidth;
                int chipWidth = Math.Min(measured, available);

                if (x > PadX && x + chipWidth > width - PadX)
                {
                    x = PadX;
                    y += ChipHeight + ChipGap;
                }

                chips.Add(new ChipInfo
                {
                    Id = tag.Id,
                    Name = tag.Name,
                    Bounds = new Rectangle(x, y, chipWidth, ChipHeight)
                });

                x += chipWidth + ChipGap;
            }

            return y + ChipHeight;
        }

        private void UpdateHeight()
        {
            int height = MeasureHeight(Width);
            if (Height == height)
                return;

            Height = height;
            EventHandler handler = PreferredHeightChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateHeight();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            if (string.IsNullOrEmpty(_path))
                return;

            int width = ClientSize.Width;

            _chips.Clear();
            ArrangeChips(Math.Max(width, 120), PadTop + HeaderHeight + 2, _chips);

            TextRenderer.DrawText(graphics, "Tags", _headerFont,
                new Rectangle(PadX, PadTop, width / 2, HeaderHeight),
                _theme.SecondaryText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            string editText = "Edit tags";
            int editWidth = TextRenderer.MeasureText(editText, _chipFont).Width;
            _editBounds = new Rectangle(width - PadX - editWidth, PadTop,
                editWidth, HeaderHeight);

            TextRenderer.DrawText(graphics, editText, _chipFont, _editBounds,
                _hoverEdit ? _theme.PrimaryText : _theme.Accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            if (_chips.Count == 0)
            {
                var emptyBounds = new Rectangle(PadX, PadTop + HeaderHeight + 2,
                    Math.Max(20, width - PadX * 2), ChipHeight);
                TextRenderer.DrawText(graphics, "No tags yet", _chipFont, emptyBounds,
                    _theme.SecondaryText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            else
            {
                for (int i = 0; i < _chips.Count; i++)
                    DrawChip(graphics, _chips[i], i == _hoverChip);
            }

            using (var pen = new Pen(_theme.Separator))
                graphics.DrawLine(pen, PadX, ClientSize.Height - 1, width - PadX, ClientSize.Height - 1);
        }

        private void DrawChip(Graphics graphics, ChipInfo chip, bool hover)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = RoundedRect(chip.Bounds, 5))
            {
                using (var brush = new SolidBrush(
                    hover ? ControlPaint.Light(_theme.ButtonBackground) : _theme.ButtonBackground))
                    graphics.FillPath(brush, path);

                using (var pen = new Pen(hover ? _theme.Accent : _theme.Separator))
                    graphics.DrawPath(pen, path);
            }

            int textWidth = Math.Max(8, chip.Bounds.Width - ChipPadX * 2 - RemoveWidth);
            var textBounds = new Rectangle(chip.Bounds.X + ChipPadX, chip.Bounds.Y,
                textWidth, chip.Bounds.Height);

            TextRenderer.DrawText(graphics, chip.Name, _chipFont, textBounds,
                _theme.PrimaryText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            var removeBounds = new Rectangle(
                chip.Bounds.Right - RemoveWidth - 5, chip.Bounds.Y,
                RemoveWidth, chip.Bounds.Height);

            TextRenderer.DrawText(graphics, "x", _chipFont, removeBounds,
                _theme.SecondaryText,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            int chip = ChipAt(e.Location);
            bool edit = _editBounds.Contains(e.Location);

            if (chip != _hoverChip || edit != _hoverEdit)
            {
                _hoverChip = chip;
                _hoverEdit = edit;
                Cursor = (chip >= 0 || edit) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);

            if (_hoverChip != -1 || _hoverEdit)
            {
                _hoverChip = -1;
                _hoverEdit = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left)
                return;

            int chip = ChipAt(e.Location);
            if (chip >= 0)
            {
                RemoveChip(_chips[chip].Id);
                return;
            }

            if (_editBounds.Contains(e.Location))
                OpenEditor();
        }

        private void RemoveChip(string tagId)
        {
            if (string.IsNullOrEmpty(_path))
                return;

            string[] remaining = _assigned
                .Where(id => !string.Equals(id, tagId, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            string fileError;
            if (!_store.SaveAssignments(_path, remaining, out fileError))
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
                    "The tag was removed in this pane, but it could not be written into " +
                    "the file itself." + Environment.NewLine + fileError,
                    "Tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Reload();
            RaiseTagsChanged();
        }

        private void OpenEditor()
        {
            if (string.IsNullOrEmpty(_path))
                return;

            using (var form = new TagEditorForm(_store, _path, _theme))
                form.ShowDialog();

            Reload();
            RaiseTagsChanged();
        }

        private void RaiseTagsChanged()
        {
            EventHandler handler = TagsChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private int ChipAt(Point point)
        {
            for (int i = 0; i < _chips.Count; i++)
            {
                if (_chips[i].Bounds.Contains(point))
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
                _headerFont.Dispose();
                _chipFont.Dispose();
            }

            base.Dispose(disposing);
        }

        private sealed class ChipInfo
        {
            public string Id;
            public string Name;
            public Rectangle Bounds;
        }
    }
}
