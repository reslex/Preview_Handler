using System.Runtime.InteropServices;
using SharpShell.Attributes;
using SharpShell.Interop;
using SharpShell.SharpPreviewHandler;

namespace VideoPreviewHandler
{
    /// <summary>
    /// This is the class Explorer instantiates via COM when a file is selected and the
    /// Preview Pane is open. SharpShell handles the low-level IPreviewHandler /
    /// IInitializeWithFile / IObjectWithSite plumbing; DoPreview() only has to return
    /// the control to display.
    ///
    /// Associations registered:
    ///  - AllFiles ("*")  -> the handler is used for every file type that does not have
    ///    a more specific preview handler of its own.
    ///  - Directory       -> selecting a folder lists the files and folders inside it.
    ///  - An explicit list -> media, images, GIF and text/code extensions, so our panel
    ///    (media + editable text + details) wins over the built-in handlers for them.
    ///  - Archive list    -> zip/rar/7z/tar/... show their contents instead of a thumbnail.
    ///
    /// IInitializeWithItem is implemented in addition to SharpShell's IInitializeWithFile
    /// so Explorer can hand over folders (which the file-based initialization may not).
    ///
    /// Low-integrity process isolation is disabled because the text editor writes files:
    /// the default low-integrity preview host cannot save into the user's folders.
    /// </summary>
    [ComVisible(true)]
    [COMServerAssociation(AssociationType.AllFiles)]
    [COMServerAssociation(AssociationType.Directory)]
    [COMServerAssociation(AssociationType.ClassOfExtension,
        // Video containers
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".f4v",
        ".mpg", ".mpeg", ".mpe", ".m2v", ".3gp", ".3g2", ".ts", ".mts", ".m2ts",
        ".vob", ".ogv", ".rm", ".rmvb", ".divx", ".asf", ".mxf",
        // Audio
        ".mp3", ".m4a", ".m4b", ".aac", ".ac3", ".flac", ".wav", ".wma", ".ogg",
        ".oga", ".opus", ".aiff", ".aif", ".ape", ".wv", ".mka", ".amr", ".dts",
        // Images, including animated GIF
        ".gif", ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".ico", ".webp",
        // Text and code
        ".txt", ".log", ".md", ".markdown", ".json", ".xml", ".yml", ".yaml", ".ini",
        ".cfg", ".conf", ".csv", ".cs", ".vb", ".js", ".jsx", ".ts", ".tsx", ".css",
        ".html", ".htm", ".ps1", ".bat", ".cmd", ".sh", ".py", ".java", ".c", ".h",
        ".cpp", ".hpp", ".sql", ".srt", ".vtt")]
    [COMServerAssociation(AssociationType.ClassOfExtension,
        // Archives (their contents are listed instead of showing a thumbnail)
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2",
        ".xz", ".txz", ".lz", ".lzma", ".z", ".zst", ".tzst",
        ".jar", ".apk", ".aar", ".cbz", ".cbr", ".cb7", ".nupkg", ".whl", ".ipa",
        ".crx", ".xpi", ".vsix")]
    [DisplayName("Video Hover Preview")]
    [Guid("2C6E9E0C-6B0B-4D3C-9C7A-2C7D7B0B4D8F")]
    [PreviewHandler(DisableLowILProcessIsolation = true)]
    public class VideoPreviewHandler : SharpPreviewHandler, IInitializeWithItem
    {
        private string _selectedItemPath;

        int IInitializeWithItem.Initialize(IShellItem shellItem, STGM mode)
        {
            _selectedItemPath = null;

            if (shellItem == null)
                return unchecked((int)0x80070057);

            string path;
            int result = shellItem.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out path);
            if (result < 0 || string.IsNullOrEmpty(path))
                return result < 0 ? result : unchecked((int)0x80004005);

            _selectedItemPath = path;
            return 0;
        }

        protected override PreviewHandlerControl DoPreview()
        {
            // Keep our own theme colors instead of letting the host override them.
            AutomaticallyApplyVisuals = false;

            return new VideoPreviewHandlerControl(_selectedItemPath ?? SelectedFilePath);
        }
    }
}
