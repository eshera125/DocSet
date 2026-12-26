using System.Diagnostics;
using System.IO;
using DocSet.Infrastructure.Library;

namespace DocSet.Desktop.Tests;

public sealed class WindowsFileStorageTests
{
    [Theory]
    [InlineData("Junction")]
    [InlineData("HardLink")]
    public void ResolveAndImportRejectFileLinks(string type)
    {
        // Оба конца ссылки в отдельной временной папке. Junction и hard link работают без Developer Mode.
        string root = Directory.CreateTempSubdirectory("docset-links-").FullName;
        try
        {
            var files = new FileSystemDocumentFiles();
            string store = Directory.CreateDirectory(Path.Combine(root, "object")).FullName;
            string external = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string input = Path.Combine(external, "sample.pdf");
            File.WriteAllText(input, "original");
            string hash = files.Hash(input);
            string relative = Path.Combine("files", hash, "sample.pdf");
            string target = type == "Junction" ? external : input;
            string link = type == "Junction" ? Path.Combine(store, "files") : Path.Combine(store, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.Environment["DOCSET_TEST_LINK"] = link;
            start.Environment["DOCSET_TEST_TARGET"] = target;
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                         $"New-Item -ItemType {type} -Path $env:DOCSET_TEST_LINK -Target $env:DOCSET_TEST_TARGET -ErrorAction Stop | Out-Null" })
                start.ArgumentList.Add(arg);
            using var create = Process.Start(start)!;
            create.WaitForExit();
            Assert.Equal(0, create.ExitCode);
            Assert.Null(files.Resolve(store, relative));
            Assert.Throws<InvalidOperationException>(() => files.Import(input, store));
            string linkedSource = type == "Junction" ? Path.Combine(link, "sample.pdf") : link;
            string safeStore = Directory.CreateDirectory(Path.Combine(root, "safe-object")).FullName;
            Assert.Throws<InvalidOperationException>(() => files.HashImportSource(linkedSource));
            Assert.Throws<InvalidOperationException>(() => files.Import(linkedSource, safeStore));
            Assert.Empty(Directory.GetFileSystemEntries(safeStore));
            Assert.Equal("original", File.ReadAllText(input));
            Assert.Single(Directory.GetFileSystemEntries(external));
        }
        finally
        {
            string junction = Path.Combine(root, "object", "files");
            if (type == "Junction" && new DirectoryInfo(junction).LinkTarget is not null)
                Directory.Delete(junction);
            Directory.Delete(root, recursive: true);
        }
    }
}
