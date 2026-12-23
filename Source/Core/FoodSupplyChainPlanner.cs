using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class FoodSupplyChainPlanner
{
    public static FoodSupplyChainPlan Plan(
        FoodSupplySnapshot supply, IReadOnlyList<FoodTargetSnapshot> targets, IReadOnlyList<FoodWorkerSnapshot> workers,
        bool allowAutoDesignateHunts, bool optimalHuntingActive, double horizonHours = 24.0) =>
        Plan(supply, targets, workers, allowAutoDesignateHunts, optimalHuntingActive, horizonHours, null);

    internal static FoodSupplyChainPlan Plan(
        FoodSupplySnapshot supply, IReadOnlyList<FoodTargetSnapshot> targets, IReadOnlyList<FoodWorkerSnapshot> workers,
        bool allowAutoDesignateHunts, bool optimalHuntingActive, double horizonHours,
        Func<FoodActionKind, int, int, bool>? canAssign,
        Func<FoodActionKind, int, int, PendingWorkerPreference>? workerPreference = null)
    {
        double demand = supply.DailyNutritionDemand;
        double usable = supply.ReadyMealNutrition + supply.RawCookableNutrition;
        double mealHours = demand > 0 ? supply.ReadyMealNutrition / demand * 24 : double.PositiveInfinity;
        double usableHours = demand > 0 ? usable / demand * 24 : double.PositiveInfinity;
        double horizonNeed = demand * (horizonHours / 24);
        double shortfall = Math.Max(0, horizonNeed - usable);
        if (mealHours >= horizonHours)
            return new(mealHours, usableHours, shortfall, false, [], []);

        bool critical = mealHours < 12;
        var urgency = critical ? DispatchUrgency.Critical : DispatchUrgency.High;
        var actions = new List<FoodChainAction>();
        var alerts = new List<ColonyBlockerAlert>();
        var usedWorkers = new HashSet<int>();
        var usedTargets = new HashSet<int>();
        var capabilities = new Dictionary<int, int>();
        var targetsByRole = targets.ToLookup(static t => t.Kind);
        double gap = shortfall - supply.UnbutcheredCorpseNutrition - supply.StandingCropNutritionReadyWithinHorizon;
        FoodTargetSnapshot[] marked = gap > 0 ? targetsByRole[FoodActionKind.HuntMarkedPrey]
            .Where(t => t.IsMarked && t.EstimatedNutrition > 0)
            .OrderByDescending(t => t.EstimatedNutrition).ThenBy(t => t.ThingId)
            .DistinctBy(t => t.ThingId).ToArray() : [];
        double huntGap = gap - marked.Where(t => t.HuntInProgress).Sum(t => t.EstimatedNutrition);
        (FoodTargetSnapshot Prey, int[] Hunters)[]? executableHunts = null;
        var requiredRoles = new List<FoodActionKind>(2);
        if (IsRoleActiveInPass(FoodActionKind.CookMeal))
            requiredRoles.Add(FoodActionKind.CookMeal);
        if (IsRoleActiveInPass(FoodActionKind.ButcherCorpse))
            requiredRoles.Add(FoodActionKind.ButcherCorpse);

        if (IsRoleActiveInPass(FoodActionKind.RefuelStove) && supply.UnfueledStoveThingId is int stove &&
            !Assign(FoodActionKind.RefuelStove, "Restore cooking fuel", stove))
        {
            Block("stove-fuel", "stove out of fuel or power",
                "Restore power or supply fuel and enable refueling for the stove.", stove);
        }

        if (supply.RawCookableNutrition > 0)
        {
            if (!supply.HasActiveCookBill)
                Block("cook-bill", "raw ingredients available, but no active cooking bill",
                    "Enable a cooking bill and allow the available ingredients.");
            else if (!supply.HasFeasibleCookBill)
                Block("cook-bill", "no cooking bill can use the available ingredients",
                    "Check the bill's ingredient filters and radius, and enable cooking for an eligible pawn.");
            else if (supply.HasOperationalStove)
                Assign(FoodActionKind.CookMeal, "Convert available ingredients into meals");
            else if (!supply.HasUnfueledStove)
                Block("stove", "no operational stove", "Restore power or repair a cooking station.");
        }

        if (supply.UnbutcheredCorpseNutrition > 0)
        {
            if (!supply.HasActiveButcherBill && shortfall > 0)
                Block("butcher-bill", "corpses available, but no active butcher bill",
                    "Enable a butcher bill and allow the available carcasses.");
            else if (supply.HasActiveButcherBill && !supply.HasFeasibleButcherBill)
                Block("butcher-bill", "no butcher bill can use the available carcasses",
                    "Check the bill's ingredient filters and radius, and enable butchering for an eligible pawn.");
            else if (shortfall > 0)
                Assign(FoodActionKind.ButcherCorpse, "Process a fresh carcass for cooking");
        }

        if (gap > 0)
        {
            double markedNutrition = marked.Sum(t => t.EstimatedNutrition);
            if (!optimalHuntingActive)
            {
                var executable = marked.Where(t => t.HuntInProgress || workers.Any(w => Eligible(t, w))).ToArray();
                double executableNutrition = executable.Sum(t => t.EstimatedNutrition);
                if (marked.Length > 0 && (executable.Length == 0 || executableNutrition < Math.Min(gap, markedNutrition)))
                {
                    Block("hunt-staffing", executable.Length == 0 ? "marked prey cannot be hunted" : "some marked prey cannot be hunted",
                        "Enable Hunting for an eligible pawn with a hunting weapon and check access to the marked prey.");
                    if (executable.Length == 0)
                        return new(mealHours, usableHours, shortfall, critical, actions, alerts);
                }

                foreach (var prey in executable)
                {
                    if (huntGap <= 0)
                        break;
                    if (!prey.HuntInProgress &&
                        Assign(FoodActionKind.HuntMarkedPrey, "Hunt designated prey", prey.ThingId))
                        huntGap -= prey.EstimatedNutrition;
                }
            }

            gap -= markedNutrition;
            if (gap > 0 && allowAutoDesignateHunts)
            {
                // Highest yield first minimizes the number of designations.
                foreach (var prey in targets.Where(t => (t.Kind is FoodActionKind.HuntMarkedPrey or FoodActionKind.AutoDesignateHunt) &&
                             !t.IsMarked && t.IsSafeNonRetaliatoryPrey && t.EstimatedNutrition > 0)
                         .OrderByDescending(t => t.EstimatedNutrition).ThenBy(t => t.ThingId))
                {
                    if (gap <= 0)
                        break;
                    if (!usedTargets.Add(prey.ThingId) || marked.Any(t => t.ThingId == prey.ThingId))
                        continue;
                    actions.Add(new(FoodActionKind.AutoDesignateHunt, 0, string.Empty, prey.ThingId,
                        prey.CellX, prey.CellZ, prey.Label, urgency, "Designate safe prey to cover the remaining food gap"));
                    gap -= prey.EstimatedNutrition;
                }
            }

            if (gap > 0)
                Block("hunt", marked.Length > 0 ? "more marked prey needed" : "no huntable animals marked",
                    "Mark enough huntable animals to cover the food shortage.");
        }

        return new(mealHours, usableHours, shortfall, critical, actions, alerts);

        bool IsRoleActiveInPass(FoodActionKind role) => role switch
        {
            FoodActionKind.RefuelStove => !supply.HasOperationalStove && supply.HasUnfueledStove,
            FoodActionKind.CookMeal => supply.RawCookableNutrition > 0 && supply.HasOperationalStove &&
                supply.HasActiveCookBill && supply.HasFeasibleCookBill,
            FoodActionKind.ButcherCorpse => supply.UnbutcheredCorpseNutrition > 0 && shortfall > 0 &&
                supply.HasActiveButcherBill && supply.HasFeasibleButcherBill,
            FoodActionKind.HuntMarkedPrey => huntGap > 0 && !optimalHuntingActive,
            _ => false
        };

        bool Assign(FoodActionKind kind, string reason, int? targetId = null)
        {
            requiredRoles.Remove(kind);
            var remainingOptions = requiredRoles
                .Select(role => (from target in targetsByRole[role]
                                 where !usedTargets.Contains(target.ThingId)
                                 from worker in workers
                                 where !usedWorkers.Contains(worker.PawnId) && Eligible(target, worker)
                                 select (target.ThingId, worker.PawnId)).ToArray())
                .Where(options => options.Length > 0).OrderBy(options => options.Length).ToArray();
            (FoodTargetSnapshot Prey, int[] Hunters)[] huntOptions = !optimalHuntingActive && huntGap > 0
                ? executableHunts ??= (from prey in marked
                    where !prey.HuntInProgress && !usedTargets.Contains(prey.ThingId)
                    let hunters = (from worker in workers
                                   where !usedWorkers.Contains(worker.PawnId) && Eligible(prey, worker)
                                   select worker.PawnId).ToArray()
                    where hunters.Length > 0
                    select (Prey: prey, Hunters: hunters)).ToArray()
                : [];
            var remainingTargetIds = remainingOptions.SelectMany(options => options).Select(pair => pair.ThingId)
                .Concat(huntOptions.Select(option => option.Prey.ThingId)).ToHashSet();
            var coverageByPair = new Dictionary<(int PawnId, int? ThingId), (int Roles, double HuntNutrition)>();
            var preyByHunter = new Dictionary<int, int>();
            var visitedHunters = new HashSet<int>();
            var supplyByWorker = new Dictionary<int, int>();
            var supplyByRole = new Dictionary<FoodActionKind, int>();
            var match = (from target in (kind == FoodActionKind.HuntMarkedPrey ? marked : targetsByRole[kind])
                         where (targetId is null || target.ThingId == targetId) &&
                             !usedTargets.Contains(target.ThingId)
                         from worker in workers
                         where !usedWorkers.Contains(worker.PawnId) && Eligible(target, worker)
                         let stress = kind is FoodActionKind.ButcherCorpse or FoodActionKind.HuntMarkedPrey
                             ? target.EnvironmentStress with { InvolvesCorpse = true } : target.EnvironmentStress
                         let preference = workerPreference?.Invoke(kind, worker.PawnId, target.ThingId) ??
                             PendingWorkerPreference.None
                         let travelCost = WorkerGuardrailScorer.ComputeEffectiveTravelCost(
                             WorkerGuardrailScorer.ManhattanDistance(target.CellX, target.CellZ, worker.CellX, worker.CellZ),
                             worker.MoodRisk, worker.Needs, stress, preference != PendingWorkerPreference.None)
                         let otherRoleSupply = OtherRoleMinSupply(worker)
                         let coverage = RemainingCoverage(worker.PawnId, target)
                         orderby (preference == PendingWorkerPreference.Accepted) descending, coverage.Roles descending, coverage.HuntNutrition descending,
                             otherRoleSupply <= 1, travelCost, otherRoleSupply descending, CapabilityCount(worker),
                             target.ThingId, worker.PawnId
                         select (Target: (FoodTargetSnapshot?)target, Worker: worker))
                .FirstOrDefault();
            if (match.Target is not { } chosen || match.Worker is not { } selected)
                return false;

            usedWorkers.Add(selected.PawnId);
            usedTargets.Add(chosen.ThingId);
            actions.Add(new(kind, selected.PawnId, selected.PawnName, chosen.ThingId, chosen.CellX, chosen.CellZ,
                chosen.Label, urgency, reason));
            return true;

            (int Roles, double HuntNutrition) RemainingCoverage(int pawnId, FoodTargetSnapshot target)
            {
                if (remainingOptions.Length == 0 && huntOptions.Length == 0)
                    return default;

                int thingId = target.ThingId;
                var key = (pawnId, remainingTargetIds.Contains(thingId) ? (int?)thingId : null);
                if (coverageByPair.TryGetValue(key, out var coverage))
                    return coverage;

                double remainingGap = kind == FoodActionKind.HuntMarkedPrey
                    ? Math.Max(0, huntGap - target.EstimatedNutrition) : huntGap;
                usedWorkers.Add(pawnId);
                usedTargets.Add(thingId);
                double huntUpperBound = CoverHunts(remainingGap);
                coverage = remainingOptions.Length == 0
                    ? (0, huntUpperBound) : MatchRemaining(0, remainingGap, huntUpperBound);
                usedTargets.Remove(thingId);
                usedWorkers.Remove(pawnId);
                coverageByPair.Add(key, coverage);
                return coverage;
            }

            // Try each eligible pair and the option of leaving this role unstaffed.
            (int Roles, double HuntNutrition) MatchRemaining(int roleIndex, double remainingGap, double huntUpperBound)
            {
                if (roleIndex == remainingOptions.Length)
                    return (0, huntUpperBound == 0 ? 0 : CoverHunts(remainingGap));

                (int Roles, double HuntNutrition) best = default;
                foreach (var (thingId, pawnId) in remainingOptions[roleIndex])
                {
                    if (usedTargets.Contains(thingId) || !usedWorkers.Add(pawnId))
                        continue;

                    usedTargets.Add(thingId);
                    var coverage = MatchRemaining(roleIndex + 1, remainingGap, huntUpperBound);
                    coverage.Roles++;
                    if (coverage.CompareTo(best) > 0)
                        best = coverage;
                    usedTargets.Remove(thingId);
                    usedWorkers.Remove(pawnId);
                    if (best.Roles == remainingOptions.Length - roleIndex && best.HuntNutrition >= huntUpperBound)
                        return best;
                }
                if (best.Roles == remainingOptions.Length - roleIndex)
                    return best;
                var skipped = MatchRemaining(roleIndex + 1, remainingGap, huntUpperBound);
                return skipped.CompareTo(best) > 0 ? skipped : best;
            }

            double CoverHunts(double remainingGap)
            {
                if (remainingGap <= 0)
                    return 0;

                // Add prey from highest to lowest yield, rematching hunters so each accepted prey
                // keeps a distinct hunter. This maximizes covered nutrition for the available workers.
                preyByHunter.Clear();
                double nutrition = 0;
                for (int i = 0; i < huntOptions.Length; i++)
                {
                    if (usedTargets.Contains(huntOptions[i].Prey.ThingId))
                        continue;
                    visitedHunters.Clear();
                    if (!MatchHunter(i))
                        continue;
                    nutrition += huntOptions[i].Prey.EstimatedNutrition;
                    if (nutrition >= remainingGap)
                        return remainingGap;
                }
                return nutrition;
            }

            bool MatchHunter(int preyIndex)
            {
                foreach (int hunter in huntOptions[preyIndex].Hunters)
                {
                    if (usedWorkers.Contains(hunter) || !visitedHunters.Add(hunter))
                        continue;
                    if (preyByHunter.TryGetValue(hunter, out int otherPrey) && !MatchHunter(otherPrey))
                        continue;
                    preyByHunter[hunter] = preyIndex;
                    return true;
                }
                return false;
            }

            int OtherRoleMinSupply(FoodWorkerSnapshot worker)
            {
                if (supplyByWorker.TryGetValue(worker.PawnId, out int cached))
                    return cached;

                int minSupply = int.MaxValue;
                foreach (var group in targetsByRole)
                {
                    if (group.Key == kind || !IsRoleActiveInPass(group.Key) ||
                        !CanCoverRole(worker))
                        continue;

                    if (!supplyByRole.TryGetValue(group.Key, out int supply))
                    {
                        supply = workers.Count(w => !usedWorkers.Contains(w.PawnId) && CanCoverRole(w));
                        supplyByRole.Add(group.Key, supply);
                    }
                    minSupply = Math.Min(minSupply, supply);

                    bool CanCoverRole(FoodWorkerSnapshot candidate) =>
                        group.Any(t => !usedTargets.Contains(t.ThingId) && Eligible(t, candidate));
                }
                supplyByWorker.Add(worker.PawnId, minSupply);
                return minSupply;
            }
        }

        int CapabilityCount(FoodWorkerSnapshot worker)
        {
            if (!capabilities.TryGetValue(worker.PawnId, out int count))
            {
                count = targetsByRole.Count(group => IsRoleActiveInPass(group.Key) && group.Any(t => Eligible(t, worker)));
                capabilities.Add(worker.PawnId, count);
            }
            return count;
        }

        bool Eligible(FoodTargetSnapshot target, FoodWorkerSnapshot worker) =>
            WorkerGuardrailScorer.CanAssignNonMedicalWork(worker.Needs) &&
            (target.Kind switch
            {
                FoodActionKind.RefuelStove => worker.CanRefuel,
                FoodActionKind.CookMeal => worker.CanCook,
                FoodActionKind.ButcherCorpse => worker.CanButcher,
                FoodActionKind.HuntMarkedPrey => worker.CanHunt && target.IsMarked && !target.HuntInProgress,
                _ => false
            }) && canAssign?.Invoke(target.Kind, worker.PawnId, target.ThingId) != false;

        void Block(string key, string label, string explanation, int? focus = null) =>
            alerts.Add(new($"food:{key}", $"Food < 24h: {label}", explanation, critical, focus));
    }
}
