using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VideoPreviewHandler
{
    /// <summary>
    /// Grouped, checkable tag picker and catalog editor. Tags are checked on or off for
    /// the selected file and saved to the JSON store when OK is pressed.
    /// </summary>
    internal sealed class TagEditorForm : Form
    {
        private readonly TagStore _store;
        private readonly ThemeColors _theme;
        private readonly string _path;
        private readonly TreeView _tree;
        private readonly Button _addGroup;
        private readonly Button _addTag;
        private readonly Button _rename;
        private readonly Button _delete;
        private readonly Button _import;
        private readonly Button _clear;
        private readonly Button _cancel;
        private readonly Button _ok;
        private readonly Font _groupFont;
        private readonly Font _titleFont;
        private readonly Font _treeFont;

        private bool _refreshing;

        public TagEditorForm(TagStore store, string path, ThemeColors theme)
        {
            _store = store;
            _path = path;
            _theme = theme;

            Text = "Tags";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(360, 380);
            ClientSize = new Size(440, 500);
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;
            KeyPreview = true;

            _groupFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            _titleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
            _treeFont = new Font("Segoe UI", 9f);

            var title = new Label
            {
                Text = "Tags - " + Path.GetFileName(path),
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(12, 8, 12, 0),
                Font = _titleFont,
                ForeColor = theme.PrimaryText,
                BackColor = theme.Background,
                AutoEllipsis = true
            };

            _tree = new TreeView
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                CheckBoxes = true,
                ShowLines = false,
                FullRowSelect = true,
                HideSelection = false,
                ItemHeight = 24,
                BackColor = theme.EditorBackground,
                ForeColor = theme.PrimaryText,
                Font = _treeFont,
                Margin = new Padding(12, 4, 12, 4)
            };

            var treeHost = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 4, 12, 4),
                BackColor = theme.Background
            };
            treeHost.Controls.Add(_tree);

            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 116,
                Padding = new Padding(8, 4, 8, 8),
                BackColor = theme.Background
            };

            var catalogRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = theme.Background
            };
            for (int i = 0; i < 4; i++)
                catalogRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            _addGroup = CreateButton("Add group");
            _addTag = CreateButton("Add tag");
            _rename = CreateButton("Rename");
            _delete = CreateButton("Delete");

            catalogRow.Controls.Add(_addGroup, 0, 0);
            catalogRow.Controls.Add(_addTag, 1, 0);
            catalogRow.Controls.Add(_rename, 2, 0);
            catalogRow.Controls.Add(_delete, 3, 0);

            var importRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                ColumnCount = 1,
                RowCount = 1,
                BackColor = theme.Background
            };

            _import = CreateButton("Import tags from database\u2026");
            _import.TextAlign = ContentAlignment.MiddleLeft;
            _import.Padding = new Padding(6, 0, 0, 0);
            importRow.Controls.Add(_import, 0, 0);

            var actionRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = theme.Background,
                Padding = new Padding(0, 4, 0, 0)
            };
            for (int i = 0; i < 3; i++)
                actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

            _clear = CreateButton("Clear");
            _cancel = CreateButton("Cancel");
            _ok = CreateButton("OK");

            actionRow.Controls.Add(_clear, 0, 0);
            actionRow.Controls.Add(_cancel, 1, 0);
            actionRow.Controls.Add(_ok, 2, 0);

            var rows = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = theme.Background
            };
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            rows.Controls.Add(catalogRow, 0, 0);
            rows.Controls.Add(importRow, 0, 1);
            rows.Controls.Add(actionRow, 0, 2);
            bottom.Controls.Add(rows);

            Controls.Add(treeHost);
            Controls.Add(bottom);
            Controls.Add(title);

            AcceptButton = _ok;
            CancelButton = _cancel;

            _tree.AfterCheck += OnAfterCheck;
            _tree.AfterSelect += OnAfterSelect;
            _addGroup.Click += (s, e) => AddGroup();
            _addTag.Click += (s, e) => AddTag();
            _rename.Click += (s, e) => RenameSelected();
            _delete.Click += (s, e) => DeleteSelected();
            _import.Click += (s, e) => ImportDatabase();
            _clear.Click += (s, e) => ClearChecks();
            _cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            _ok.Click += (s, e) => Save();

            RefreshTree(null, null);
        }

        private Button CreateButton(string text)
        {
            var button = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                Height = 26,
                Margin = new Padding(3),
                FlatStyle = FlatStyle.Flat,
                BackColor = _theme.ButtonBackground,
                ForeColor = _theme.PrimaryText,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = _theme.Separator;
            return button;
        }

        private void RefreshTree(string selectKind, string selectId)
        {
            _refreshing = true;
            _tree.BeginUpdate();

            TreeNode previous = _tree.SelectedNode;
            if (selectKind == null && previous != null)
            {
                if (previous.Tag is TagGroup)
                {
                    selectKind = "group";
                    selectId = ((TagGroup)previous.Tag).Id;
                }
                else if (previous.Tag is TagDefinition)
                {
                    selectKind = "tag";
                    selectId = ((TagDefinition)previous.Tag).Id;
                }
            }

            _tree.Nodes.Clear();
            var assigned = new HashSet<string>(_store.GetTagIds(_path), StringComparer.OrdinalIgnoreCase);

            foreach (TagGroup group in _store.Groups)
            {
                var groupNode = new TreeNode(group.Name)
                {
                    Tag = group,
                    NodeFont = _groupFont,
                    ForeColor = _theme.PrimaryText
                };

                foreach (TagDefinition tag in TagStore.SortTags(group.Tags))
                {
                    var tagNode = new TreeNode(tag.Name)
                    {
                        Tag = tag,
                        Checked = assigned.Contains(tag.Id),
                        ForeColor = _theme.PrimaryText
                    };
                    groupNode.Nodes.Add(tagNode);
                }

                _tree.Nodes.Add(groupNode);
                groupNode.Expand();
            }

            if (_tree.Nodes.Count == 0)
            {
                var empty = new TreeNode("No groups yet. Use Add group to start.")
                {
                    ForeColor = _theme.SecondaryText
                };
                _tree.Nodes.Add(empty);
            }

            _tree.EndUpdate();
            _refreshing = false;

            TreeNode toSelect = FindNode(selectKind, selectId);
            if (toSelect != null)
            {
                _tree.SelectedNode = toSelect;
                toSelect.EnsureVisible();
            }

            UpdateButtons();
        }

        private TreeNode FindNode(string kind, string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;

            foreach (TreeNode node in _tree.Nodes)
            {
                if (kind == "group" && node.Tag is TagGroup && ((TagGroup)node.Tag).Id == id)
                    return node;

                if (kind == "tag" && node.Tag is TagDefinition && ((TagDefinition)node.Tag).Id == id)
                    return node;

                foreach (TreeNode child in node.Nodes)
                {
                    if (kind == "tag" && child.Tag is TagDefinition &&
                        ((TagDefinition)child.Tag).Id == id)
                        return child;
                }
            }
            return null;
        }

        private void OnAfterCheck(object sender, TreeViewEventArgs e)
        {
            if (_refreshing)
                return;

            if (e.Node.Tag == null || e.Node.Tag is TagGroup)
            {
                _refreshing = true;
                e.Node.Checked = false;
                _refreshing = false;
            }
        }

        private void OnAfterSelect(object sender, TreeViewEventArgs e)
        {
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool hasGroups = _store.Groups.Length > 0;
            _addTag.Enabled = hasGroups;

            TreeNode node = _tree.SelectedNode;
            bool realNode = node != null && (node.Tag is TagGroup || node.Tag is TagDefinition);
            _rename.Enabled = realNode;
            _delete.Enabled = realNode;
        }

        private TagGroup SelectedGroup()
        {
            TreeNode node = _tree.SelectedNode;
            while (node != null && !(node.Tag is TagGroup))
                node = node.Parent;

            if (node != null)
                return (TagGroup)node.Tag;

            TagGroup[] groups = _store.Groups;
            return groups.Length > 0 ? groups[0] : null;
        }

        private void AddGroup()
        {
            string name = PromptForm.Show(this, "New group", "Group name:", string.Empty, _theme);
            if (name == null)
                return;

            TagGroup group = _store.AddGroup(name);
            if (group == null)
            {
                MessageBox.Show(this, "That group name is not valid.", "Tags",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            RefreshTree("group", group.Id);
        }

        private void AddTag()
        {
            TagGroup group = SelectedGroup();
            if (group == null)
            {
                MessageBox.Show(this, "Create a group first.", "Tags",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string name = PromptForm.Show(this, "New tag in " + group.Name, "Tag name:", string.Empty, _theme);
            if (name == null)
                return;

            TagDefinition tag = _store.AddTag(group.Id, name);
            if (tag == null)
            {
                MessageBox.Show(this, "That tag name is not valid.", "Tags",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            RefreshTree("tag", tag.Id);
            TreeNode node = FindNode("tag", tag.Id);
            if (node != null)
                node.Checked = true;
        }

        private void RenameSelected()
        {
            TreeNode node = _tree.SelectedNode;
            if (node == null)
                return;

            var group = node.Tag as TagGroup;
            if (group != null)
            {
                string name = PromptForm.Show(this, "Rename group", "Group name:", group.Name, _theme);
                if (name == null)
                    return;

                if (!_store.RenameGroup(group.Id, name))
                {
                    MessageBox.Show(this, "A group with that name already exists.", "Tags",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                RefreshTree("group", group.Id);
                return;
            }

            var tag = node.Tag as TagDefinition;
            if (tag == null)
                return;

            string newName = PromptForm.Show(this, "Rename tag", "Tag name:", tag.Name, _theme);
            if (newName == null)
                return;

            if (!_store.RenameTag(tag.Id, newName))
            {
                MessageBox.Show(this, "A tag with that name already exists in this group.", "Tags",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            RefreshTree("tag", tag.Id);
        }

        private void DeleteSelected()
        {
            TreeNode node = _tree.SelectedNode;
            if (node == null)
                return;

            var group = node.Tag as TagGroup;
            if (group != null)
            {
                DialogResult answer = MessageBox.Show(this,
                    "Delete group \"" + group.Name + "\" and all of its tags?\n" +
                    "Assigned tags are removed from all files.",
                    "Delete group", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                    return;

                _store.DeleteGroup(group.Id);
                RefreshTree(null, null);
                return;
            }

            var tag = node.Tag as TagDefinition;
            if (tag == null)
                return;

            DialogResult result = MessageBox.Show(this,
                "Delete tag \"" + tag.Name + "\" from the catalog and from all files?",
                "Delete tag", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (result != DialogResult.Yes)
                return;

            _store.DeleteTag(tag.Id);
            RefreshTree(null, null);
        }

        private void ImportDatabase()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Import tag database",
                Filter = "Tag databases (*.db;*.sqlite;*.sqlite3;*.db3)|*.db;*.sqlite;*.sqlite3;*.db3|" +
                         "All files (*.*)|*.*",
                CheckFileExists = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;

                string error;
                ImportedTagGroup[] groups = TagDbImporter.Read(dialog.FileName, out error);
                if (groups == null)
                {
                    MessageBox.Show(this, error ?? "The database could not be read.",
                        "Import tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                int added = _store.ImportCatalog(groups);
                RefreshTree(null, null);

                if (added > 0 && _store.LastError != null)
                {
                    MessageBox.Show(this,
                        "The tags were imported but the catalog could not be saved." +
                        Environment.NewLine + _store.LastError,
                        "Import tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                MessageBox.Show(this,
                    added + " tag(s) imported from " + groups.Length + " group(s)." +
                    (added == 0 ? Environment.NewLine +
                        "Every tag in that database is already in the catalog." : string.Empty),
                    "Import tags", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ClearChecks()
        {
            _refreshing = true;
            foreach (TreeNode groupNode in _tree.Nodes)
            {
                foreach (TreeNode tagNode in groupNode.Nodes)
                    tagNode.Checked = false;
            }
            _refreshing = false;
        }

        private void Save()
        {
            var ids = new List<string>();
            foreach (TreeNode groupNode in _tree.Nodes)
            {
                foreach (TreeNode tagNode in groupNode.Nodes)
                {
                    if (tagNode.Checked && tagNode.Tag is TagDefinition)
                        ids.Add(((TagDefinition)tagNode.Tag).Id);
                }
            }

            string fileError;
            if (!_store.SaveAssignments(_path, ids, out fileError))
            {
                MessageBox.Show(this,
                    "Could not save the tags file." + Environment.NewLine +
                    (_store.LastError ?? string.Empty),
                    "Tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (fileError != null)
            {
                MessageBox.Show(this,
                    "The tags were saved in this pane, but they could not be written into " +
                    "the file itself." + Environment.NewLine + fileError,
                    "Tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _groupFont.Dispose();
                _titleFont.Dispose();
                _treeFont.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    internal sealed class PromptForm : Form
    {
        private readonly TextBox _input;

        private PromptForm(string title, string label, string initial, ThemeColors theme)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ClientSize = new Size(340, 132);
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = theme.Background;
            ForeColor = theme.PrimaryText;

            var caption = new Label
            {
                Text = label,
                Left = 12,
                Top = 12,
                Width = 316,
                Height = 20,
                ForeColor = theme.PrimaryText,
                BackColor = theme.Background
            };

            _input = new TextBox
            {
                Text = initial ?? string.Empty,
                Left = 12,
                Top = 38,
                Width = 316,
                BackColor = theme.EditorBackground,
                ForeColor = theme.PrimaryText,
                BorderStyle = BorderStyle.FixedSingle
            };

            var ok = new Button
            {
                Text = "OK",
                DialogResult = DialogResult.OK,
                Left = 172,
                Top = 82,
                Width = 72,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                BackColor = theme.ButtonBackground,
                ForeColor = theme.PrimaryText,
                UseVisualStyleBackColor = false
            };
            ok.FlatAppearance.BorderColor = theme.Separator;

            var cancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Left = 252,
                Top = 82,
                Width = 76,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                BackColor = theme.ButtonBackground,
                ForeColor = theme.PrimaryText,
                UseVisualStyleBackColor = false
            };
            cancel.FlatAppearance.BorderColor = theme.Separator;

            Controls.Add(caption);
            Controls.Add(_input);
            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static string Show(IWin32Window owner, string title, string label,
            string initial, ThemeColors theme)
        {
            using (var form = new PromptForm(title, label, initial, theme))
            {
                if (form.ShowDialog(owner) != DialogResult.OK)
                    return null;

                string value = form._input.Text.Trim();
                return value.Length == 0 ? null : value;
            }
        }
    }
}
