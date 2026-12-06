using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixNote.Core.Infrastructure;

namespace ThixNote.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS) with MatDesktop's tray (TRAY-01): "ThixNote &lt;version&gt;", the
/// state, "ThixNote öffnen" (on Windows also the left click), "Einstellungen …" and "Beenden" (saves the notes, like closing the window
/// without the tray). It is there only with "Anwendung ins Tray minimieren" on (<see cref="TrayBehavior.ApplyTrayIcon"/>).
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly MatTray _tray;

    public TrayIcon(Application app, Action open, Action settings, Action quit)
    {
        Menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, quit) { Open = open, Settings = settings };
        _tray = new MatTray(app, Menu, Mark());
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu { get; }

    /// <summary>
    /// The mark the icon is drawn from: the logo on Windows; on macOS a template image (opaque on transparent, the menu bar colours it) –
    /// the note of the sprite ("file-text").
    /// </summary>
    public static Bitmap Mark(bool? template = null)
    {
        if (!(template ?? OperatingSystem.IsMacOS()))
        {
            return new Bitmap(AssetLoader.Open(new Uri("avares://ThixNote/Assets/logo.png")));
        }

        // a template image is read by its opacity only: any opaque colour of the tokens will do
        const int size = MatTrayIcons.Size;
        var glyph = new MatIcon { Icon = "file-text", Size = size, Foreground = new SolidColorBrush(MatTheme.ToColor(MatTokens.Light.Text)) };
        glyph.Measure(new Size(size, size));
        glyph.Arrange(new Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        bitmap.Render(glyph);
        return bitmap;
    }

    public void Dispose() => _tray.Dispose();
}
