using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ETab.Managers;

internal sealed record TabGroup(string Name, string[] Folders)
{
    public override string ToString() => Name;
}

internal static class TabGroupStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "E-Tab", "tab-groups.json");

    internal static List<TabGroup> Load(string? path = null)
    {
        path ??= FilePath;
        return File.Exists(path)
            ? JsonSerializer.Deserialize<List<TabGroup>>(File.ReadAllText(path))
              ?? throw new InvalidDataException("The tab group file is empty.")
            : [];
    }

    internal static void Save(IReadOnlyList<TabGroup> groups, string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(groups));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
