// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Validates the registered claim shapers as a set and orders them by the relations they declare, ties broken by
/// registration order, so the same registrations give the same order every time.
/// </summary>
// See ADR-1570.
internal sealed class DefaultClaimShaperCatalog : IClaimShaperCatalog
{
    /// <summary>
    /// Gets the registrations that run at each stage, by stage, in run order.
    /// </summary>
    private Dictionary<string, IReadOnlyList<ClaimShaperRegistration>> Orders { get; }

    /// <inheritdoc />
    public IReadOnlyList<ClaimShaperRegistration> Registrations { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultClaimShaperCatalog"/> class.
    /// </summary>
    /// <param name="registrations">The registered claim shapers, in registration order.</param>
    /// <exception cref="InvalidOperationException">A shaper has no name, two shapers have the same name, a relation
    /// names a shaper that isn't registered, or the relations form a cycle.</exception>
    public DefaultClaimShaperCatalog(IEnumerable<ClaimShaperRegistration> registrations)
    {
        var registered = registrations.ToList();

        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < registered.Count; index++)
        {
            var name = registered[index]?.Name;
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("A claim shaper is registered without a name.");

            if (!indexByName.TryAdd(name, index))
                throw new InvalidOperationException(
                    $"The claim shaper '{name}' is registered twice."
                );
        }

        // successors[i] holds the shapers that run after shaper i.
        var successors = new HashSet<int>[registered.Count];
        for (var index = 0; index < registered.Count; index++)
            successors[index] = [];

        for (var index = 0; index < registered.Count; index++)
        {
            var registration = registered[index];

            foreach (var other in registration.Before)
            {
                var next = Resolve(indexByName, registration.Name, "before", other);
                successors[index].Add(next);
            }

            foreach (var other in registration.After)
            {
                var previous = Resolve(indexByName, registration.Name, "after", other);
                successors[previous].Add(index);
            }
        }

        var order = Order(registered, successors);
        Registrations = order;

        Orders = new Dictionary<string, IReadOnlyList<ClaimShaperRegistration>>(
            StringComparer.Ordinal
        );
        foreach (
            var stage in order
                .SelectMany(registration => registration.Stages)
                .Distinct(StringComparer.Ordinal)
        )
        {
            Orders[stage] = order
                .Where(registration => registration.Stages.Contains(stage))
                .ToList();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ClaimShaperRegistration> GetOrder(string stage) =>
        Orders.TryGetValue(stage, out var order) ? order : [];

    /// <inheritdoc />
    public IReadOnlyList<ClaimShaperRegistration> GetApplying(
        string stage,
        IReadOnlyCollection<string>? selection
    )
    {
        var order = GetOrder(stage);
        if (selection is null)
            return order;

        var applying = new List<ClaimShaperRegistration>(order.Count);
        foreach (var registration in order)
        {
            if (registration.IsRequired || Contains(selection, registration.Name))
                applying.Add(registration);
        }

        return applying.Count == order.Count ? order : applying;
    }

    /// <summary>
    /// Determines whether a selection holds a shaper's name.
    /// </summary>
    /// <param name="selection">The shaper names a client selects.</param>
    /// <param name="name">The name of the registered shaper.</param>
    /// <returns><see langword="true"/> when the selection holds the name, compared ordinally.</returns>
    private static bool Contains(IReadOnlyCollection<string> selection, string name)
    {
        foreach (var selected in selection)
        {
            if (string.Equals(selected, name, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Finds the position of the shaper that a relation names, <c>before</c> or <c>after</c>, and refuses a name that
    /// no registration holds.
    /// </summary>
    /// <param name="indexByName">The registration index of each shaper, by name.</param>
    /// <param name="name">The name of the shaper that holds the relation.</param>
    /// <param name="relation">The relation, <c>before</c> or <c>after</c>.</param>
    /// <param name="other">The name of the shaper that the relation names.</param>
    /// <returns>The registration index of the named shaper.</returns>
    /// <exception cref="InvalidOperationException">The relation names a shaper that isn't registered.</exception>
    private static int Resolve(
        Dictionary<string, int> indexByName,
        string name,
        string relation,
        string other
    )
    {
        if (indexByName.TryGetValue(other, out var index))
            return index;

        throw new InvalidOperationException(
            $"The claim shaper '{name}' runs {relation} '{other}', which is not registered."
        );
    }

    /// <summary>
    /// Sorts the registrations into run order, so each shaper runs before its successors and the one registered first
    /// runs first where the relations leave a choice.
    /// </summary>
    /// <param name="registered">The registrations, in registration order.</param>
    /// <param name="successors">The positions of the shapers that run after each shaper, by position.</param>
    /// <returns>The registrations in run order.</returns>
    /// <exception cref="InvalidOperationException">The relations form a cycle.</exception>
    private static List<ClaimShaperRegistration> Order(
        List<ClaimShaperRegistration> registered,
        HashSet<int>[] successors
    )
    {
        var inDegree = new int[registered.Count];
        foreach (var next in successors.SelectMany(set => set))
            inDegree[next]++;

        // Kahn's algorithm, always taking the ready shaper registered first.
        var ready = new SortedSet<int>();
        for (var index = 0; index < registered.Count; index++)
        {
            if (inDegree[index] == 0)
                ready.Add(index);
        }

        var order = new List<ClaimShaperRegistration>(registered.Count);
        while (ready.Count > 0)
        {
            var index = ready.Min;
            ready.Remove(index);
            order.Add(registered[index]);

            foreach (var next in successors[index])
            {
                if (--inDegree[next] == 0)
                    ready.Add(next);
            }
        }

        if (order.Count == registered.Count)
            return order;

        var cycle = FindCycle(inDegree, successors);
        var names = cycle.Select(index => $"'{registered[index].Name}'");
        var list = string.Join(", ", names);
        throw new InvalidOperationException($"The claim shapers {list} form a cycle.");
    }

    /// <summary>
    /// Finds a cycle among the shapers that the sort left unordered.
    /// </summary>
    /// <param name="inDegree">The count of unordered predecessors of each shaper, by position.</param>
    /// <param name="successors">The positions of the shapers that run after each shaper, by position.</param>
    /// <returns>The positions of the shapers of one cycle, in run order, starting at the one registered
    /// first.</returns>
    // Every shaper left with an in-degree above zero has a predecessor that is also left, so walking predecessors from
    // the first one left reaches a shaper twice; the walk between the two visits, reversed, is a cycle in run order,
    // which is returned starting at the shaper registered first.
    private static List<int> FindCycle(int[] inDegree, HashSet<int>[] successors)
    {
        var path = new List<int>();
        var current = Array.FindIndex(inDegree, degree => degree > 0);
        while (!path.Contains(current))
        {
            path.Add(current);
            current = FindPredecessor(inDegree, successors, current);
        }

        var start = path.IndexOf(current);
        var cycle = path.Skip(start).Reverse().ToList();
        var lowest = cycle.Min();
        var first = cycle.IndexOf(lowest);
        return [.. cycle.Skip(first), .. cycle.Take(first)];
    }

    /// <summary>
    /// Finds a shaper that is left unordered and runs before a shaper.
    /// </summary>
    /// <param name="inDegree">The count of unordered predecessors of each shaper, by position.</param>
    /// <param name="successors">The positions of the shapers that run after each shaper, by position.</param>
    /// <param name="node">The position of the shaper whose predecessor is found.</param>
    /// <returns>The position of the predecessor.</returns>
    private static int FindPredecessor(int[] inDegree, HashSet<int>[] successors, int node)
    {
        for (var index = 0; index < successors.Length; index++)
        {
            if (inDegree[index] > 0 && successors[index].Contains(node))
                return index;
        }

        throw new InvalidOperationException("A shaper left in a cycle has no predecessor left.");
    }
}
