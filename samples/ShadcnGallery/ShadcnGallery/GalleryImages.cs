using System.Collections.Concurrent;
using System.IO;
using AwAUI.UI;

namespace ShadcnGallery;

internal static class GalleryImages
{
    static readonly ConcurrentDictionary<string, ImageSource> Sources = new();

    public static ImageSource Photo => Sources.GetOrAdd("beamer.jpg", Load);
    public static ImageSource Shadcn => Sources.GetOrAdd("shadcn.jpg", Load);
    public static ImageSource EvilRabbit => Sources.GetOrAdd("evilrabbit.png", Load);
    public static ImageSource MaxLeiter => Sources.GetOrAdd("maxleiter.png", Load);
    public static ImageSource Event => Sources.GetOrAdd("event.png", Load);
    public static ImageSource Binni => Sources.GetOrAdd("binni.jpg", Load);
    public static ImageSource Byrom => Sources.GetOrAdd("byrom.jpg", Load);
    public static ImageSource Malyavko => Sources.GetOrAdd("malyavko.jpg", Load);
    public static ImageSource Reverdo => Sources.GetOrAdd("reverdo.jpg", Load);
    public static ImageSource Oeser => Sources.GetOrAdd("oeser.jpg", Load);
    public static ImageSource Laithang => Sources.GetOrAdd("laithang.jpg", Load);
    public static ImageSource Workspace => Sources.GetOrAdd("workspace.jpg", Load);
    public static ImageSource Desk => Sources.GetOrAdd("desk.jpg", Load);
    public static ImageSource Office => Sources.GetOrAdd("office.jpg", Load);
    public static ImageSource Avatar02 => Sources.GetOrAdd("avatar02.png", Load);
    public static ImageSource Avatar10 => Sources.GetOrAdd("avatar10-rgba.png", Load);

    static ImageSource Load(string name)
    {
        string resource = "ShadcnGallery.Assets." + name;
        using var stream = OpenAsset(name, resource);
        // Decoding may happen after the element mounts, when this stream has already been disposed.
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return ImageSource.FromBytes(bytes, resource);
    }

#if DEBUG
    internal static void ClearCache() => Sources.Clear();
#endif

    static Stream OpenAsset(string name, string resource,
        [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        if (typeof(GalleryImages).Assembly.GetManifestResourceStream(resource) is { } stream) return stream;
#if DEBUG
        // New embedded resources cannot be added to an already loaded assembly by hot reload.
        if (AwAUI.UI.HotReload.HotReloadFeature.IsEnabled && Path.GetFileName(name) == name &&
            Path.GetDirectoryName(source) is { } directory)
            return File.OpenRead(Path.Combine(directory, "Assets", name));
#endif
        throw new FileNotFoundException(resource);
    }
}
