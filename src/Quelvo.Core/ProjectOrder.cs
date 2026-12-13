namespace Quelvo.Core;

/// <summary>
/// Orders projects so each comes after the projects it references (leaf libraries first), ADR 0073.
/// Deterministic: among projects that are ready, the one earlier in the input goes first. References to projects
/// that are not in the input (outside the scanned root, or unresolved) are ignored. A reference cycle is broken by
/// taking its earliest project in input order, once everything the cycle references outside itself is placed;
/// <see cref="Cycles"/> reports each cycle.
/// </summary>
public static class ProjectOrder
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<ProjectInfo> Sort(IReadOnlyList<ProjectInfo> projects)
    {
        var references = InScopeReferences(projects);
        var reach = Reach(references);
        var placed = new bool[projects.Count];
        var order = new List<ProjectInfo>(projects.Count);

        while (order.Count < projects.Count)
        {
            // Ready: everything it reaches, directly or through others, is placed or is in its own cycle. Without cycles
            // that is plain dependency order; a cycle starts with its earliest project once all it depends on is placed.
            var next = Enumerable.Range(0, projects.Count).First(i => !placed[i]
                && Enumerable.Range(0, projects.Count).All(j => !reach[i, j] || placed[j] || reach[j, i]));

            placed[next] = true;
            order.Add(projects[next]);
        }

        return order;
    }

    /// <summary>
    /// Each group of projects that reference each other in a cycle (a project that references itself included),
    /// members in input order, groups ordered by their first member.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<ProjectInfo>> Cycles(IReadOnlyList<ProjectInfo> projects)
    {
        var reach = Reach(InScopeReferences(projects));
        var seen = new bool[projects.Count];
        var cycles = new List<IReadOnlyList<ProjectInfo>>();
        for (var i = 0; i < projects.Count; i++)
        {
            if (seen[i] || !reach[i, i])
            {
                continue;
            }

            var group = Enumerable.Range(i, projects.Count - i).Where(j => j == i || (reach[i, j] && reach[j, i])).ToList();
            foreach (var j in group)
            {
                seen[j] = true;
            }

            cycles.Add([.. group.Select(j => projects[j])]);
        }

        return cycles;
    }

    /// <summary>reach[i, j] is true when project i references project j, directly or through others.</summary>
    private static bool[,] Reach(List<int>[] references)
    {
        var reach = new bool[references.Length, references.Length];
        for (var i = 0; i < references.Length; i++)
        {
            var stack = new Stack<int>(references[i]);
            while (stack.TryPop(out var j))
            {
                if (!reach[i, j])
                {
                    reach[i, j] = true;
                    foreach (var k in references[j])
                    {
                        stack.Push(k);
                    }
                }
            }
        }

        return reach;
    }

    private static List<int>[] InScopeReferences(IReadOnlyList<ProjectInfo> projects)
    {
        var index = new Dictionary<string, int>(PathComparer);
        for (var i = 0; i < projects.Count; i++)
        {
            index.TryAdd(projects[i].Path, i);
        }

        return [.. projects.Select(p => p.ProjectReferences
            .Select(r => index.TryGetValue(r, out var j) ? j : -1)
            .Where(j => j >= 0)
            .Distinct()
            .ToList())];
    }
}
