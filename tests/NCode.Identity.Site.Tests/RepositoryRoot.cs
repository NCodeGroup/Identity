// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site;

/// <summary>
/// Finds the repository's root folder, which holds <c>NCode.Identity.slnx</c>, from the test's output folder, so a test
/// reads the committed files of the source tree, never copies in its output folder.
/// </summary>
public static class RepositoryRoot
{
    /// <summary>
    /// The name of the solution file that marks the repository's root folder.
    /// </summary>
    public const string SolutionFileName = "NCode.Identity.slnx";

    /// <summary>
    /// Returns the full path of the nearest folder above <paramref name="start"/>, or <paramref name="start"/> itself,
    /// that holds the solution file.
    /// </summary>
    /// <param name="start">The folder the search starts from.</param>
    /// <returns>The repository's root folder.</returns>
    /// <exception cref="InvalidOperationException">No folder on the way up holds the solution file.</exception>
    public static string Find(string start)
    {
        for (
            var folder = new DirectoryInfo(start);
            folder is not null;
            folder = folder.Parent
        )
        {
            var solution = Path.Combine(folder.FullName, SolutionFileName);
            if (File.Exists(solution))
                return folder.FullName;
        }

        throw new InvalidOperationException(
            $"No folder above {start} holds {SolutionFileName}."
        );
    }

    /// <summary>
    /// Returns the repository's root folder, found from the test's output folder.
    /// </summary>
    /// <returns>The repository's root folder.</returns>
    public static string Find() => Find(AppContext.BaseDirectory);
}
