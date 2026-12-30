using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChecklistPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "checklist_plans",
                columns: table => new
                {
                    ChecklistItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    SharedPlanId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_plans", x => x.ChecklistItemId);
                    table.ForeignKey(
                        name: "FK_checklist_plans_checklist_items_ChecklistItemId",
                        column: x => x.ChecklistItemId,
                        principalTable: "checklist_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_plans_shared_plans_SharedPlanId",
                        column: x => x.SharedPlanId,
                        principalTable: "shared_plans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_checklist_plans_SharedPlanId",
                table: "checklist_plans",
                column: "SharedPlanId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "checklist_plans");
        }
    }
}
