// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;

namespace NCode.Identity.Site;

/// <summary>
/// The site's samples compile against the packages' public API alone: this project references every package under src/,
/// and none of them grants it InternalsVisibleTo.
/// </summary>
// ADR-1550: the documentation site's samples are regions of a site test project that compiles them against the
// packages' public API.
public class SitePackagesTests
{
    private const string ThisAssemblyName = "NCode.Identity.Site.Tests";

    private static string[] GetPackageNames()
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

    #region Packages Tests

    [Fact]
    public void Packages_WhenLoaded_GrantThisProjectNoInternals()
    {
        var names = GetPackageNames();
        Assert.NotEmpty(names);

        foreach (var name in names)
        {
            var assemblyName = new AssemblyName(name);
            var assembly = Assembly.Load(assemblyName);
            var grants = assembly
                .GetCustomAttributes<InternalsVisibleToAttribute>()
                .Select(x => x.AssemblyName.Split(',')[0].Trim());
            Assert.DoesNotContain(ThisAssemblyName, grants);
        }
    }

    #endregion
}
