// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site;

/// <summary>
/// The packages under <c>src/</c>: each folder there that holds a project file of its own name.
/// </summary>
public static class SourcePackages
{
    /// <summary>
    /// Returns the name of each project folder under <c>src/</c>, in ordinal order.
    /// </summary>
    /// <returns>The packages' names, each the name of its project folder and its project file.</returns>
    public static string[] GetNames()
    {
        var root = RepositoryRoot.Find();
        var source = Path.Combine(root, "src");
        List<string> names = [];
        foreach (var folder in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(folder);
            var project = Path.Combine(folder, name + ".csproj");
            if (File.Exists(project))
                names.Add(name);
        }

        names.Sort(StringComparer.Ordinal);
        return [.. names];
    }
}
