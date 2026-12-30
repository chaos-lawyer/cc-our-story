using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class CoupleFollowUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_shared_plans_RelationshipId_AnniversaryId",
                table: "shared_plans");

            migrationBuilder.AddColumn<int>(
                name: "SharedPlanId",
                table: "story_collections",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AnniversaryOrdinal",
                table: "shared_plans",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ReplyLater",
                table: "LoveNotes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ReviewerId",
                table: "FamilyAlbums",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShareDays",
                table: "FamilyAlbums",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_story_collections_SharedPlanId",
                table: "story_collections",
                column: "SharedPlanId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_shared_plans_RelationshipId_AnniversaryId_AnniversaryOrdinal",
                table: "shared_plans",
                columns: new[] { "RelationshipId", "AnniversaryId", "AnniversaryOrdinal" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_story_collections_shared_plans_SharedPlanId",
                table: "story_collections",
                column: "SharedPlanId",
                principalTable: "shared_plans",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 旧版同一纪念日只能有一个计划。解除新周年的关联，保留其目标日、分工与历史内容。
            migrationBuilder.Sql("UPDATE WeddingPlans SET AnniversaryId = NULL WHERE SharedPlanId IN (SELECT Id FROM shared_plans WHERE AnniversaryOrdinal <> 0)");
            migrationBuilder.Sql("UPDATE shared_plans SET AnniversaryId = NULL WHERE AnniversaryOrdinal <> 0");

            migrationBuilder.DropForeignKey(
                name: "FK_story_collections_shared_plans_SharedPlanId",
                table: "story_collections");

            migrationBuilder.DropIndex(
                name: "IX_story_collections_SharedPlanId",
                table: "story_collections");

            migrationBuilder.DropIndex(
                name: "IX_shared_plans_RelationshipId_AnniversaryId_AnniversaryOrdinal",
                table: "shared_plans");

            migrationBuilder.DropColumn(
                name: "SharedPlanId",
                table: "story_collections");

            migrationBuilder.DropColumn(
                name: "AnniversaryOrdinal",
                table: "shared_plans");

            migrationBuilder.DropColumn(
                name: "ReplyLater",
                table: "LoveNotes");

            migrationBuilder.DropColumn(
                name: "ReviewerId",
                table: "FamilyAlbums");

            migrationBuilder.DropColumn(
                name: "ShareDays",
                table: "FamilyAlbums");

            migrationBuilder.CreateIndex(
                name: "IX_shared_plans_RelationshipId_AnniversaryId",
                table: "shared_plans",
                columns: new[] { "RelationshipId", "AnniversaryId" },
                unique: true);
        }
    }
}
