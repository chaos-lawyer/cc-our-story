// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

/// <summary>仅加载已知的完整字库，容器可从数据目录提供私有字体。</summary>
public sealed class PrivateFonts {
    private static readonly string[] Names = [
        "heart", "han4e00", "han5600", "han5e00", "han6600", "han6e00", "han7600",
        "han7e00", "han8600", "han8e00", "han9600", "other"
    ];
    private readonly string _directory;
    private readonly bool _useFiles;

    public PrivateFonts(string dataDirectory) {
        _directory = Path.Combine(dataDirectory, "fonts");
        _useFiles = Names.All(name => FindFile(name) != null);
        Enabled = _useFiles || Names.All(name =>
            typeof(PrivateFonts).Assembly.GetManifestResourceInfo(ResourceName(name)) != null);
    }

    public bool Enabled { get; }

    public Stream? Open(string name) {
        if (!Enabled || !Names.Contains(name, StringComparer.Ordinal)) return null;
        if (!_useFiles) return typeof(PrivateFonts).Assembly.GetManifestResourceStream(ResourceName(name));
        try {
            return FindFile(name)?.OpenRead();
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private FileInfo? FindFile(string name) {
        var directory = new DirectoryInfo(_directory);
        if (!directory.Exists || directory.LinkTarget != null) return null;
        var file = new FileInfo(Path.Combine(_directory, name + ".woff2"));
        return file.Exists && file.LinkTarget == null ? file : null;
    }

    private static string ResourceName(string name) => $"OurStory.Web.Fonts.{name}.woff2";
}
