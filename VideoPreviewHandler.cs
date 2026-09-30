using System.Runtime.InteropServices;
using SharpShell.Attributes;
using SharpShell.SharpPreviewHandler;

namespace VideoPreviewHandler
{
    /// <summary>
    /// This is the class Explorer actually instantiates via COM when a registered file
    /// is selected and the Preview Pane is open. SharpShell handles all the low-level
    /// IPreviewHandler / IInitializeWithFile / IObjectWithSite COM plumbing; we only need
    /// to override DoPreview() and hand back the control to show.
    ///
    /// Registered extensions cover: common video containers, animated GIF (played, not
    /// shown as a static frame), and common still-image formats (shown as a picture).
    /// NOTE: registering common image extensions here means this handler REPLACES
    /// Windows' built-in Photo preview handler for those types - you trade its richer
    /// image viewer (EXIF rotation, HEIC, zoom/pan) for a unified custom panel that shows
    /// the same file details underneath. Remove the image extensions from the list below
    /// if you'd rather keep the native photo preview and only want this for video/GIF.
    ///
    /// IMPORTANT: generate a fresh GUID for real use ([guid]::NewGuid() in PowerShell).
    /// </summary>
    [ComVisible(true)]
    [COMServerAssociation(AssociationType.ClassOfExtension,
        // Video containers
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".flv",
        ".mpg", ".mpeg", ".mpe", ".m2v", ".3gp", ".3g2", ".ts", ".mts", ".m2ts",
        ".vob", ".ogv", ".rm", ".rmvb", ".divx", ".f4v",
        // Animated
        ".gif",
        // Still images (shown as a picture instead of played)
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff", ".tif", ".ico")]
    [DisplayName("Video Hover Preview")]
    [Guid("2C6E9E0C-6B0B-4D3C-9C7A-2C7D7B0B4D8F")]
    [PreviewHandler(DisableLowILProcessIsolation = false)]
    public class VideoPreviewHandler : SharpPreviewHandler
    {
        protected override PreviewHandlerControl DoPreview()
        {
            var control = new VideoPreviewHandlerControl();

            if (!string.IsNullOrEmpty(SelectedFilePath))
                control.DoPreview(SelectedFilePath);

            return control;
        }
    }
}
