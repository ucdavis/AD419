using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace server.core.Migrations
{
    /// <inheritdoc />
    public partial class AddAssociationsAppWrite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AssociationsAppWrite",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WorkflowRunId = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Succeeded = table.Column<bool>(type: "bit", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ByEntraId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ByEmail = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    OrgRFinancialDepartmentRows = table.Column<int>(type: "int", nullable: false),
                    ProjectRows = table.Column<int>(type: "int", nullable: false),
                    ProjXOrgRRows = table.Column<int>(type: "int", nullable: false),
                    ExpenseRows = table.Column<int>(type: "int", nullable: false),
                    AssociationRows = table.Column<int>(type: "int", nullable: false),
                    ExpenseTotal = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    ExpenseFteTotal = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    AssociationTotal = table.Column<decimal>(type: "decimal(19,4)", precision: 19, scale: 4, nullable: false),
                    AssociationFteTotal = table.Column<decimal>(type: "decimal(19,6)", precision: 19, scale: 6, nullable: false),
                    ManualAssociationsDiscarded = table.Column<int>(type: "int", nullable: false),
                    Truncations = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssociationsAppWrite", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssociationsAppWrite_WorkflowRun_WorkflowRunId",
                        column: x => x.WorkflowRunId,
                        principalSchema: "app",
                        principalTable: "WorkflowRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssociationsAppWrite_WorkflowRunId_Succeeded",
                schema: "app",
                table: "AssociationsAppWrite",
                columns: new[] { "WorkflowRunId", "Succeeded" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssociationsAppWrite",
                schema: "app");
        }
    }
}
