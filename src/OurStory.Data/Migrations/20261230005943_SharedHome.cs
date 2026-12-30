using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedHome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_cycle_records_RelationshipId",
                table: "cycle_records");

            migrationBuilder.DropIndex(
                name: "IX_affinity_daily_questions_Day",
                table: "affinity_daily_questions");

            migrationBuilder.DropIndex(
                name: "IX_affinity_daily_questions_QuestionId",
                table: "affinity_daily_questions");

            migrationBuilder.AddColumn<DateOnly>(
                name: "AgreedDate",
                table: "shop_items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DateProposal",
                table: "shop_items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedById",
                table: "shop_items",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "shop_items",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PairedMomentId",
                table: "moments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "cycle_records",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Visibility",
                table: "cycle_records",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CareReply",
                table: "cycle_daily_logs",
                type: "TEXT",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CareRequest",
                table: "cycle_daily_logs",
                type: "TEXT",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "cycle_daily_logs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Visibility",
                table: "cycle_daily_logs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "OpenOn",
                table: "affinity_questions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeferred",
                table: "affinity_daily_questions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsInvitation",
                table: "affinity_daily_questions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "cycle_preferences",
                columns: table => new
                {
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShowHomeStatus = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConsentScope = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cycle_preferences", x => new { x.RelationshipId, x.UserId });
                    table.ForeignKey(
                        name: "FK_cycle_preferences_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_cycle_preferences_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FamilyAlbums",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatorId = table.Column<int>(type: "INTEGER", nullable: false),
                    ApprovedBy = table.Column<int>(type: "INTEGER", nullable: true),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Expires = table.Column<long>(type: "INTEGER", nullable: false),
                    ShareKey = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FamilyAlbums", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LoveNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SenderId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecipientId = table.Column<int>(type: "INTEGER", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    OpenOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    AutoSend = table.Column<bool>(type: "INTEGER", nullable: false),
                    SentAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Seen = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReplyTo = table.Column<Guid>(type: "TEXT", nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoveNotes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PhotoCaptions",
                columns: table => new
                {
                    AuthorId = table.Column<int>(type: "INTEGER", nullable: false),
                    Photo = table.Column<string>(type: "TEXT", nullable: false),
                    Caption = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhotoCaptions", x => new { x.AuthorId, x.Photo });
                });

            migrationBuilder.CreateTable(
                name: "WeddingPlans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AuthorId = table.Column<int>(type: "INTEGER", nullable: false),
                    AnniversaryId = table.Column<int>(type: "INTEGER", nullable: true),
                    AssignedTo = table.Column<int>(type: "INTEGER", nullable: true),
                    Due = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Memo = table.Column<string>(type: "TEXT", nullable: false),
                    Done = table.Column<bool>(type: "INTEGER", nullable: false),
                    RemindWeek = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDecision = table.Column<bool>(type: "INTEGER", nullable: false),
                    OptionA = table.Column<string>(type: "TEXT", nullable: false),
                    OptionB = table.Column<string>(type: "TEXT", nullable: false),
                    PhotoA = table.Column<string>(type: "TEXT", nullable: true),
                    PhotoB = table.Column<string>(type: "TEXT", nullable: true),
                    BoyChoice = table.Column<string>(type: "TEXT", nullable: true),
                    GirlChoice = table.Column<string>(type: "TEXT", nullable: true),
                    BoyReason = table.Column<string>(type: "TEXT", nullable: false),
                    GirlReason = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeddingPlans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WeddingPlans_anniversaries_AnniversaryId",
                        column: x => x.AnniversaryId,
                        principalTable: "anniversaries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "YearMemories",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Words = table.Column<string>(type: "TEXT", nullable: false),
                    Photo = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YearMemories", x => new { x.UserId, x.Year });
                });

            migrationBuilder.CreateTable(
                name: "FamilyPrints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlbumId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FamilyPrints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FamilyPrints_FamilyAlbums_AlbumId",
                        column: x => x.AlbumId,
                        principalTable: "FamilyAlbums",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_moments_PairedMomentId",
                table: "moments",
                column: "PairedMomentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cycle_records_RelationshipId",
                table: "cycle_records",
                column: "RelationshipId",
                unique: true,
                filter: "\"EndDate\" IS NULL AND \"Visibility\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_cycle_records_RelationshipId_CreatedByUserId",
                table: "cycle_records",
                columns: new[] { "RelationshipId", "CreatedByUserId" },
                unique: true,
                filter: "\"EndDate\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_affinity_daily_questions_Day",
                table: "affinity_daily_questions",
                column: "Day",
                unique: true,
                filter: "\"IsInvitation\" = 0 AND \"IsDeferred\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_affinity_daily_questions_QuestionId",
                table: "affinity_daily_questions",
                column: "QuestionId",
                unique: true,
                filter: "\"IsInvitation\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_cycle_preferences_UserId",
                table: "cycle_preferences",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyAlbums_ShareKey",
                table: "FamilyAlbums",
                column: "ShareKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FamilyPrints_AlbumId",
                table: "FamilyPrints",
                column: "AlbumId");

            migrationBuilder.CreateIndex(
                name: "IX_LoveNotes_RecipientId_SentAt",
                table: "LoveNotes",
                columns: new[] { "RecipientId", "SentAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LoveNotes_SentAt_AutoSend_OpenOn",
                table: "LoveNotes",
                columns: new[] { "SentAt", "AutoSend", "OpenOn" });

            migrationBuilder.CreateIndex(
                name: "IX_WeddingPlans_AnniversaryId",
                table: "WeddingPlans",
                column: "AnniversaryId");

            migrationBuilder.AddForeignKey(
                name: "FK_moments_moments_PairedMomentId",
                table: "moments",
                column: "PairedMomentId",
                principalTable: "moments",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_moments_moments_PairedMomentId",
                table: "moments");

            migrationBuilder.DropTable(
                name: "cycle_preferences");

            migrationBuilder.DropTable(
                name: "FamilyPrints");

            migrationBuilder.DropTable(
                name: "LoveNotes");

            migrationBuilder.DropTable(
                name: "PhotoCaptions");

            migrationBuilder.DropTable(
                name: "WeddingPlans");

            migrationBuilder.DropTable(
                name: "YearMemories");

            migrationBuilder.DropTable(
                name: "FamilyAlbums");

            migrationBuilder.DropIndex(
                name: "IX_moments_PairedMomentId",
                table: "moments");

            migrationBuilder.DropIndex(
                name: "IX_cycle_records_RelationshipId",
                table: "cycle_records");

            migrationBuilder.DropIndex(
                name: "IX_cycle_records_RelationshipId_CreatedByUserId",
                table: "cycle_records");

            migrationBuilder.DropIndex(
                name: "IX_affinity_daily_questions_Day",
                table: "affinity_daily_questions");

            migrationBuilder.DropIndex(
                name: "IX_affinity_daily_questions_QuestionId",
                table: "affinity_daily_questions");

            migrationBuilder.DropColumn(
                name: "AgreedDate",
                table: "shop_items");

            migrationBuilder.DropColumn(
                name: "DateProposal",
                table: "shop_items");

            migrationBuilder.DropColumn(
                name: "ProposedById",
                table: "shop_items");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "shop_items");

            migrationBuilder.DropColumn(
                name: "PairedMomentId",
                table: "moments");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "cycle_records");

            migrationBuilder.DropColumn(
                name: "Visibility",
                table: "cycle_records");

            migrationBuilder.DropColumn(
                name: "CareReply",
                table: "cycle_daily_logs");

            migrationBuilder.DropColumn(
                name: "CareRequest",
                table: "cycle_daily_logs");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "cycle_daily_logs");

            migrationBuilder.DropColumn(
                name: "Visibility",
                table: "cycle_daily_logs");

            migrationBuilder.DropColumn(
                name: "OpenOn",
                table: "affinity_questions");

            migrationBuilder.DropColumn(
                name: "IsDeferred",
                table: "affinity_daily_questions");

            migrationBuilder.DropColumn(
                name: "IsInvitation",
                table: "affinity_daily_questions");

            migrationBuilder.CreateIndex(
                name: "IX_cycle_records_RelationshipId",
                table: "cycle_records",
                column: "RelationshipId",
                unique: true,
                filter: "\"EndDate\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_affinity_daily_questions_Day",
                table: "affinity_daily_questions",
                column: "Day",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_affinity_daily_questions_QuestionId",
                table: "affinity_daily_questions",
                column: "QuestionId");
        }
    }
}
