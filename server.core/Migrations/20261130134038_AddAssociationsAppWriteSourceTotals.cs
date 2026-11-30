using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace server.core.Migrations
{
    /// <inheritdoc />
    public partial class AddAssociationsAppWriteSourceTotals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "SourceAssociationFteTotal",
                schema: "app",
                table: "AssociationsAppWrite",
                type: "decimal(19,6)",
                precision: 19,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SourceAssociationTotal",
                schema: "app",
                table: "AssociationsAppWrite",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SourceExpenseFteTotal",
                schema: "app",
                table: "AssociationsAppWrite",
                type: "decimal(19,6)",
                precision: 19,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SourceExpenseTotal",
                schema: "app",
                table: "AssociationsAppWrite",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceAssociationFteTotal",
                schema: "app",
                table: "AssociationsAppWrite");

            migrationBuilder.DropColumn(
                name: "SourceAssociationTotal",
                schema: "app",
                table: "AssociationsAppWrite");

            migrationBuilder.DropColumn(
                name: "SourceExpenseFteTotal",
                schema: "app",
                table: "AssociationsAppWrite");

            migrationBuilder.DropColumn(
                name: "SourceExpenseTotal",
                schema: "app",
                table: "AssociationsAppWrite");
        }
    }
}
