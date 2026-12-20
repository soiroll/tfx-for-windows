using System.IO;

namespace Tfx;

internal static class FileTransferSelection
{
    public static string[] FilterSources(string[] paths, string destination, bool move, Func<string, string, bool> samePath) =>
        paths.Where(path => !(move && samePath(Path.GetDirectoryName(path) ?? "", destination))).ToArray();

    public static bool IsSameFolderCopy(string[] sources, string destination, bool move, Func<string, string, bool> samePath) =>
        !move && sources.All(path => samePath(Path.GetDirectoryName(path) ?? "", destination));
}
