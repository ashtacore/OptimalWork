namespace OptimalWork.Core;

public enum AutomationMode
{
    Monitor,
    Recommend,
    Auto
}

public enum AutomationCategory
{
    BaselinePriorities,
    MedicalTriage,
    FuelAndPower,
    FoodAndRecovery,
    SkillAndTraining
}

public enum CategoryModeOverride
{
    Inherit,
    Disabled,
    Monitor,
    Recommend,
    Auto
}
