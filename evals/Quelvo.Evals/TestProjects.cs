using System.Text.RegularExpressions;

namespace Quelvo.Evals;

/// <summary>Which project files are test projects (ADR 0147): used to tell "no tests" from "tests that could not run".</summary>
public static partial class TestProjects
{
    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(?:NUnit|xunit|xunit\.v3|MSTest|MSTest\.TestFramework|Microsoft\.NET\.Test\.Sdk)""|<IsTestProject>\s*true", RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    /// <summary>A project that references a test framework or the test SDK, or says it is a test project.</summary>
    public static bool IsTestProject(string projectText) => Marker().IsMatch(projectText);
}
