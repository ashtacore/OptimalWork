using System;
using System.Collections.Generic;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class AutomationPolicyTests
{
    public static void DefaultPolicyOnlyObserves()
    {
        var policy = new AutomationPolicy();
        foreach (var category in Enum.GetValues<AutomationCategory>())
        {
            Require(policy.IsEnabled(category) && !policy.CanRecommend(category) && !policy.CanAutomate(category),
                $"Default settings must enable observation only for {category}.");
        }
    }

    public static void CategoriesInheritGlobalMode()
    {
        const AutomationCategory explicitInherit = AutomationCategory.MedicalTriage;
        const AutomationCategory missingOverride = AutomationCategory.BaselinePriorities;
        var overrides = new Dictionary<AutomationCategory, CategoryModeOverride>
        {
            [explicitInherit] = CategoryModeOverride.Inherit
        };

        foreach (var globalMode in Enum.GetValues<AutomationMode>())
        {
            var policy = new AutomationPolicy(globalMode, overrides);
            foreach (var category in new[] { explicitInherit, missingOverride })
            {
                Require(policy.IsEnabled(category), $"{category} should be enabled under {globalMode}.");
                Require(policy.CanRecommend(category) == (globalMode != AutomationMode.Monitor),
                    $"{category} should inherit recommendation permissions from {globalMode}.");
                Require(policy.CanAutomate(category) == (globalMode == AutomationMode.Auto),
                    $"{category} should inherit automation permissions from {globalMode}.");
            }
        }
    }

    public static void DisabledCategoryHasNoActions()
    {
        const AutomationCategory disabled = AutomationCategory.MedicalTriage;
        var policy = new AutomationPolicy(AutomationMode.Auto, new Dictionary<AutomationCategory, CategoryModeOverride>
        {
            [disabled] = CategoryModeOverride.Disabled
        });

        Require(!policy.IsEnabled(disabled) && !policy.CanRecommend(disabled) && !policy.CanAutomate(disabled),
            "A disabled category must never produce actions even with Auto set globally.");
        Require(policy.CanAutomate(AutomationCategory.FuelAndPower),
            "Disabling medical triage must leave fuel and power automation available.");
    }

    public static void ExplicitModesOverrideGlobalMode()
    {
        const AutomationCategory auto = AutomationCategory.FuelAndPower;
        const AutomationCategory recommend = AutomationCategory.FoodAndRecovery;
        const AutomationCategory monitor = AutomationCategory.SkillAndTraining;
        var overrides = new Dictionary<AutomationCategory, CategoryModeOverride>
        {
            [auto] = CategoryModeOverride.Auto,
            [recommend] = CategoryModeOverride.Recommend,
            [monitor] = CategoryModeOverride.Monitor
        };

        var globalMonitor = new AutomationPolicy(AutomationMode.Monitor, overrides);
        Require(globalMonitor.CanAutomate(auto) && globalMonitor.CanRecommend(auto),
            "Explicit Auto should permit recommendations and automation under global Monitor.");
        Require(globalMonitor.CanRecommend(recommend) && !globalMonitor.CanAutomate(recommend),
            "Explicit Recommend should permit recommendations only under global Monitor.");
        Require(!globalMonitor.CanRecommend(AutomationCategory.MedicalTriage),
            "Explicit overrides must not affect other categories.");

        var globalAuto = new AutomationPolicy(AutomationMode.Auto, overrides);
        Require(globalAuto.IsEnabled(monitor) && !globalAuto.CanRecommend(monitor) && !globalAuto.CanAutomate(monitor),
            "Explicit Monitor should restrict the category to observation under global Auto.");
        Require(!globalAuto.CanAutomate(recommend),
            "Explicit Recommend must block automation under global Auto.");
    }
}
