using System;

namespace OptimalWork.Tests;

internal static class Program
{
    private static int Main()
    {
        (string Name, Action Run)[] tests =
        [
            (nameof(AutomationPolicyTests.DefaultPolicyOnlyObserves), AutomationPolicyTests.DefaultPolicyOnlyObserves),
            (nameof(AutomationPolicyTests.CategoriesInheritGlobalMode), AutomationPolicyTests.CategoriesInheritGlobalMode),
            (nameof(AutomationPolicyTests.DisabledCategoryHasNoActions), AutomationPolicyTests.DisabledCategoryHasNoActions),
            (nameof(AutomationPolicyTests.ExplicitModesOverrideGlobalMode), AutomationPolicyTests.ExplicitModesOverrideGlobalMode),
            (nameof(WorkTraceBufferTests.WraparoundKeepsNewestEntriesFirst), WorkTraceBufferTests.WraparoundKeepsNewestEntriesFirst),
            (nameof(WorkTraceBufferTests.NonPositiveCapacityRetainsOneEntry), WorkTraceBufferTests.NonPositiveCapacityRetainsOneEntry),
            (nameof(WorkTraceBufferTests.ClearResetsOnlyThisBuffer), WorkTraceBufferTests.ClearResetsOnlyThisBuffer)
        ];

        int failures = 0;
        foreach (var (name, run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {exception.Message}");
            }
        }

        return failures == 0 ? 0 : 1;
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
