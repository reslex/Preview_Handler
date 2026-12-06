using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace VideoPreviewHandler
{
    [DataContract]
    internal sealed class TagDefinition
    {
        [DataMember(Name = "id", Order = 1)]
        public string Id;

        [DataMember(Name = "name", Order = 2)]
        public string Name;
    }

    [DataContract]
    internal sealed class TagGroup
    {
        [DataMember(Name = "id", Order = 1)]
        public string Id;

        [DataMember(Name = "name", Order = 2)]
        public string Name;

        [DataMember(Name = "tags", Order = 3)]
        public List<TagDefinition> Tags = new List<TagDefinition>();
    }

    [DataContract]
    internal sealed class TagDocument
    {
        [DataMember(Name = "version", Order = 1)]
        public int Version = 1;

        [DataMember(Name = "groups", Order = 2)]
        public List<TagGroup> Groups = new List<TagGroup>();

        [DataMember(Name = "assignments", Order = 3)]
        public Dictionary<string, List<string>> Assignments =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // Keyword names last seen inside each file. Used to only merge tags that are
        // new in the file's own metadata, so a tag removed in this pane stays removed.
        [DataMember(Name = "synced", Order = 4)]
        public Dictionary<string, List<string>> Synced =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Groups, tag names and per-file tag assignments in one JSON file. There is no
    /// database and no service: the file lives under the user's roaming profile and is
    /// rewritten atomically on every change.
    /// </summary>
    internal sealed class TagStore
    {
        private const int MaxNameLength = 80;
        public const string ImportedGroupName = "Imported";

        public static readonly string DefaultPath = ResolveDefaultPath();

        private static readonly object SharedGate = new object();
        private static TagStore _shared;
        private static bool _lowIntegrityFolder;

        private readonly object _gate = new object();
        private readonly string _path;
        private TagDocument _document;

        public TagStore(string path)
        {
            _path = path;
            _document = LoadDocument(path);
        }

        public static TagStore Shared
        {
            get
            {
                lock (SharedGate)
                {
                    if (_shared == null)
                        _shared = new TagStore(DefaultPath);
                    return _shared;
                }
            }
        }

        public string FilePath
        {
            get { return _path; }
        }

        public string LastError { get; private set; }

        public TagGroup[] Groups
        {
            get
            {
                lock (_gate)
                    return _document.Groups.ToArray();
            }
        }

        public string[] GetTagIds(string path)
        {
            if (string.IsNullOrEmpty(path))
                return new string[0];

            lock (_gate)
            {
                List<string> ids;
                if (!_document.Assignments.TryGetValue(KeyFor(path), out ids) || ids == null)
                    return new string[0];

                return ids.Where(id => FindTagLocked(id) != null).ToArray();
            }
        }

        public TagDefinition FindTag(string tagId)
        {
            lock (_gate)
                return FindTagLocked(tagId);
        }

        public TagGroup FindGroup(string groupId)
        {
            lock (_gate)
                return _document.Groups.FirstOrDefault(g => g.Id == groupId);
        }

        public TagGroup GroupOfTag(string tagId)
        {
            lock (_gate)
            {
                foreach (TagGroup group in _document.Groups)
                {
                    if (group.Tags.Any(t => t.Id == tagId))
                        return group;
                }
                return null;
            }
        }

        /// <summary>Alphabetical order for tag names, following the user's language.</summary>
        public static readonly StringComparer TagNameComparer =
            StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, true);

        public static TagDefinition[] SortTags(IEnumerable<TagDefinition> tags)
        {
            return tags
                .OrderBy(tag => tag.Name ?? string.Empty, TagNameComparer)
                .ToArray();
        }

        /// <summary>
        /// Saves the assignment list and mirrors it into the file. Returns false only when
        /// the catalog itself could not be saved; a file that cannot be written reports its
        /// reason through <paramref name="fileError"/> while the assignment stays saved.
        /// </summary>
        public bool SaveAssignments(string path, IEnumerable<string> tagIds, out string fileError)
        {
            fileError = null;
            if (!SetTagIds(path, tagIds))
                return false;

            WriteEmbeddedTags(path, out fileError);
            return true;
        }

        public bool SetTagIds(string path, IEnumerable<string> tagIds)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            lock (_gate)
            {
                string key = KeyFor(path);
                var valid = new List<string>();
                foreach (string id in tagIds.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (FindTagLocked(id) != null)
                        valid.Add(id);
                }

                if (valid.Count == 0)
                    _document.Assignments.Remove(key);
                else
                    _document.Assignments[key] = valid;

                return SaveLocked();
            }
        }

        /// <summary>
        /// Mirrors the file's current assignment into the file's own metadata and records
        /// the resulting keyword list, so the embedded-tag sync does not treat the tags we
        /// just wrote as new arrivals. Returns false with a readable reason when the file
        /// type has no writable property handler; the catalog assignment is still saved.
        /// </summary>
        public bool WriteEmbeddedTags(string path, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path))
                return true;

            string[] names;
            lock (_gate)
                names = NamesLocked(KeyFor(path));

            if (!TagFileWriter.TryWrite(path, names, out error))
            {
                if (_lowIntegrityFolder)
                {
                    error = (error ?? string.Empty) + Environment.NewLine +
                        "The tag catalog had to fall back to AppData\\LocalLow, which means " +
                        "Explorer is most likely hosting this preview at low integrity. " +
                        "Rerun the Video Hover Preview setup.";
                }
                return false;
            }

            lock (_gate)
            {
                _document.Synced[KeyFor(path)] = new List<string>(names);
                SaveLocked();
            }
            return true;
        }

        private string[] NamesLocked(string key)
        {
            List<string> ids;
            if (!_document.Assignments.TryGetValue(key, out ids) || ids == null)
                return new string[0];

            var names = new List<string>(ids.Count);
            foreach (string id in ids)
            {
                TagDefinition tag = FindTagLocked(id);
                if (tag != null && !string.IsNullOrWhiteSpace(tag.Name))
                    names.Add(tag.Name);
            }
            return names.ToArray();
        }

        /// <summary>
        /// Merges the tags a file already carries in its own metadata (System.Keywords)
        /// into this catalog. Only names that were not part of the previous snapshot are
        /// added, so deleting a chip here is not undone the next time the file is shown.
        /// Returns true when the file's assignment list changed.
        /// </summary>
        public bool MergeEmbeddedTags(string path, IEnumerable<string> names)
        {
            if (string.IsNullOrEmpty(path) || names == null)
                return false;

            var cleaned = new List<string>();
            foreach (string raw in names)
            {
                string name = CleanName(raw);
                if (name == null)
                    continue;
                if (cleaned.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                cleaned.Add(name);
            }

            if (cleaned.Count == 0)
                return false;

            lock (_gate)
            {
                string key = KeyFor(path);

                List<string> previous;
                if (!_document.Synced.TryGetValue(key, out previous) || previous == null)
                    previous = new List<string>();

                var known = new HashSet<string>(previous, StringComparer.OrdinalIgnoreCase);

                bool assignmentChanged = false;
                List<string> assigned;
                if (!_document.Assignments.TryGetValue(key, out assigned) || assigned == null)
                    assigned = new List<string>();

                foreach (string name in cleaned)
                {
                    if (known.Contains(name))
                        continue;

                    TagDefinition tag = FindTagByNameLocked(name);
                    if (tag == null)
                        tag = AddTagLocked(ImportedGroupName, name);
                    if (tag == null)
                        continue;

                    if (!assigned.Contains(tag.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        assigned.Add(tag.Id);
                        assignmentChanged = true;
                    }
                }

                if (assigned.Count > 0)
                    _document.Assignments[key] = assigned;
                else
                    _document.Assignments.Remove(key);

                bool snapshotChanged = previous.Count != cleaned.Count ||
                    !cleaned.All(name => known.Contains(name));
                if (snapshotChanged)
                    _document.Synced[key] = cleaned;

                if (assignmentChanged || snapshotChanged)
                    SaveLocked();

                return assignmentChanged;
            }
        }

        /// <summary>
        /// Adds groups and tags from an imported catalog, keeping existing groups and
        /// skipping duplicates. Returns the number of tags added.
        /// </summary>
        public int ImportCatalog(IEnumerable<ImportedTagGroup> groups)
        {
            if (groups == null)
                return 0;

            lock (_gate)
            {
                int added = 0;

                foreach (ImportedTagGroup imported in groups)
                {
                    if (imported == null)
                        continue;

                    string groupName = CleanName(imported.Name) ?? ImportedGroupName;
                    TagGroup group = _document.Groups.FirstOrDefault(
                        g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));

                    if (group == null)
                    {
                        group = new TagGroup { Id = NewId(), Name = groupName };
                        _document.Groups.Add(group);
                    }

                    foreach (string raw in imported.Tags)
                    {
                        string name = CleanName(raw);
                        if (name == null)
                            continue;
                        if (group.Tags.Any(t =>
                                string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        group.Tags.Add(new TagDefinition { Id = NewId(), Name = name });
                        added++;
                    }
                }

                if (added > 0)
                    SaveLocked();

                return added;
            }
        }

        public TagGroup AddGroup(string name)
        {
            name = CleanName(name);
            if (name == null)
                return null;

            lock (_gate)
            {
                TagGroup existing = _document.Groups.FirstOrDefault(
                    g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                    return existing;

                var group = new TagGroup { Id = NewId(), Name = name };
                _document.Groups.Add(group);
                SaveLocked();
                return group;
            }
        }

        public TagDefinition AddTag(string groupId, string name)
        {
            name = CleanName(name);
            if (name == null)
                return null;

            lock (_gate)
            {
                TagGroup group = _document.Groups.FirstOrDefault(g => g.Id == groupId);
                if (group == null)
                    return null;

                TagDefinition existing = group.Tags.FirstOrDefault(
                    t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                    return existing;

                var tag = new TagDefinition { Id = NewId(), Name = name };
                group.Tags.Add(tag);
                SaveLocked();
                return tag;
            }
        }

        public bool RenameGroup(string groupId, string name)
        {
            name = CleanName(name);
            if (name == null)
                return false;

            lock (_gate)
            {
                TagGroup group = _document.Groups.FirstOrDefault(g => g.Id == groupId);
                if (group == null)
                    return false;

                if (_document.Groups.Any(g => g.Id != groupId &&
                        string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
                    return false;

                group.Name = name;
                SaveLocked();
                return true;
            }
        }

        public bool RenameTag(string tagId, string name)
        {
            name = CleanName(name);
            if (name == null)
                return false;

            lock (_gate)
            {
                foreach (TagGroup group in _document.Groups)
                {
                    TagDefinition tag = group.Tags.FirstOrDefault(t => t.Id == tagId);
                    if (tag == null)
                        continue;

                    if (group.Tags.Any(t => t.Id != tagId &&
                            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                        return false;

                    tag.Name = name;
                    SaveLocked();
                    return true;
                }
                return false;
            }
        }

        public void DeleteGroup(string groupId)
        {
            lock (_gate)
            {
                TagGroup group = _document.Groups.FirstOrDefault(g => g.Id == groupId);
                if (group == null)
                    return;

                var removed = new HashSet<string>(
                    group.Tags.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                _document.Groups.Remove(group);
                RemoveAssignmentsLocked(removed);
                SaveLocked();
            }
        }

        public void DeleteTag(string tagId)
        {
            lock (_gate)
            {
                foreach (TagGroup group in _document.Groups)
                {
                    TagDefinition tag = group.Tags.FirstOrDefault(t => t.Id == tagId);
                    if (tag == null)
                        continue;

                    group.Tags.Remove(tag);
                    RemoveAssignmentsLocked(new HashSet<string>(
                        new[] { tagId }, StringComparer.OrdinalIgnoreCase));
                    SaveLocked();
                    return;
                }
            }
        }

        // ------------------------------------------------------------------ storage

        /// <summary>
        /// The catalog lives in Roaming when this process is allowed to write there and
        /// in LocalLow otherwise. Explorer's preview host normally runs at low integrity,
        /// where %APPDATA% is off limits but LocalLow is not; picking the folder up front
        /// keeps tag changes from failing with an access-denied dialog.
        /// </summary>
        private static string ResolveDefaultPath()
        {
            string roaming = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "VideoPreviewHandler", "tags.json");

            string local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);

            var candidates = new List<string> { roaming };
            if (!string.IsNullOrEmpty(local))
            {
                string appData = Path.GetDirectoryName(local.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrEmpty(appData))
                    candidates.Add(Path.Combine(
                        appData, "LocalLow", "VideoPreviewHandler", "tags.json"));
            }

            foreach (string candidate in candidates)
            {
                string folder = Path.GetDirectoryName(candidate);
                if (!CanWrite(folder))
                    continue;

                _lowIntegrityFolder = candidate != roaming;

                // Whichever root was used before, carry its catalog over so the tag
                // list survives a change in where the host is allowed to write.
                foreach (string other in candidates)
                {
                    if (other == candidate || File.Exists(candidate) || !File.Exists(other))
                        continue;
                    try { File.Copy(other, candidate, false); } catch { }
                }

                return candidate;
            }

            _lowIntegrityFolder = true;
            return Path.Combine(Path.GetTempPath(), "VideoPreviewHandler", "tags.json");
        }

        private static bool CanWrite(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return false;

            string probe = null;
            try
            {
                Directory.CreateDirectory(folder);
                probe = Path.Combine(folder, "write-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (File.Create(probe)) { }
                File.Delete(probe);
                return true;
            }
            catch
            {
                if (probe != null)
                {
                    try { File.Delete(probe); } catch { }
                }
                return false;
            }
        }

        private static TagDocument LoadDocument(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new TagDocument();

            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(TagDocument));
                    var document = serializer.ReadObject(stream) as TagDocument;
                    return Normalize(document);
                }
            }
            catch
            {
                try { File.Copy(path, path + ".corrupt", true); } catch { }
                return new TagDocument();
            }
        }

        private static TagDocument Normalize(TagDocument document)
        {
            if (document == null)
                return new TagDocument();

            if (document.Groups == null)
                document.Groups = new List<TagGroup>();

            if (document.Assignments == null)
                document.Assignments = new Dictionary<string, List<string>>();
            else
                document.Assignments = new Dictionary<string, List<string>>(
                    document.Assignments, StringComparer.OrdinalIgnoreCase);

            if (document.Synced == null)
                document.Synced = new Dictionary<string, List<string>>();
            else
                document.Synced = new Dictionary<string, List<string>>(
                    document.Synced, StringComparer.OrdinalIgnoreCase);

            foreach (TagGroup group in document.Groups)
            {
                if (string.IsNullOrEmpty(group.Id))
                    group.Id = NewId();
                if (group.Name == null)
                    group.Name = "Tags";
                if (group.Tags == null)
                    group.Tags = new List<TagDefinition>();

                foreach (TagDefinition tag in group.Tags)
                {
                    if (string.IsNullOrEmpty(tag.Id))
                        tag.Id = NewId();
                    if (tag.Name == null)
                        tag.Name = "Tag";
                }
            }

            return document;
        }

        private bool SaveLocked()
        {
            string temp = _path + ".tmp";
            try
            {
                string folder = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                using (var stream = File.Create(temp))
                {
                    var serializer = new DataContractJsonSerializer(typeof(TagDocument));
                    serializer.WriteObject(stream, _document);
                }

                if (File.Exists(_path))
                    File.Replace(temp, _path, null);
                else
                    File.Move(temp, _path);

                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex is UnauthorizedAccessException
                    ? ex.Message + Environment.NewLine +
                      "Windows is hosting the preview at low integrity; rerun the " +
                      "Video Hover Preview setup so it can register the handler correctly."
                    : ex.Message;

                // File.Replace can fail on some redirected profiles; a copy still
                // persists the data, so try that before giving up.
                try
                {
                    File.Copy(temp, _path, true);
                    File.Delete(temp);
                    LastError = null;
                    return true;
                }
                catch
                {
                    try { File.Delete(temp); } catch { }
                    return false;
                }
            }
        }

        private void RemoveAssignmentsLocked(HashSet<string> tagIds)
        {
            if (tagIds.Count == 0)
                return;

            var empty = new List<string>();
            foreach (KeyValuePair<string, List<string>> pair in _document.Assignments)
            {
                pair.Value.RemoveAll(id => tagIds.Contains(id));
                if (pair.Value.Count == 0)
                    empty.Add(pair.Key);
            }

            foreach (string key in empty)
                _document.Assignments.Remove(key);
        }

        private TagDefinition FindTagLocked(string tagId)
        {
            if (string.IsNullOrEmpty(tagId))
                return null;

            foreach (TagGroup group in _document.Groups)
            {
                TagDefinition tag = group.Tags.FirstOrDefault(t => t.Id == tagId);
                if (tag != null)
                    return tag;
            }
            return null;
        }

        private TagDefinition FindTagByNameLocked(string name)
        {
            foreach (TagGroup group in _document.Groups)
            {
                TagDefinition tag = group.Tags.FirstOrDefault(
                    t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (tag != null)
                    return tag;
            }
            return null;
        }

        /// <summary>Adds a tag to a group (creating the group), without saving.</summary>
        private TagDefinition AddTagLocked(string groupName, string name)
        {
            TagGroup group = _document.Groups.FirstOrDefault(
                g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));

            if (group == null)
            {
                group = new TagGroup { Id = NewId(), Name = groupName };
                _document.Groups.Add(group);
            }

            TagDefinition existing = group.Tags.FirstOrDefault(
                t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                return existing;

            var tag = new TagDefinition { Id = NewId(), Name = name };
            group.Tags.Add(tag);
            return tag;
        }

        private static string KeyFor(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); }
            catch { full = path; }

            string root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) &&
                !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return full.ToLowerInvariant();
        }

        private static string CleanName(string name)
        {
            if (name == null)
                return null;

            name = name.Trim();
            if (name.Length == 0)
                return null;

            return name.Length <= MaxNameLength ? name : name.Substring(0, MaxNameLength);
        }

        private static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
