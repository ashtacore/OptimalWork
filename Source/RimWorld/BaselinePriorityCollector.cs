using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class BaselinePriorityCollector
{
    internal static List<PawnWorkSnapshot> CollectPawns(Map map, List<WorkTypeDef> workTypes)
    {
        var colonists = map.mapPawns.FreeColonistsSpawned;
        var snapshots = new List<PawnWorkSnapshot>(colonists.Count);
        var samples = new List<SkillSample>();
        foreach (var pawn in colonists)
        {
            if (pawn.workSettings is not { EverWork: true, Initialized: true } settings)
                continue;

            var capacities = pawn.health.capacities;
            double consciousness = capacities.GetLevel(PawnCapacityDefOf.Consciousness);
            double manipulation = capacities.GetLevel(PawnCapacityDefOf.Manipulation);
            double moving = capacities.GetLevel(PawnCapacityDefOf.Moving);
            double capacity = pawn.Downed ? 0 : consciousness * (manipulation + moving) / 2;
            var cells = new Dictionary<string, WorkTypeAptitude>(workTypes.Count, StringComparer.Ordinal);
            foreach (var workType in workTypes)
            {
                bool disabled = pawn.WorkTypeIsDisabled(workType);
                var skill = disabled ? default : SummarizeSkill(pawn, workType, samples);
                double workCapacity = !disabled && capacity > 0 && CanPerformWork(capacities, workType) ? capacity : 0;
                cells.Add(workType.defName, new WorkTypeAptitude(disabled, settings.GetPriority(workType), skill, workCapacity));
            }

            snapshots.Add(new PawnWorkSnapshot(pawn.thingIDNumber, pawn.LabelShort, cells));
        }

        return snapshots;
    }

    internal static WorkSkillSummary SummarizeSkill(Pawn pawn, WorkTypeDef workType, List<SkillSample> samples)
    {
        samples.Clear();
        if (pawn.skills is { } skills && workType.relevantSkills is { Count: > 0 } relevantSkills)
        {
            foreach (var skillDef in relevantSkills)
            {
                if (skillDef is not null && skills.GetSkill(skillDef) is { } skill)
                {
                    var passion = skill.passion switch
                    {
                        Passion.Minor => PassionTier.Minor,
                        Passion.Major => PassionTier.Major,
                        _ => PassionTier.None
                    };
                    samples.Add(new SkillSample(skill.Level, passion));
                }
            }
        }

        return WorkSkillCalculator.Summarize(samples);
    }

    internal static List<WorkTypeDemandSnapshot> CollectDemand(Map map, List<WorkTypeDef> workTypes)
    {
        var (hasCycle, sowing, harvest) = CountGrowingWork(map);
        var designations = new Dictionary<DesignationDef, int>();
        foreach (var designation in map.designationManager.AllDesignations)
        {
            if (designation.target.Thing is { } thing && (!thing.Spawned || thing.IsForbidden(Faction.OfPlayer)))
                continue;
            designations[designation.def] = designations.GetValueOrDefault(designation.def) + 1;
        }

        int blueprints = CountPlayerConstruction(map, ThingRequestGroup.Blueprint);
        int frames = CountPlayerConstruction(map, ThingRequestGroup.BuildingFrame);
        int haulable = 0;
        foreach (var thing in map.listerHaulables.ThingsPotentiallyNeedingHauling())
        {
            if (!thing.IsForbidden(Faction.OfPlayer))
                haulable++;
        }

        int humanPatients = 0;
        int animalPatients = 0;
        int urgentHumanPatients = 0;
        int urgentAnimalPatients = 0;
        foreach (var pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (!HealthAIUtility.ShouldBeTendedNowByPlayer(pawn))
                continue;
            if (pawn.RaceProps.Humanlike)
            {
                humanPatients++;
                if (HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(pawn))
                    urgentHumanPatients++;
            }
            else if (pawn.IsAnimal)
            {
                animalPatients++;
                if (HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(pawn))
                    urgentAnimalPatients++;
            }
        }

        var billsByTable = new Dictionary<ThingDef, int>();
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver))
        {
            if (thing is not Building_WorkTable table || table.Faction != Faction.OfPlayer ||
                table.IsForbidden(Faction.OfPlayer))
            {
                continue;
            }

            foreach (var bill in table.BillStack.Bills)
            {
                if (!bill.deleted && !bill.suspended && bill.ShouldDoNow())
                    billsByTable[table.def] = billsByTable.GetValueOrDefault(table.def) + 1;
            }
        }

        var demands = new List<WorkTypeDemandSnapshot>(workTypes.Count);
        var billTables = new HashSet<ThingDef>();
        var giverClasses = new HashSet<Type>();
        foreach (var workType in workTypes)
        {
            billTables.Clear();
            giverClasses.Clear();
            int work = 0;
            int frameWork = 0;
            int humanCare = 0;
            int animalCare = 0;
            bool upcoming = false;

            // Attribute observed work through the live givers, including givers moved by XML patches.
            foreach (var giver in workType.workGiversByPriority)
            {
                var type = giver.giverClass;
                if (type is null || giver.workType != workType)
                    continue;

                if (typeof(WorkGiver_DoBill).IsAssignableFrom(type))
                {
                    if (giver.fixedBillGiverDefs is { } tables)
                    {
                        foreach (var table in tables)
                        {
                            if (billTables.Add(table))
                                work += billsByTable.GetValueOrDefault(table);
                        }
                    }
                    continue;
                }

                if (!giverClasses.Add(type))
                    continue;

                if (typeof(WorkGiver_GrowerSow).IsAssignableFrom(type))
                {
                    upcoming |= hasCycle;
                    work += sowing;
                }
                else if (typeof(WorkGiver_GrowerHarvest).IsAssignableFrom(type))
                {
                    upcoming |= hasCycle;
                    work += harvest;
                }
                else if (typeof(WorkGiver_ConstructDeliverResourcesToBlueprints).IsAssignableFrom(type))
                    work += blueprints;
                else if (typeof(WorkGiver_ConstructDeliverResourcesToFrames).IsAssignableFrom(type) ||
                         typeof(WorkGiver_ConstructFinishFrames).IsAssignableFrom(type))
                    frameWork = frames;
                else if (typeof(WorkGiver_HaulGeneral).IsAssignableFrom(type))
                    work += Math.Max(haulable, designations.GetValueOrDefault(DesignationDefOf.Haul));
                else if (typeof(WorkGiver_TendOtherUrgent).IsAssignableFrom(type))
                {
                    humanCare = Math.Max(humanCare, urgentHumanPatients);
                    animalCare = Math.Max(animalCare, urgentAnimalPatients);
                }
                else if (typeof(WorkGiver_TendOther_Animal).IsAssignableFrom(type))
                    animalCare = animalPatients;
                else if (typeof(WorkGiver_TendOther).IsAssignableFrom(type))
                    humanCare = humanPatients;
                else
                    work += CountDesignatedWork(type, designations);
            }

            work += frameWork + humanCare + animalCare;
            int minimum = workType.requireCapableColonist || work > 0 || upcoming ? 1 : 0;
            // Bound the effect of large queues so aptitude still distinguishes specialists.
            double pressure = Math.Min(5, Math.Log2(1d + work) * 2);
            demands.Add(new WorkTypeDemandSnapshot(workType.defName, workType.labelShort ?? workType.label,
                workType.alwaysStartActive, workType.relevantSkills is { Count: > 0 }, minimum, pressure, upcoming));
        }

        return demands;
    }

    private static bool CanPerformWork(PawnCapacitiesHandler capacities, WorkTypeDef workType)
    {
        foreach (var giver in workType.workGiversByPriority)
        {
            if (giver.requiredCapacities is not { Count: > 0 } required ||
                required.TrueForAll(capacities.CapableOf))
            {
                return true;
            }
        }

        return workType.workGiversByPriority.Count == 0;
    }

    private static (bool Upcoming, int Sowing, int Harvest) CountGrowingWork(Map map)
    {
        bool upcoming = false;
        int sowing = 0;
        int harvest = 0;
        foreach (var zone in map.zoneManager.AllZones)
        {
            if (zone is not Zone_Growing growing)
                continue;

            var crop = growing.GetPlantDefToGrow();
            upcoming |= growing.allowSow && growing.Cells.Count > 0;
            foreach (var cell in growing.Cells)
            {
                var plant = cell.GetPlant(map);
                if (plant is not null)
                {
                    upcoming = true;
                    if ((growing.allowCut || plant.def == crop) && plant.HarvestableNow &&
                        plant.LifeStage == PlantLifeStage.Mature && plant.CanYieldNow() && plant.def.plant.autoHarvestable &&
                        (!plant.TryGetComp<CompPlantPreventCutting>(out var protection) || !protection.PreventCutting) &&
                        !plant.IsForbidden(Faction.OfPlayer))
                    {
                        harvest++;
                    }
                }

                if (plant?.def != crop && growing.allowSow && growing.CanAcceptSowNow() &&
                    PlantUtility.GrowthSeasonNow(cell, map, crop) && PlantUtility.CanNowPlantAt(crop, cell, map))
                {
                    sowing++;
                }
            }
        }

        return (upcoming, sowing, harvest);
    }

    private static int CountPlayerConstruction(Map map, ThingRequestGroup group)
    {
        int count = 0;
        foreach (var thing in map.listerThings.ThingsInGroup(group))
        {
            if (thing.Faction == Faction.OfPlayer && !thing.IsForbidden(Faction.OfPlayer))
                count++;
        }

        return count;
    }

    private static int CountDesignatedWork(Type giver, Dictionary<DesignationDef, int> designations)
    {
        if (typeof(WorkGiver_Miner).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Mine) + designations.GetValueOrDefault(DesignationDefOf.MineVein);
        if (typeof(WorkGiver_PlantsCut).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.CutPlant) + designations.GetValueOrDefault(DesignationDefOf.HarvestPlant);
        if (typeof(WorkGiver_Deconstruct).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Deconstruct);
        if (typeof(WorkGiver_Uninstall).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Uninstall);
        if (typeof(WorkGiver_ConstructSmoothFloor).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.SmoothFloor);
        if (typeof(WorkGiver_ConstructSmoothWall).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.SmoothWall);
        if (typeof(WorkGiver_ConstructRemoveFloor).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.RemoveFloor);
        if (typeof(WorkGiver_HunterHunt).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Hunt);
        if (typeof(WorkGiver_Slaughter).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Slaughter);
        if (typeof(WorkGiver_Tame).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Tame);
        if (typeof(WorkGiver_Flick).IsAssignableFrom(giver))
            return designations.GetValueOrDefault(DesignationDefOf.Flick);
        return 0;
    }
}
