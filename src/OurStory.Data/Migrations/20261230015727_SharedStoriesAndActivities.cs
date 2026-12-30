using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedStoriesAndActivities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "checklist_moments",
                columns: table => new
                {
                    ChecklistItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    MomentId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_moments", x => new { x.ChecklistItemId, x.MomentId });
                    table.ForeignKey(
                        name: "FK_checklist_moments_checklist_items_ChecklistItemId",
                        column: x => x.ChecklistItemId,
                        principalTable: "checklist_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_moments_moments_MomentId",
                        column: x => x.MomentId,
                        principalTable: "moments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "couple_habits",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Period = table.Column<int>(type: "INTEGER", nullable: false),
                    Target = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_couple_habits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_couple_habits_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "story_collections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedById = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    IsTrip = table.Column<bool>(type: "INTEGER", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_collections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_story_collections_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_collections_users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "weekend_rounds",
                columns: table => new
                {
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Saturday = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    BoyId = table.Column<int>(type: "INTEGER", nullable: false),
                    GirlId = table.Column<int>(type: "INTEGER", nullable: false),
                    BoyChoices = table.Column<int>(type: "INTEGER", nullable: false),
                    GirlChoices = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    ShopItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    ChecklistItemId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_weekend_rounds", x => new { x.RelationshipId, x.Saturday });
                    table.ForeignKey(
                        name: "FK_weekend_rounds_checklist_items_ChecklistItemId",
                        column: x => x.ChecklistItemId,
                        principalTable: "checklist_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_weekend_rounds_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_weekend_rounds_shop_items_ShopItemId",
                        column: x => x.ShopItemId,
                        principalTable: "shop_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "habit_marks",
                columns: table => new
                {
                    HabitId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Day = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_habit_marks", x => new { x.HabitId, x.Day, x.UserId });
                    table.ForeignKey(
                        name: "FK_habit_marks_couple_habits_HabitId",
                        column: x => x.HabitId,
                        principalTable: "couple_habits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_habit_marks_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "habit_pauses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    HabitId = table.Column<int>(type: "INTEGER", nullable: false),
                    From = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ResumedOn = table.Column<DateOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_habit_pauses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_habit_pauses_couple_habits_HabitId",
                        column: x => x.HabitId,
                        principalTable: "couple_habits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "story_selections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CollectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    MomentId = table.Column<int>(type: "INTEGER", nullable: true),
                    Photo = table.Column<string>(type: "TEXT", nullable: false),
                    ChecklistItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnniversaryId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_selections", x => x.Id);
                    table.CheckConstraint("CK_story_source", "(MomentId IS NOT NULL) + (ChecklistItemId IS NOT NULL) + (AnniversaryId IS NOT NULL) = 1 AND (Photo = '' OR MomentId IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_story_selections_anniversaries_AnniversaryId",
                        column: x => x.AnniversaryId,
                        principalTable: "anniversaries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_selections_checklist_items_ChecklistItemId",
                        column: x => x.ChecklistItemId,
                        principalTable: "checklist_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_selections_moments_MomentId",
                        column: x => x.MomentId,
                        principalTable: "moments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_selections_story_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "story_collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "synology_video_references",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CollectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    BindingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceKey = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProtectedVideo = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_synology_video_references", x => x.Id);
                    table.ForeignKey(
                        name: "FK_synology_video_references_story_collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "story_collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_synology_video_references_synology_bindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "synology_bindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_checklist_moments_MomentId",
                table: "checklist_moments",
                column: "MomentId");

            migrationBuilder.CreateIndex(
                name: "IX_couple_habits_RelationshipId",
                table: "couple_habits",
                column: "RelationshipId");

            migrationBuilder.CreateIndex(
                name: "IX_habit_marks_UserId",
                table: "habit_marks",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_habit_pauses_HabitId_From",
                table: "habit_pauses",
                columns: new[] { "HabitId", "From" });

            migrationBuilder.CreateIndex(
                name: "IX_story_collections_CreatedById",
                table: "story_collections",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_story_collections_RelationshipId",
                table: "story_collections",
                column: "RelationshipId");

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_AnniversaryId",
                table: "story_selections",
                column: "AnniversaryId");

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_ChecklistItemId",
                table: "story_selections",
                column: "ChecklistItemId");

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_CollectionId_AnniversaryId",
                table: "story_selections",
                columns: new[] { "CollectionId", "AnniversaryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_CollectionId_ChecklistItemId",
                table: "story_selections",
                columns: new[] { "CollectionId", "ChecklistItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_CollectionId_MomentId_Photo",
                table: "story_selections",
                columns: new[] { "CollectionId", "MomentId", "Photo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_story_selections_MomentId",
                table: "story_selections",
                column: "MomentId");

            migrationBuilder.CreateIndex(
                name: "IX_synology_video_references_BindingId",
                table: "synology_video_references",
                column: "BindingId");

            migrationBuilder.CreateIndex(
                name: "IX_synology_video_references_CollectionId_BindingId_SourceKey",
                table: "synology_video_references",
                columns: new[] { "CollectionId", "BindingId", "SourceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_weekend_rounds_ChecklistItemId",
                table: "weekend_rounds",
                column: "ChecklistItemId");

            migrationBuilder.CreateIndex(
                name: "IX_weekend_rounds_ShopItemId",
                table: "weekend_rounds",
                column: "ShopItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "checklist_moments");

            migrationBuilder.DropTable(
                name: "habit_marks");

            migrationBuilder.DropTable(
                name: "habit_pauses");

            migrationBuilder.DropTable(
                name: "story_selections");

            migrationBuilder.DropTable(
                name: "synology_video_references");

            migrationBuilder.DropTable(
                name: "weekend_rounds");

            migrationBuilder.DropTable(
                name: "couple_habits");

            migrationBuilder.DropTable(
                name: "story_collections");
        }
    }
}
