using Xunit;

namespace Tfx.Tests;

public class AssociatedFileIconPolicyTests
{
    [Theory]
    [InlineData("report.doc", ".doc")]
    [InlineData("report.DOCX", ".docx")]
    [InlineData("report.docm", ".docm")]
    [InlineData("report.dotm", ".dotm")]
    [InlineData("report.odt", ".odt")]
    [InlineData("budget.xls", ".xls")]
    [InlineData("budget.XLSX", ".xlsx")]
    [InlineData("budget.xlsm", ".xlsm")]
    [InlineData("budget.xlsb", ".xlsb")]
    [InlineData("budget.ods", ".ods")]
    [InlineData("slides.ppt", ".ppt")]
    [InlineData("slides.PPTX", ".pptx")]
    [InlineData("slides.pptm", ".pptm")]
    [InlineData("slides.ppsx", ".ppsx")]
    [InlineData("slides.odp", ".odp")]
    [InlineData("document.PDF", ".pdf")]
    [InlineData("readme.md", ".md")]
    [InlineData("readme.MD", ".md")]
    [InlineData("drawing.odg", ".odg")]
    [InlineData("unknown.custom", ".custom")]
    [InlineData("folder.with.dot/report.PDF", ".pdf")]
    [InlineData(@"folder.with.dot\report.PDF", ".pdf")]
    public void OfficePdfAndOtherTypesUseAnExtensionHint(string name, string extension)
    {
        Assert.Equal(extension, AssociatedFileIconPolicy.GetExtension(name));
    }

    [Fact]
    public void ExistingMonochromeGlyphCategoriesKeepTheirGlyphs()
    {
        string[] extensions =
        [
            "txt", "markdown", "log", "rtf", "csv", "tsv", "ini", "cfg",
            "conf", "toml", "yaml", "yml", "json", "xml",
            "cs", "js", "mjs", "ts", "jsx", "tsx", "py", "java", "c", "cc",
            "cpp", "h", "hpp", "go", "rs", "rb", "php", "lua", "sh", "ps1",
            "psm1", "bat", "cmd", "html", "htm", "css", "scss", "sql", "vb",
            "png", "jpg", "jpeg", "gif", "bmp", "webp", "svg", "ico", "tif",
            "tiff", "heic", "heif", "mp3", "wav", "flac", "aac", "ogg", "oga",
            "m4a", "wma", "mid", "midi", "mp4", "mkv", "mov", "avi", "wmv",
            "webm", "flv", "m4v", "mpg", "mpeg", "zip", "7z", "rar", "gz",
            "tar", "tgz", "bz2", "xz"
        ];

        foreach (var extension in extensions)
        {
            Assert.Null(AssociatedFileIconPolicy.GetExtension("file." + extension));
            Assert.Null(AssociatedFileIconPolicy.GetExtension("file." + extension.ToUpperInvariant()));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("README")]
    [InlineData("README.")]
    [InlineData("folder.with.dot/README")]
    [InlineData(@"folder.with.dot\README")]
    [InlineData("file.pdf:stream")]
    [InlineData("file.unknown?")]
    [InlineData("file.unknown ")]
    [InlineData("file.unknown\0")]
    public void ExtensionlessAndInvalidHintsKeepTheirGlyphs(string name)
    {
        Assert.Null(AssociatedFileIconPolicy.GetExtension(name));
    }
}
