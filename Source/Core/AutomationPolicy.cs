using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed class AutomationPolicy
{
    private readonly AutomationMode globalMode;
    private readonly Dictionary<AutomationCategory, CategoryModeOverride>? overrides;

    public AutomationPolicy(
        AutomationMode globalMode = AutomationMode.Monitor,
        IReadOnlyDictionary<AutomationCategory, CategoryModeOverride>? overrides = null)
    {
        this.globalMode = globalMode;
        this.overrides = overrides is null ? null : new(overrides);
    }

    // A null mode disables the category's actions while passive observation continues.
    public AutomationMode? GetEffectiveMode(AutomationCategory category)
    {
        var categoryMode = CategoryModeOverride.Inherit;
        overrides?.TryGetValue(category, out categoryMode);

        return ResolveMode(globalMode, categoryMode);
    }

    internal static AutomationMode? ResolveMode(AutomationMode globalMode, CategoryModeOverride categoryMode) =>
        categoryMode switch
        {
            CategoryModeOverride.Inherit => globalMode,
            CategoryModeOverride.Disabled => null,
            CategoryModeOverride.Monitor => AutomationMode.Monitor,
            CategoryModeOverride.Recommend => AutomationMode.Recommend,
            CategoryModeOverride.Auto => AutomationMode.Auto,
            _ => AutomationMode.Monitor
        };

    public bool IsEnabled(AutomationCategory category) => GetEffectiveMode(category).HasValue;

    public bool CanRecommend(AutomationCategory category) =>
        GetEffectiveMode(category) is AutomationMode.Recommend or AutomationMode.Auto;

    public bool CanAutomate(AutomationCategory category) =>
        GetEffectiveMode(category) is AutomationMode.Auto;
}
