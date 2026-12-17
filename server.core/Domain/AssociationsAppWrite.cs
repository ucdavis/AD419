using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Server.Core.Domain;

public static class AssociationsAppWriteKind
{
    /// <summary>Confirming the Auto-Associations stage.</summary>
    public const string Confirm = "Confirm";

    /// <summary>"Reset to auto-associations" on the Manual Associations stage.</summary>
    public const string Reset = "Reset";
}

/// <summary>
/// One attempted write of a cycle's data to the Associations app (AD419
/// Next) database, with the counts and totals that were verified there. A
/// run's first successful row is also what marks the Associations app as
/// holding this cycle's data rather than last year's.
/// </summary>
[Index(nameof(WorkflowRunId), nameof(Succeeded))]
public class AssociationsAppWrite
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int WorkflowRunId { get; set; }

    public WorkflowRun WorkflowRun { get; set; } = null!;

    [Required]
    [MaxLength(16)]
    public string Kind { get; set; } = AssociationsAppWriteKind.Confirm;

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public bool Succeeded { get; set; }

    [MaxLength(2000)]
    public string? Error { get; set; }

    public Guid? ByEntraId { get; set; }

    [MaxLength(200)]
    public string? ByName { get; set; }

    [MaxLength(320)]
    public string? ByEmail { get; set; }

    public int OrgRFinancialDepartmentRows { get; set; }

    public int ProjectRows { get; set; }

    public int ProjXOrgRRows { get; set; }

    public int ExpenseRows { get; set; }

    public int AssociationRows { get; set; }

    [Precision(19, 4)]
    public decimal ExpenseTotal { get; set; }

    [Precision(19, 6)]
    public decimal ExpenseFteTotal { get; set; }

    [Precision(19, 4)]
    public decimal AssociationTotal { get; set; }

    [Precision(19, 6)]
    public decimal AssociationFteTotal { get; set; }

    // The same four totals as read from staging, before values were rounded
    // to the Associations app's column scales. A difference from the written
    // totals is the rounding.
    [Precision(19, 4)]
    public decimal SourceExpenseTotal { get; set; }

    [Precision(19, 6)]
    public decimal SourceExpenseFteTotal { get; set; }

    [Precision(19, 4)]
    public decimal SourceAssociationTotal { get; set; }

    [Precision(19, 6)]
    public decimal SourceAssociationFteTotal { get; set; }

    // The projects under $100 the write left out and locked their expenses
    // against, as JSON: AE project number to accessions. The pull splits the
    // locked expenses over these, so a rebuild after the write cannot change
    // where they go. Null on writes made before it was recorded.
    public string? Under100Projects { get; set; }

    /// <summary>Manual associations that were in the Associations app and were replaced by this write.</summary>
    public int ManualAssociationsDiscarded { get; set; }

    /// <summary>JSON object of "Table.Column" to the number of values cut to fit the Associations app column.</summary>
    [MaxLength(2000)]
    public string? Truncations { get; set; }
}
