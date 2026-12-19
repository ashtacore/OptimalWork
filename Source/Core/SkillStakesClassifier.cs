namespace OptimalWork.Core;

public static class SkillStakesClassifier
{
    public static TaskStakes Classify(TaskStakesInput input) =>
        input.HasCompQuality || input.IsColonistCriticalSurgery || input.IsScarceOrganHarvest ||
        (input.UsesRareMaterial && !input.IsDeconstruction)
            ? TaskStakes.HighStakes : TaskStakes.LowStakes;
}
