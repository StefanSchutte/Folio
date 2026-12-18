using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Engine;

public sealed record RecalcPlan(IReadOnlyList<CellAddress> OrderedCells, IReadOnlySet<CellAddress> CyclicCells);

/// <summary>
/// Directed dependency graph for spreadsheet cells.
/// Uses Kahn's algorithm topological sort on the affected subgraph to recalculate
/// only impacted cells in exact dependency order while isolating circular references.
/// </summary>
public sealed class DependencyGraph
{
    // cell -> cells that `cell` depends on
    private readonly Dictionary<CellAddress, HashSet<CellAddress>> _precedents = new();
    // cell -> cells that depend on `cell`
    private readonly Dictionary<CellAddress, HashSet<CellAddress>> _dependents = new();

    public void SetPrecedents(CellAddress cell, IEnumerable<CellAddress> newPrecedents)
    {
        if (_precedents.TryGetValue(cell, out var oldSet))
        {
            foreach (var oldPrec in oldSet)
            {
                if (_dependents.TryGetValue(oldPrec, out var deps))
                {
                    deps.Remove(cell);
                    if (deps.Count == 0)
                        _dependents.Remove(oldPrec);
                }
            }
            _precedents.Remove(cell);
        }

        var nextSet = new HashSet<CellAddress>(newPrecedents);
        if (nextSet.Count == 0)
            return;

        _precedents[cell] = nextSet;
        foreach (var prec in nextSet)
        {
            if (!_dependents.TryGetValue(prec, out var deps))
            {
                deps = [];
                _dependents[prec] = deps;
            }
            deps.Add(cell);
        }
    }

    public IReadOnlyCollection<CellAddress> GetPrecedents(CellAddress cell)
        => _precedents.TryGetValue(cell, out var set) ? set : Array.Empty<CellAddress>();

    public IReadOnlyCollection<CellAddress> GetDependents(CellAddress cell)
        => _dependents.TryGetValue(cell, out var set) ? set : Array.Empty<CellAddress>();

    public void Clear()
    {
        _precedents.Clear();
        _dependents.Clear();
    }

    public RecalcPlan BuildRecalcPlan(IEnumerable<CellAddress> roots)
    {
        // 1. Collect all transitively reachable dependents (the dirty subgraph).
        var affected = new HashSet<CellAddress>();
        var queue = new Queue<CellAddress>();
        foreach (var root in roots)
        {
            if (affected.Add(root))
                queue.Enqueue(root);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (_dependents.TryGetValue(current, out var deps))
            {
                foreach (var dep in deps)
                {
                    if (affected.Add(dep))
                        queue.Enqueue(dep);
                }
            }
        }

        // 2. Compute in-degrees strictly within `affected`.
        var inDegree = new Dictionary<CellAddress, int>(affected.Count);
        foreach (var node in affected)
        {
            var deg = 0;
            if (_precedents.TryGetValue(node, out var precs))
            {
                foreach (var p in precs)
                {
                    if (affected.Contains(p))
                        deg++;
                }
            }
            inDegree[node] = deg;
        }

        // 3. Kahn's topological sort.
        var ready = new Queue<CellAddress>();
        foreach (var (node, deg) in inDegree)
        {
            if (deg == 0)
                ready.Enqueue(node);
        }

        var ordered = new List<CellAddress>(affected.Count);
        while (ready.Count > 0)
        {
            var node = ready.Dequeue();
            ordered.Add(node);

            if (_dependents.TryGetValue(node, out var deps))
            {
                foreach (var dep in deps)
                {
                    if (!affected.Contains(dep)) continue;
                    var next = inDegree[dep] - 1;
                    inDegree[dep] = next;
                    if (next == 0)
                        ready.Enqueue(dep);
                }
            }
        }

        // 4. Any node still with in-degree > 0 belongs to (or is downstream of) a cycle.
        var cyclic = new HashSet<CellAddress>();
        if (ordered.Count < affected.Count)
        {
            foreach (var (node, deg) in inDegree)
            {
                if (deg > 0)
                    cyclic.Add(node);
            }
        }

        return new RecalcPlan(ordered, cyclic);
    }
}
