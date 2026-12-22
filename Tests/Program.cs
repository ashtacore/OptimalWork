using System;

namespace OptimalWork.Tests;

internal static class Program
{
    private static int Main()
    {
        (string Name, Action Run)[] tests =
        [
            (nameof(WorkCellIndicatorTests.DirectionFollowsWorkPriorityOrder), WorkCellIndicatorTests.DirectionFollowsWorkPriorityOrder),
            (nameof(WorkCellIndicatorTests.PendingRecommendationTakesPrecedenceOverAutoOverride), WorkCellIndicatorTests.PendingRecommendationTakesPrecedenceOverAutoOverride),
            (nameof(WorkCellIndicatorTests.AutoOverrideShowsOnlyWhileItsPriorityIsCurrent), WorkCellIndicatorTests.AutoOverrideShowsOnlyWhileItsPriorityIsCurrent),
            (nameof(WorkCellIndicatorTests.ManualPriorityEditsInvalidatePendingRecommendation), WorkCellIndicatorTests.ManualPriorityEditsInvalidatePendingRecommendation),
            (nameof(WorkCellIndicatorTests.ManualPriorityChangeRetiresAutoOverride), WorkCellIndicatorTests.ManualPriorityChangeRetiresAutoOverride),
            (nameof(WorkCellIndicatorTests.TooltipExplainsIndicatorAndFormatsOff), WorkCellIndicatorTests.TooltipExplainsIndicatorAndFormatsOff),
            (nameof(WorkCellIndicatorTests.NoChangeShowsNoIndicator), WorkCellIndicatorTests.NoChangeShowsNoIndicator),
            (nameof(GuardrailAndProfilingTests.NonMedicalPlannersProtectSleepAndPreferRecoveringWorkers), GuardrailAndProfilingTests.NonMedicalPlannersProtectSleepAndPreferRecoveringWorkers),
            (nameof(GuardrailAndProfilingTests.WorkerNeedsChangeTravelCostOnRoutineTasks), GuardrailAndProfilingTests.WorkerNeedsChangeTravelCostOnRoutineTasks),
            (nameof(GuardrailAndProfilingTests.LifeOrDeathTriageFallsBackToSleepingDoctor), GuardrailAndProfilingTests.LifeOrDeathTriageFallsBackToSleepingDoctor),
            (nameof(GuardrailAndProfilingTests.HungryClaimantEatsBeforeDispatchingHeldWork), GuardrailAndProfilingTests.HungryClaimantEatsBeforeDispatchingHeldWork),
            (nameof(GuardrailAndProfilingTests.OpportunisticHaulPreservesOnlyTheTrackedMealHold), GuardrailAndProfilingTests.OpportunisticHaulPreservesOnlyTheTrackedMealHold),
            (nameof(GuardrailAndProfilingTests.FinishingMealStartsHeldWorkOverDiscretionaryJoy), GuardrailAndProfilingTests.FinishingMealStartsHeldWorkOverDiscretionaryJoy),
            (nameof(GuardrailAndProfilingTests.FirstCompetingScanHoldsTargetWhenVanillaMealStarts), GuardrailAndProfilingTests.FirstCompetingScanHoldsTargetWhenVanillaMealStarts),
            (nameof(GuardrailAndProfilingTests.IneligibleVanillaIngestDoesNotHoldWork), GuardrailAndProfilingTests.IneligibleVanillaIngestDoesNotHoldWork),
            (nameof(GuardrailAndProfilingTests.InterruptedOrTimedOutMealsReleaseTheTarget), GuardrailAndProfilingTests.InterruptedOrTimedOutMealsReleaseTheTarget),
            (nameof(GuardrailAndProfilingTests.SleepingRescuerStartsOrdinaryRescueDirectly), GuardrailAndProfilingTests.SleepingRescuerStartsOrdinaryRescueDirectly),
            (nameof(GuardrailAndProfilingTests.PendingAssignmentsSurviveMoodFlipsAndYieldToBetterWorkers), GuardrailAndProfilingTests.PendingAssignmentsSurviveMoodFlipsAndYieldToBetterWorkers),
            (nameof(GuardrailAndProfilingTests.StressShiftsTravelCostWithoutDisqualifyingWorkers), GuardrailAndProfilingTests.StressShiftsTravelCostWithoutDisqualifyingWorkers),
            (nameof(GuardrailAndProfilingTests.LocalWorkersWinWithAdequateRoleCoverage), GuardrailAndProfilingTests.LocalWorkersWinWithAdequateRoleCoverage),
            (nameof(GuardrailAndProfilingTests.ProfilerEvictsOldSamplesAndResetsBothCycles), GuardrailAndProfilingTests.ProfilerEvictsOldSamplesAndResetsBothCycles),
            (nameof(GuardrailAndProfilingTests.FortyColonistsProduceDeterministicPlansWithinTickBudget), GuardrailAndProfilingTests.FortyColonistsProduceDeterministicPlansWithinTickBudget),
            (nameof(PrisonerMedicalTrainingTests.PracticeRequiresOptInAndQueuesOnlyOneOperation), PrisonerMedicalTrainingTests.PracticeRequiresOptInAndQueuesOnlyOneOperation),
            (nameof(PrisonerMedicalTrainingTests.PracticeRequiresOperationSpecificReserves), PrisonerMedicalTrainingTests.PracticeRequiresOperationSpecificReserves),
            (nameof(PrisonerMedicalTrainingTests.PendingOperationsRecheckLiveStopConditions), PrisonerMedicalTrainingTests.PendingOperationsRecheckLiveStopConditions),
            (nameof(PrisonerMedicalTrainingTests.SurgeryCoverageUsesTheOperatingWorkTypeAndItsTarget), PrisonerMedicalTrainingTests.SurgeryCoverageUsesTheOperatingWorkTypeAndItsTarget),
            (nameof(PrisonerMedicalTrainingTests.ManagedPracticeWaitsForAQualifiedApprentice), PrisonerMedicalTrainingTests.ManagedPracticeWaitsForAQualifiedApprentice),
            (nameof(PrisonerMedicalTrainingTests.OnePracticeOperationOccupiesTheMapUntilCompletion), PrisonerMedicalTrainingTests.OnePracticeOperationOccupiesTheMapUntilCompletion),
            (nameof(PrisonerMedicalTrainingTests.StopConditionsCancelOnlyUnstartedManagedBills), PrisonerMedicalTrainingTests.StopConditionsCancelOnlyUnstartedManagedBills),
            (nameof(PrisonerMedicalTrainingTests.PatientMustRecoverBeforePracticeResumes), PrisonerMedicalTrainingTests.PatientMustRecoverBeforePracticeResumes),
            (nameof(PrisonerMedicalTrainingTests.SavedOptInControlsApprenticeRoutingAndKeepsScarceOrganWithSpecialist), PrisonerMedicalTrainingTests.SavedOptInControlsApprenticeRoutingAndKeepsScarceOrganWithSpecialist),
            (nameof(PrisonerMedicalTrainingTests.StoreRoundTripsOptInAndBillOwnershipIndependently), PrisonerMedicalTrainingTests.StoreRoundTripsOptInAndBillOwnershipIndependently),
            (nameof(SkillRoutingTests.QualityFurnitureAndScarceOrganHarvestClassifyAsHighStakes), SkillRoutingTests.QualityFurnitureAndScarceOrganHarvestClassifyAsHighStakes),
            (nameof(SkillRoutingTests.CheapWallsAndDeconstructionClassifyAsLowStakes), SkillRoutingTests.CheapWallsAndDeconstructionClassifyAsLowStakes),
            (nameof(SkillRoutingTests.HighStakesRoutesToBestSpecialistWhileLowStakesRoutesToPassionateApprentice), SkillRoutingTests.HighStakesRoutesToBestSpecialistWhileLowStakesRoutesToPassionateApprentice),
            (nameof(SkillRoutingTests.ApprenticeRoutingStopsOnceBackupSkillTargetCoverageIsMet), SkillRoutingTests.ApprenticeRoutingStopsOnceBackupSkillTargetCoverageIsMet),
            (nameof(SkillRoutingTests.AcceptedSupplyBillKeepsItsExpertWhileUnclaimedCookingTrains), SkillRoutingTests.AcceptedSupplyBillKeepsItsExpertWhileUnclaimedCookingTrains),
            (nameof(SkillRoutingTests.DisabledScannerTagExcludesWorkerButBusyEligibleBackupCounts), SkillRoutingTests.DisabledScannerTagExcludesWorkerButBusyEligibleBackupCounts),
            (nameof(SkillRoutingTests.PrisonerOperationRequiresOptInUnlessHighStakes), SkillRoutingTests.PrisonerOperationRequiresOptInUnlessHighStakes),
            (nameof(SkillRoutingTests.UniqueIngredientAccessSelectsAndRevalidatesBackupDoctor), SkillRoutingTests.UniqueIngredientAccessSelectsAndRevalidatesBackupDoctor),
            (nameof(SkillRoutingTests.ExpiredGuardLetsBothBillPollsThroughAndPrunesVanishedTasks), SkillRoutingTests.ExpiredGuardLetsBothBillPollsThroughAndPrunesVanishedTasks),
            (nameof(SkillRoutingTests.MinorTendingTrainsApprenticesAndLeavesProtectedTendingAlone), SkillRoutingTests.MinorTendingTrainsApprenticesAndLeavesProtectedTendingAlone),
            (nameof(SkillRoutingTests.WorkTypeTargetsOverrideDefaultAndClampToSupportedLevels), SkillRoutingTests.WorkTypeTargetsOverrideDefaultAndClampToSupportedLevels),
            (nameof(SkillRoutingTests.FrameStakesUseAdjustedCostAndScarceStock), SkillRoutingTests.FrameStakesUseAdjustedCostAndScarceStock),
            (nameof(SkillRoutingTests.MissingMaterialsExhaustProbeBudgetAndLeaveTheTaskToVanilla), SkillRoutingTests.MissingMaterialsExhaustProbeBudgetAndLeaveTheTaskToVanilla),
            (nameof(SkillRoutingTests.FasterLearnerWinsBetweenEquallyPassionateApprentices), SkillRoutingTests.FasterLearnerWinsBetweenEquallyPassionateApprentices),
            (nameof(SkillRoutingTests.AntiBypassGuardDefersWrongPawnUnderBothPollingOrdersAndFallsBackOnExpiryOrUnavailability), SkillRoutingTests.AntiBypassGuardDefersWrongPawnUnderBothPollingOrdersAndFallsBackOnExpiryOrUnavailability),
            (nameof(RecoveryCrisisPlannerTests.DeterioratingMedicineAndRottingMealsOutrankOutdoorStoneChunks), RecoveryCrisisPlannerTests.DeterioratingMedicineAndRottingMealsOutrankOutdoorStoneChunks),
            (nameof(RecoveryCrisisPlannerTests.BlightedPlantsTakePriorityOverRoutinePerishableHauling), RecoveryCrisisPlannerTests.BlightedPlantsTakePriorityOverRoutinePerishableHauling),
            (nameof(RecoveryCrisisPlannerTests.ColdSnapElevatesHarvestableOutdoorCropsBeforeTheyDie), RecoveryCrisisPlannerTests.ColdSnapElevatesHarvestableOutdoorCropsBeforeTheyDie),
            (nameof(RecoveryCrisisPlannerTests.WeatherRescueHarvestsAnEightyPercentCropButLeavesABelowThresholdCrop), RecoveryCrisisPlannerTests.WeatherRescueHarvestsAnEightyPercentCropButLeavesABelowThresholdCrop),
            (nameof(RecoveryCrisisPlannerTests.FreezerOutageHaulsSpoilingFoodOrEmitsColdStorageBlockerAlert), RecoveryCrisisPlannerTests.FreezerOutageHaulsSpoilingFoodOrEmitsColdStorageBlockerAlert),
            (nameof(RecoveryCrisisPlannerTests.FreezerWithValidColdStorageAndNoHaulersHasNoStorageBlocker), RecoveryCrisisPlannerTests.FreezerWithValidColdStorageAndNoHaulersHasNoStorageBlocker),
            (nameof(RecoveryCrisisPlannerTests.HigherPriorityWarmStockpileBlocksAnOtherwiseUsableColdBackup), RecoveryCrisisPlannerTests.HigherPriorityWarmStockpileBlocksAnOtherwiseUsableColdBackup),
            (nameof(RecoveryCrisisPlannerTests.ExposedItemWithoutValidStorageDestinationIsNotDispatched), RecoveryCrisisPlannerTests.ExposedItemWithoutValidStorageDestinationIsNotDispatched),
            (nameof(RecoveryCrisisPlannerTests.SingleWorkerIsNeverDoubleAssignedAcrossCrises), RecoveryCrisisPlannerTests.SingleWorkerIsNeverDoubleAssignedAcrossCrises),
            (nameof(AutomationPolicyTests.DefaultPolicyOnlyObserves), AutomationPolicyTests.DefaultPolicyOnlyObserves),
            (nameof(AutomationPolicyTests.CategoriesInheritGlobalMode), AutomationPolicyTests.CategoriesInheritGlobalMode),
            (nameof(AutomationPolicyTests.DisabledCategoryHasNoActions), AutomationPolicyTests.DisabledCategoryHasNoActions),
            (nameof(AutomationPolicyTests.ExplicitModesOverrideGlobalMode), AutomationPolicyTests.ExplicitModesOverrideGlobalMode),
            (nameof(WorkTraceBufferTests.WraparoundKeepsNewestEntriesFirst), WorkTraceBufferTests.WraparoundKeepsNewestEntriesFirst),
            (nameof(WorkTraceBufferTests.NonPositiveCapacityRetainsOneEntry), WorkTraceBufferTests.NonPositiveCapacityRetainsOneEntry),
            (nameof(WorkTraceBufferTests.ClearResetsOnlyThisBuffer), WorkTraceBufferTests.ClearResetsOnlyThisBuffer),
            (nameof(WorkSkillSummaryTests.WorkWithoutSkillsHasNoIndicator), WorkSkillSummaryTests.WorkWithoutSkillsHasNoIndicator),
            (nameof(WorkSkillSummaryTests.SingleSkillShowsItsLevelAndPassion), WorkSkillSummaryTests.SingleSkillShowsItsLevelAndPassion),
            (nameof(WorkSkillSummaryTests.MultipleSkillsRoundUpAtMidpointAndUseStrongestPassion), WorkSkillSummaryTests.MultipleSkillsRoundUpAtMidpointAndUseStrongestPassion),
            (nameof(PriorityLockStoreTests.CellLockProtectsOnlyItsPawnAndWorkType), PriorityLockStoreTests.CellLockProtectsOnlyItsPawnAndWorkType),
            (nameof(PriorityLockStoreTests.PawnLockProtectsAllCellsAndPreservesIndividualLocks), PriorityLockStoreTests.PawnLockProtectsAllCellsAndPreservesIndividualLocks),
            (nameof(PriorityLockStoreTests.TogglesReturnNewExplicitLockState), PriorityLockStoreTests.TogglesReturnNewExplicitLockState),
            (nameof(PriorityLockStoreTests.ImportRestoresLocksAndSkipsMalformedCells), PriorityLockStoreTests.ImportRestoresLocksAndSkipsMalformedCells),
            (nameof(BaselinePriorityOptimizerTests.ApproachingHarvestKeepsGrowingActiveWithoutIdleDemotion), BaselinePriorityOptimizerTests.ApproachingHarvestKeepsGrowingActiveWithoutIdleDemotion),
            (nameof(BaselinePriorityOptimizerTests.BestSpecialistReceivesTopPriorityOverLowSkillPawn), BaselinePriorityOptimizerTests.BestSpecialistReceivesTopPriorityOverLowSkillPawn),
            (nameof(BaselinePriorityOptimizerTests.CoverageInvariantAssignsBackupEvenWhenPawnHasHigherOtherSkill), BaselinePriorityOptimizerTests.CoverageInvariantAssignsBackupEvenWhenPawnHasHigherOtherSkill),
            (nameof(BaselinePriorityOptimizerTests.LockedIncapableDoctorLeavesCoverageForCapableBackup), BaselinePriorityOptimizerTests.LockedIncapableDoctorLeavesCoverageForCapableBackup),
            (nameof(BaselinePriorityOptimizerTests.HysteresisAndCooldownBlockMarginalPriorityThrashing), BaselinePriorityOptimizerTests.HysteresisAndCooldownBlockMarginalPriorityThrashing),
            (nameof(BaselinePriorityOptimizerTests.LockedCellsAndLockedPawnsProduceZeroProposals), BaselinePriorityOptimizerTests.LockedCellsAndLockedPawnsProduceZeroProposals),
            (nameof(BaselinePriorityOptimizerTests.DisabledWorkTypesAreNeverProposed), BaselinePriorityOptimizerTests.DisabledWorkTypesAreNeverProposed),
            (nameof(BillDemandEvaluatorTests.TargetDemandStopsAtThePauseThreshold), BillDemandEvaluatorTests.TargetDemandStopsAtThePauseThreshold),
            (nameof(BillDemandEvaluatorTests.PausedTargetDemandReturnsAtTheResumeThreshold), BillDemandEvaluatorTests.PausedTargetDemandReturnsAtTheResumeThreshold),
            (nameof(BillDemandEvaluatorTests.SharedCampfireDemandFollowsLiveRecipeRestrictions), BillDemandEvaluatorTests.SharedCampfireDemandFollowsLiveRecipeRestrictions),
            (nameof(BillDemandEvaluatorTests.UnrestrictedBillContributesToEachMatchingWorkType), BillDemandEvaluatorTests.UnrestrictedBillContributesToEachMatchingWorkType),
            (nameof(DispatchClaimCoordinatorTests.BleedingEmergencySupersedesOnlyUndispatchedFoodClaim), DispatchClaimCoordinatorTests.BleedingEmergencySupersedesOnlyUndispatchedFoodClaim),
            (nameof(DispatchClaimCoordinatorTests.BleedingEmergencySupersedesUndispatchedFuelClaim), DispatchClaimCoordinatorTests.BleedingEmergencySupersedesUndispatchedFuelClaim),
            (nameof(DispatchClaimCoordinatorTests.ClaimPreventsDuplicatePawnAssignmentToSameTarget), DispatchClaimCoordinatorTests.ClaimPreventsDuplicatePawnAssignmentToSameTarget),
            (nameof(DispatchClaimCoordinatorTests.ExpiredClaimReleasesTargetForFallbackPawn), DispatchClaimCoordinatorTests.ExpiredClaimReleasesTargetForFallbackPawn),
            (nameof(DispatchClaimCoordinatorTests.ActiveFuelClaimSurvivesProposalExpiryUntilJobEnds), DispatchClaimCoordinatorTests.ActiveFuelClaimSurvivesProposalExpiryUntilJobEnds),
            (nameof(DispatchClaimCoordinatorTests.SnoozedTargetBlocksImmediateReclaimUntilExpiry), DispatchClaimCoordinatorTests.SnoozedTargetBlocksImmediateReclaimUntilExpiry),
            (nameof(DispatchClaimCoordinatorTests.EmergencyPassDoesNotDispatchOrdinaryClaim), DispatchClaimCoordinatorTests.EmergencyPassDoesNotDispatchOrdinaryClaim),
            (nameof(DispatchClaimCoordinatorTests.InterruptPolicyBlocksPlayerForcedDraftedQueuedAndCriticalNeeds), DispatchClaimCoordinatorTests.InterruptPolicyBlocksPlayerForcedDraftedQueuedAndCriticalNeeds),
            (nameof(DispatchClaimCoordinatorTests.InterruptPolicyAllowsResumableJobForCriticalClaimAfterCooldown), DispatchClaimCoordinatorTests.InterruptPolicyAllowsResumableJobForCriticalClaimAfterCooldown),
            (nameof(DispatchClaimCoordinatorTests.ManualStopBlocksMatchingActiveTreatmentAndAllowsMatchingOrdinaryJob), DispatchClaimCoordinatorTests.ManualStopBlocksMatchingActiveTreatmentAndAllowsMatchingOrdinaryJob),
            (nameof(DispatchClaimCoordinatorTests.UnreadyReplacementPreservesInterruptCooldown), DispatchClaimCoordinatorTests.UnreadyReplacementPreservesInterruptCooldown),
            (nameof(DispatchClaimCoordinatorTests.MissingLivePassMembershipReleasesClaimWithoutSnoozing), DispatchClaimCoordinatorTests.MissingLivePassMembershipReleasesClaimWithoutSnoozing),
            (nameof(MedicalTriagePlannerTests.NearbyBackupDoctorSelectedWhenDistantSpecialistCannotArriveInTime), MedicalTriagePlannerTests.NearbyBackupDoctorSelectedWhenDistantSpecialistCannotArriveInTime),
            (nameof(MedicalTriagePlannerTests.TwoDoctorsAreNeverAssignedToSamePatient), MedicalTriagePlannerTests.TwoDoctorsAreNeverAssignedToSamePatient),
            (nameof(MedicalTriagePlannerTests.SpecialistPreferredWhenBothDoctorsCanArriveWithSafeSlack), MedicalTriagePlannerTests.SpecialistPreferredWhenBothDoctorsCanArriveWithSafeSlack),
            (nameof(MedicalTriagePlannerTests.PositiveSlackCoverageTakesPrecedenceOverSpecialistQuality), MedicalTriagePlannerTests.PositiveSlackCoverageTakesPrecedenceOverSpecialistQuality),
            (nameof(MedicalTriagePlannerTests.TwoPatientsUseRestedMatchingBeforeWakingLowRestDoctor), MedicalTriagePlannerTests.TwoPatientsUseRestedMatchingBeforeWakingLowRestDoctor),
            (nameof(MedicalTriagePlannerTests.SingleSlotGoesToPatientWithLessSlackDespiteLaterDeath), MedicalTriagePlannerTests.SingleSlotGoesToPatientWithLessSlackDespiteLaterDeath),
            (nameof(MedicalTriagePlannerTests.SingleSlotGoesToUrgentPatientWhoNeedsLowRestSleeper), MedicalTriagePlannerTests.SingleSlotGoesToUrgentPatientWhoNeedsLowRestSleeper),
            (nameof(MedicalTriagePlannerTests.DownedDoctorReleasesOnlySlotForBackupInSameCycle), MedicalTriagePlannerTests.DownedDoctorReleasesOnlySlotForBackupInSameCycle),
            (nameof(MedicalTriagePlannerTests.DownedPatientOutsideBedGetsRescueFirstThenDirectTendAfterBedDelivery), MedicalTriagePlannerTests.DownedPatientOutsideBedGetsRescueFirstThenDirectTendAfterBedDelivery),
            (nameof(MedicalTriagePlannerTests.SelfTendBlockedWhenPatientDisallowsSelfTend), MedicalTriagePlannerTests.SelfTendBlockedWhenPatientDisallowsSelfTend),
            (nameof(MedicalTriagePlannerTests.EmergencyDoctorCapLimitsNewAssignmentsWithoutBlockingExistingCare), MedicalTriagePlannerTests.EmergencyDoctorCapLimitsNewAssignmentsWithoutBlockingExistingCare),
            (nameof(FuelPowerForecasterTests.SingleDayBurnForecastSubtractsOnboardFuelAndAppliesRain), FuelPowerForecasterTests.SingleDayBurnForecastSubtractsOnboardFuelAndAppliesRain),
            (nameof(FuelPowerForecasterTests.EarliestThreatenedConsumerReceivesAvailableStockFirstWithoutDoubleCounting), FuelPowerForecasterTests.EarliestThreatenedConsumerReceivesAvailableStockFirstWithoutDoubleCounting),
            (nameof(FuelPowerForecasterTests.HospitalGeneratorSuppressedWhenAlternatePowerAndBatteriesCoverLoad), FuelPowerForecasterTests.HospitalGeneratorSuppressedWhenAlternatePowerAndBatteriesCoverLoad),
            (nameof(FuelPowerForecasterTests.HospitalTorchOrSoleGeneratorEscalatesAsCriticalThreat), FuelPowerForecasterTests.HospitalTorchOrSoleGeneratorEscalatesAsCriticalThreat),
            (nameof(FuelPowerForecasterTests.FlickedOffGeneratorIsIgnoredForOptimalPowerCoexistence), FuelPowerForecasterTests.FlickedOffGeneratorIsIgnoredForOptimalPowerCoexistence),
            (nameof(FuelPowerForecasterTests.IntermittentStoveUsesDutyCycleInsteadOfFullContinuousBurn), FuelPowerForecasterTests.IntermittentStoveUsesDutyCycleInsteadOfFullContinuousBurn),
            (nameof(FuelPowerForecasterTests.StaggeredGeneratorLossesShareOneBatteryReserve), FuelPowerForecasterTests.StaggeredGeneratorLossesShareOneBatteryReserve),
            (nameof(FuelPowerForecasterTests.ExistingDeficitDrainsBatteryBeforeGeneratorDepletes), FuelPowerForecasterTests.ExistingDeficitDrainsBatteryBeforeGeneratorDepletes),
            (nameof(FuelPowerForecasterTests.EmptyGeneratorDoesNotSubtractAnotherGeneratorsOutput), FuelPowerForecasterTests.EmptyGeneratorDoesNotSubtractAnotherGeneratorsOutput),
            (nameof(FuelPowerForecasterTests.EmptySoleSourceIsCriticalWhenBatteryCannotCoverExistingDeficit), FuelPowerForecasterTests.EmptySoleSourceIsCriticalWhenBatteryCannotCoverExistingDeficit),
            (nameof(FuelPowerForecasterTests.DryTorchesCannotShareOneWholeFuelItem), FuelPowerForecasterTests.DryTorchesCannotShareOneWholeFuelItem),
            (nameof(FuelPowerForecasterTests.FuelPerItemConvertsReserveDemandBeforeRounding), FuelPowerForecasterTests.FuelPerItemConvertsReserveDemandBeforeRounding),
            (nameof(FuelPowerForecasterTests.ExactHorizonFuelIsRoutineEvenWhenReadyToRefuel), FuelPowerForecasterTests.ExactHorizonFuelIsRoutineEvenWhenReadyToRefuel),
            (nameof(FuelPowerForecasterTests.SubHorizonFuelIsHighOnlyWhenStockCannotCoverTheDeficit), FuelPowerForecasterTests.SubHorizonFuelIsHighOnlyWhenStockCannotCoverTheDeficit),
            (nameof(FuelPowerForecasterTests.BrokenGeneratorStillNeedsFuelButRefuelingCannotRestorePower), FuelPowerForecasterTests.BrokenGeneratorStillNeedsFuelButRefuelingCannotRestorePower),
            (nameof(FoodSupplyChainPlannerTests.RawFoodAvailablePrioritizesCookingWithoutUnnecessaryHunting), FoodSupplyChainPlannerTests.RawFoodAvailablePrioritizesCookingWithoutUnnecessaryHunting),
            (nameof(FoodSupplyChainPlannerTests.LowRawFoodCoordinatesHuntButcherAndCookWithoutDoubleCounting), FoodSupplyChainPlannerTests.LowRawFoodCoordinatesHuntButcherAndCookWithoutDoubleCounting),
            (nameof(FoodSupplyChainPlannerTests.BlockedCookingBillEmitsActionableAlert), FoodSupplyChainPlannerTests.BlockedCookingBillEmitsActionableAlert),
            (nameof(FoodSupplyChainPlannerTests.ZeroMarkedPreyEmitsBlockerAlertWithoutAutoDesignatingByDefault), FoodSupplyChainPlannerTests.ZeroMarkedPreyEmitsBlockerAlertWithoutAutoDesignatingByDefault),
            (nameof(FoodSupplyChainPlannerTests.OptInAutoDesignateHuntSelectsOnlySafeNonRetaliatoryPrey), FoodSupplyChainPlannerTests.OptInAutoDesignateHuntSelectsOnlySafeNonRetaliatoryPrey),
            (nameof(FoodSupplyChainPlannerTests.OptimalHuntingActiveDefersMarkedHuntExecutionWhileKeepingCookAndButcher), FoodSupplyChainPlannerTests.OptimalHuntingActiveDefersMarkedHuntExecutionWhileKeepingCookAndButcher),
            (nameof(FoodSupplyChainPlannerTests.UnfueledStoveElevatesStoveRefuelBeforeStarvation), FoodSupplyChainPlannerTests.UnfueledStoveElevatesStoveRefuelBeforeStarvation),
            (nameof(FoodSupplyChainPlannerTests.DisallowedMealsStillTriggerShortage), FoodSupplyChainPlannerTests.DisallowedMealsStillTriggerShortage),
            (nameof(FoodSupplyChainPlannerTests.MixedDietsShareStacksWithoutDoubleSpending), FoodSupplyChainPlannerTests.MixedDietsShareStacksWithoutDoubleSpending),
            (nameof(FoodSupplyChainPlannerTests.ActiveBillsThatExcludeAvailableIngredientsEmitBlockers), FoodSupplyChainPlannerTests.ActiveBillsThatExcludeAvailableIngredientsEmitBlockers),
            (nameof(FoodSupplyChainPlannerTests.MarkedPreyWithoutAnEligibleHunterBlocksNewDesignations), FoodSupplyChainPlannerTests.MarkedPreyWithoutAnEligibleHunterBlocksNewDesignations),
            (nameof(FoodSupplyChainPlannerTests.InProgressHuntCountsWithoutASecondHunter), FoodSupplyChainPlannerTests.InProgressHuntCountsWithoutASecondHunter),
            (nameof(FoodSupplyChainPlannerTests.PartiallyCoveredHuntingGapAsksForMoreMarkedPrey), FoodSupplyChainPlannerTests.PartiallyCoveredHuntingGapAsksForMoreMarkedPrey),
            (nameof(FoodSupplyChainPlannerTests.NearMatureOutdoorCropForecastSurvivesMidnight), FoodSupplyChainPlannerTests.NearMatureOutdoorCropForecastSurvivesMidnight),
            (nameof(FoodSupplyChainPlannerTests.CookingLeavesTheOnlyHunterAvailableForParallelWork), FoodSupplyChainPlannerTests.CookingLeavesTheOnlyHunterAvailableForParallelWork),
            (nameof(FuelSupplyChainPlannerTests.HighCampfireShortageDoesNotAutoDesignateTrees), FuelSupplyChainPlannerTests.HighCampfireShortageDoesNotAutoDesignateTrees),
            (nameof(FuelSupplyChainPlannerTests.ZeroUsableWoodFallsThroughToTreesOrBlocker), FuelSupplyChainPlannerTests.ZeroUsableWoodFallsThroughToTreesOrBlocker),
            (nameof(FuelSupplyChainPlannerTests.FullRefillDebitsSharedStockBeforeSecondGenerator), FuelSupplyChainPlannerTests.FullRefillDebitsSharedStockBeforeSecondGenerator),
            (nameof(FuelSupplyChainPlannerTests.RefuelAndRefineriesShareWoodBudget), FuelSupplyChainPlannerTests.RefuelAndRefineriesShareWoodBudget),
            (nameof(FuelSupplyChainPlannerTests.SplitStacksCoverRefillWithoutStartingTreeWork), FuelSupplyChainPlannerTests.SplitStacksCoverRefillWithoutStartingTreeWork),
            (nameof(FuelSupplyChainPlannerTests.DisjointAllowedAreasRequireTreesOrBlocker), FuelSupplyChainPlannerTests.DisjointAllowedAreasRequireTreesOrBlocker),
            (nameof(FuelSupplyChainPlannerTests.LostStackBlocksPreviouslyAffordableRefineryBill), FuelSupplyChainPlannerTests.LostStackBlocksPreviouslyAffordableRefineryBill),
            (nameof(FuelSupplyChainPlannerTests.NextRefreshCreditsRunningBatchAndRefuel), FuelSupplyChainPlannerTests.NextRefreshCreditsRunningBatchAndRefuel),
            (nameof(FuelSupplyChainPlannerTests.OrganicBillsRespectSharedColonistFoodReserve), FuelSupplyChainPlannerTests.OrganicBillsRespectSharedColonistFoodReserve),
            (nameof(FuelSupplyChainPlannerTests.SurplusTreeYieldCoversNextConsumer), FuelSupplyChainPlannerTests.SurplusTreeYieldCoversNextConsumer),
            (nameof(FuelSupplyChainPlannerTests.SurplusRefineryOutputCoversNextConsumer), FuelSupplyChainPlannerTests.SurplusRefineryOutputCoversNextConsumer),
            (nameof(FuelSupplyChainPlannerTests.InaccessibleMarkedTreeDoesNotCoverShortage), FuelSupplyChainPlannerTests.InaccessibleMarkedTreeDoesNotCoverShortage),
            (nameof(FuelSupplyChainPlannerTests.RefineryCannotBorrowWorkerOrIngredientsFromAnotherBill), FuelSupplyChainPlannerTests.RefineryCannotBorrowWorkerOrIngredientsFromAnotherBill),
            (nameof(FuelSupplyChainPlannerTests.AvailableWoodSchedulesDirectRefuelWithoutCuttingTrees), FuelSupplyChainPlannerTests.AvailableWoodSchedulesDirectRefuelWithoutCuttingTrees),
            (nameof(FuelSupplyChainPlannerTests.ShortfallCutsMinimalMarkedTreesNeededForHospitalGenerator), FuelSupplyChainPlannerTests.ShortfallCutsMinimalMarkedTreesNeededForHospitalGenerator),
            (nameof(FuelSupplyChainPlannerTests.ZeroMarkedTreesEmitsBlockerAlertWithoutAutoDesignatingByDefault), FuelSupplyChainPlannerTests.ZeroMarkedTreesEmitsBlockerAlertWithoutAutoDesignatingByDefault),
            (nameof(FuelSupplyChainPlannerTests.OptInAutoDesignateTreesSelectsOnlyMinimalMatureTrees), FuelSupplyChainPlannerTests.OptInAutoDesignateTreesSelectsOnlyMinimalMatureTrees),
            (nameof(FuelSupplyChainPlannerTests.ChemfuelShortfallSchedulesRefineryBatchOrEmitsUnpoweredBlockerAlert), FuelSupplyChainPlannerTests.ChemfuelShortfallSchedulesRefineryBatchOrEmitsUnpoweredBlockerAlert),
            (nameof(FuelSupplyChainPlannerTests.DisabledAutoRefuelEmitsWarningWithoutBypassingPlayerSetting), FuelSupplyChainPlannerTests.DisabledAutoRefuelEmitsWarningWithoutBypassingPlayerSetting)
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
