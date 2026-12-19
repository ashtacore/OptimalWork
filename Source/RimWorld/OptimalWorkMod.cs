using System;
using OptimalWork.Core;
using UnityEngine;
using Verse;

namespace OptimalWork.RimWorld;

public sealed class OptimalWorkMod : Mod
{
    private const float RowHeight = 30f;
    private const float SectionGap = 12f;
    private readonly OptimalWorkSettings settings;
    private Vector2 scrollPosition;
    private string emergencyDoctorLimitBuffer;
    private string backupSkillTargetBuffer;
    private string desiredBackupCountBuffer;

    public OptimalWorkMod(ModContentPack content) : base(content)
    {
        settings = GetSettings<OptimalWorkSettings>();
        emergencyDoctorLimitBuffer = settings.MaxEmergencyDoctors.ToString();
        backupSkillTargetBuffer = settings.BackupSkillTarget.ToString();
        desiredBackupCountBuffer = settings.DesiredBackupCount.ToString();
    }

    public override string SettingsCategory() => "OptimalWork";

    internal AutomationMode GlobalMode => settings.GlobalMode;
    internal bool AllowEmergencyInterrupts => settings.AllowEmergencyInterrupts;
    internal bool AllowAutoDesignateHunts => settings.AllowAutoDesignateHunts;
    internal bool AllowAutoDesignateTrees => settings.AllowAutoDesignateTrees;
    internal int MaxEmergencyDoctors => settings.MaxEmergencyDoctors;
    internal int BackupSkillTarget => Math.Clamp(settings.BackupSkillTarget, 4, 16);
    internal int DesiredBackupCount => Math.Clamp(settings.DesiredBackupCount, 1, 4);
    internal bool ShowStatusPanel => settings.ShowStatusPanel;

    internal AutomationMode? GetEffectiveMode(AutomationMode globalMode, AutomationCategory category) =>
        settings.GetEffectiveMode(globalMode, category);

    internal AutomationPolicy GetPolicy(AutomationMode globalMode) => settings.ToPolicy(globalMode);

    public override void DoSettingsWindowContents(Rect inRect)
    {
        var previousFont = Text.Font;
        var previousAnchor = Text.Anchor;
        var previousColor = GUI.color;
        try
        {
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            string status = OptimalWorkBootstrap.StatusMessage;
            float width = Math.Max(1f, inRect.width - 20f);
            float statusHeight = Text.CalcHeight(status, width);
            float height = statusHeight + 15 * RowHeight + 3 * SectionGap;
            var viewRect = new Rect(0f, 0f, width, height);
            Widgets.BeginScrollView(inRect, ref scrollPosition, viewRect);
            try
            {
                var listing = new Listing_Standard { maxOneColumn = true };
                listing.Begin(viewRect);
                try
                {
                    Widgets.Label(listing.GetRect(statusHeight), status);
                    listing.Gap(SectionGap);
                    DrawMode(listing, "Global mode", ref settings.GlobalMode);
                    listing.Gap(SectionGap);
                    DrawMode(listing, "Baseline priorities", ref settings.BaselinePriorities);
                    DrawMode(listing, "Medical triage", ref settings.MedicalTriage);
                    DrawMode(listing, "Fuel and power", ref settings.FuelAndPower);
                    DrawMode(listing, "Food and recovery", ref settings.FoodAndRecovery);
                    DrawMode(listing, "Skill and training", ref settings.SkillAndTraining);
                    Widgets.TextFieldNumericLabeled(listing.GetRect(RowHeight), "Backup skill target (4–16)",
                        ref settings.BackupSkillTarget, ref backupSkillTargetBuffer, 4f, 16f);
                    Widgets.TextFieldNumericLabeled(listing.GetRect(RowHeight), "Desired skilled backups (1–4)",
                        ref settings.DesiredBackupCount, ref desiredBackupCountBuffer, 1f, 4f);
                    listing.Gap(SectionGap);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Allow automatic tree designations", ref settings.AllowAutoDesignateTrees);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Allow automatic hunt designations", ref settings.AllowAutoDesignateHunts);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Allow automatic prisoner training bills", ref settings.AllowAutoPrisonerTrainingBills);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Allow emergency work interrupts", ref settings.AllowEmergencyInterrupts);
                    Widgets.TextFieldNumericLabeled(listing.GetRect(RowHeight), "Maximum emergency doctors (0 = unlimited)",
                        ref settings.MaxEmergencyDoctors, ref emergencyDoctorLimitBuffer, 0f, int.MaxValue);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Show dispatch status panel", ref settings.ShowStatusPanel);
                    Widgets.CheckboxLabeled(listing.GetRect(RowHeight), "Debug logging", ref settings.DebugLogging);
                }
                finally
                {
                    listing.End();
                }
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }
        finally
        {
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
            GUI.color = previousColor;
        }
    }

    private static void DrawMode<T>(Listing_Standard listing, string label, ref T mode) where T : struct, Enum
    {
        Rect row = listing.GetRect(RowHeight);
        float labelWidth = row.width * 0.6f;
        Widgets.Label(new Rect(row.x, row.y, labelWidth, row.height), label);
        var button = new Rect(row.x + labelWidth, row.y, row.width - labelWidth, row.height - 2f);
        if (Widgets.ButtonText(button, mode.ToString()))
        {
            T[] modes = Enum.GetValues<T>();
            mode = modes[(Array.IndexOf(modes, mode) + 1) % modes.Length];
        }
    }
}
