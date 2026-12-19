namespace OptimalWork.Core;

public sealed record WorkPriorityProposal(
    int PawnId,
    string PawnName,
    string WorkTypeDefName,
    string WorkTypeLabel,
    int CurrentPriority,
    int ProposedPriority,
    string Reason);
