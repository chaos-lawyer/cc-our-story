using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SharedPlanId",
                table: "WeddingPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "shared_plans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    TargetDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    AnniversaryId = table.Column<int>(type: "INTEGER", nullable: true),
                    Archived = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shared_plans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_shared_plans_anniversaries_AnniversaryId",
                        column: x => x.AnniversaryId,
                        principalTable: "anniversaries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_shared_plans_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WeddingPlans_SharedPlanId",
                table: "WeddingPlans",
                column: "SharedPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_shared_plans_AnniversaryId",
                table: "shared_plans",
                column: "AnniversaryId");

            migrationBuilder.CreateIndex(
                name: "IX_shared_plans_RelationshipId_AnniversaryId",
                table: "shared_plans",
                columns: new[] { "RelationshipId", "AnniversaryId" },
                unique: true);

            // 只迁移已有事项的日子。以前从备婚页创建的日子属于“约定”(7)，
            // 旅行(5)、结婚纪念(9)按原分类处理。无归属的事项保留在原表。
            migrationBuilder.Sql("""
                INSERT INTO shared_plans (RelationshipId, Kind, Title, TargetDate, AnniversaryId, Archived, Version)
                SELECT DISTINCT u.CoupleRelationshipId,
                    CASE WHEN a.Kind IN (7, 9) THEN 'wedding' WHEN a.Kind = 5 THEN 'travel' ELSE 'custom' END,
                    a.Title, a.AnniversaryDate, a.Id, 0, 0
                FROM WeddingPlans w
                JOIN users u ON u.Id = w.AuthorId
                JOIN anniversaries a ON a.Id = w.AnniversaryId
                WHERE u.CoupleRelationshipId IS NOT NULL;

                UPDATE WeddingPlans
                SET SharedPlanId = (
                    SELECT p.Id FROM shared_plans p
                    JOIN users u ON u.CoupleRelationshipId = p.RelationshipId
                    WHERE u.Id = WeddingPlans.AuthorId AND p.AnniversaryId = WeddingPlans.AnniversaryId
                )
                WHERE AnniversaryId IS NOT NULL;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_WeddingPlans_shared_plans_SharedPlanId",
                table: "WeddingPlans",
                column: "SharedPlanId",
                principalTable: "shared_plans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // SQLite 重建子表前可能先删父表，先断开引用以免删掉原有事项。
            migrationBuilder.Sql("UPDATE WeddingPlans SET SharedPlanId = NULL;");

            migrationBuilder.DropForeignKey(
                name: "FK_WeddingPlans_shared_plans_SharedPlanId",
                table: "WeddingPlans");

            migrationBuilder.DropTable(
                name: "shared_plans");

            migrationBuilder.DropIndex(
                name: "IX_WeddingPlans_SharedPlanId",
                table: "WeddingPlans");

            migrationBuilder.DropColumn(
                name: "SharedPlanId",
                table: "WeddingPlans");
        }
    }
}
