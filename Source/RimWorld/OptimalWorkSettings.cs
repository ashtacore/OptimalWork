using System;
using System.Collections.Generic;
using OptimalWork.Core;
using Verse;

namespace OptimalWork.RimWorld;

public sealed class OptimalWorkSettings : ModSettings
{
    public AutomationMode GlobalMode = AutomationMode.Monitor;
    public CategoryModeOverride BaselinePriorities;
    public CategoryModeOverride MedicalTriage;
    public CategoryModeOverride FuelAndPower;
    public CategoryModeOverride FoodAndRecovery;
    public CategoryModeOverride SkillAndTraining;
    public bool DebugLogging;
    public bool AllowAutoDesignateTrees;
    public bool AllowAutoDesignateHunts;
    public bool AllowAutoPrisonerTrainingBills;
    public bool AllowEmergencyInterrupts;
    public int MaxEmergencyDoctors;
    public int BackupSkillTarget = 8;
    public Dictionary<string, int> WorkTypeBackupSkillTargets = new();
    public int DesiredBackupCount = 2;
    public bool ShowStatusPanel = true;

    public AutomationPolicy ToPolicy() => ToPolicy(GlobalMode);

    internal AutomationPolicy ToPolicy(AutomationMode globalMode) => new(globalMode, new Dictionary<AutomationCategory, CategoryModeOverride>
    {
        [AutomationCategory.BaselinePriorities] = BaselinePriorities,
        [AutomationCategory.MedicalTriage] = MedicalTriage,
        [AutomationCategory.FuelAndPower] = FuelAndPower,
        [AutomationCategory.FoodAndRecovery] = FoodAndRecovery,
        [AutomationCategory.SkillAndTraining] = SkillAndTraining
    });

    internal AutomationMode? GetEffectiveMode(AutomationMode globalMode, AutomationCategory category) =>
        AutomationPolicy.ResolveMode(globalMode, category switch
        {
            AutomationCategory.BaselinePriorities => BaselinePriorities,
            AutomationCategory.MedicalTriage => MedicalTriage,
            AutomationCategory.FuelAndPower => FuelAndPower,
            AutomationCategory.FoodAndRecovery => FoodAndRecovery,
            AutomationCategory.SkillAndTraining => SkillAndTraining,
            _ => CategoryModeOverride.Inherit
        });

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref GlobalMode, "globalMode", AutomationMode.Monitor);
        Scribe_Values.Look(ref BaselinePriorities, "baselinePriorities", CategoryModeOverride.Inherit);
        Scribe_Values.Look(ref MedicalTriage, "medicalTriage", CategoryModeOverride.Inherit);
        Scribe_Values.Look(ref FuelAndPower, "fuelAndPower", CategoryModeOverride.Inherit);
        Scribe_Values.Look(ref FoodAndRecovery, "foodAndRecovery", CategoryModeOverride.Inherit);
        Scribe_Values.Look(ref SkillAndTraining, "skillAndTraining", CategoryModeOverride.Inherit);
        Scribe_Values.Look(ref DebugLogging, "debugLogging", false);
        Scribe_Values.Look(ref AllowAutoDesignateTrees, "allowAutoDesignateTrees", false);
        Scribe_Values.Look(ref AllowAutoDesignateHunts, "allowAutoDesignateHunts", false);
        Scribe_Values.Look(ref AllowAutoPrisonerTrainingBills, "allowAutoPrisonerTrainingBills", false);
        Scribe_Values.Look(ref AllowEmergencyInterrupts, "allowEmergencyInterrupts", false);
        Scribe_Values.Look(ref MaxEmergencyDoctors, "maxEmergencyDoctors", 0);
        Scribe_Values.Look(ref BackupSkillTarget, "backupSkillTarget", 8);
        Scribe_Collections.Look(ref WorkTypeBackupSkillTargets, "workTypeBackupSkillTargets", LookMode.Value, LookMode.Value);
        WorkTypeBackupSkillTargets ??= new Dictionary<string, int>();
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            foreach (string workType in new List<string>(WorkTypeBackupSkillTargets.Keys))
            {
                WorkTypeBackupSkillTargets[workType] = SkillTargetResolver.ResolveBackupSkillTarget(
                    workType, BackupSkillTarget, WorkTypeBackupSkillTargets);
            }
        }
        Scribe_Values.Look(ref DesiredBackupCount, "desiredBackupCount", 2);
        BackupSkillTarget = Math.Clamp(BackupSkillTarget, SkillTargetResolver.MinTarget, SkillTargetResolver.MaxTarget);
        DesiredBackupCount = Math.Clamp(DesiredBackupCount, 1, 4);
        Scribe_Values.Look(ref ShowStatusPanel, "showStatusPanel", true);
    }
}
