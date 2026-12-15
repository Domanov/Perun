using System;
using System.IO;
using Perun.Client;

namespace Perun.Tests;

public class SavedFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "perun-savedfile-" + Guid.NewGuid().ToString("N"));

    public SavedFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void WritesANewFileAndLeavesNoTemp()
    {
        string path = Path.Combine(_dir, "list.json");
        SavedFile.Write(path, "[1]");

        Assert.Equal("[1]", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void ReplacesAnExistingFile()
    {
        string path = Path.Combine(_dir, "list.json");
        File.WriteAllText(path, "[1]");
        SavedFile.Write(path, "[2]");

        Assert.Equal("[2]", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_dir));
    }
}
