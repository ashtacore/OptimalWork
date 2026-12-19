using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

internal static class FoodDietBudget
{
    internal static double ComputePermittedNutrition(
        IReadOnlyList<double> demand, IReadOnlyList<(double Nutrition, IReadOnlyList<int> Eaters)> meals)
    {
        int sink = meals.Count + demand.Count + 1;
        var edges = new List<Edge>[sink + 1];
        for (int i = 0; i < edges.Length; i++)
            edges[i] = new();

        for (int i = 0; i < meals.Count; i++)
        {
            var (nutrition, eaters) = meals[i];
            AddEdge(0, i + 1, nutrition);
            foreach (int eater in eaters)
                AddEdge(i + 1, meals.Count + 1 + eater, nutrition);
        }
        for (int i = 0; i < demand.Count; i++)
            AddEdge(meals.Count + 1 + i, sink, demand[i]);

        // Reverse edges let an eater give up a shared meal when another stack serves their diet.
        var path = new Edge?[edges.Length];
        var queue = new Queue<int>();
        double budget = 0;
        double totalDemand = demand.Sum();
        while (true)
        {
            Array.Clear(path);
            queue.Clear();
            queue.Enqueue(0);
            while (queue.TryDequeue(out int node) && path[sink] is null)
            {
                foreach (var edge in edges[node])
                {
                    if (edge.To == 0 || edge.Remaining <= 0 || path[edge.To] is not null)
                        continue;
                    path[edge.To] = edge;
                    queue.Enqueue(edge.To);
                }
            }
            if (path[sink] is null)
                return totalDemand - budget <= 1e-9 ? totalDemand : budget;

            double portion = double.PositiveInfinity;
            for (int node = sink; path[node] is { } edge; node = edge.Reverse.To)
                portion = Math.Min(portion, edge.Remaining);
            for (int node = sink; path[node] is { } edge; node = edge.Reverse.To)
            {
                edge.Remaining -= portion;
                edge.Reverse.Remaining += portion;
            }
            budget += portion;
        }

        void AddEdge(int from, int to, double capacity)
        {
            var forward = new Edge(to, capacity);
            var reverse = new Edge(from, 0);
            forward.Reverse = reverse;
            reverse.Reverse = forward;
            edges[from].Add(forward);
            edges[to].Add(reverse);
        }
    }

    private sealed class Edge(int to, double remaining)
    {
        internal int To { get; } = to;
        internal double Remaining { get; set; } = remaining;
        internal Edge Reverse { get; set; } = null!;
    }
}
