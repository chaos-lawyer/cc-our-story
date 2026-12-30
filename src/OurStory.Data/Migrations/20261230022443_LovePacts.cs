using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class LovePacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "love_pacts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    BoyId = table.Column<int>(type: "INTEGER", nullable: false),
                    GirlId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    PausedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ArchiveRequestedBy = table.Column<int>(type: "INTEGER", nullable: true),
                    ArchivedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_love_pacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_love_pacts_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_love_pacts_users_BoyId",
                        column: x => x.BoyId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_love_pacts_users_GirlId",
                        column: x => x.GirlId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PactReflections",
                columns: table => new
                {
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    AuthorId = table.Column<int>(type: "INTEGER", nullable: false),
                    PartnerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Kept = table.Column<string>(type: "TEXT", nullable: false),
                    Easier = table.Column<string>(type: "TEXT", nullable: false),
                    Wish = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PactReflections", x => new { x.RelationshipId, x.AuthorId, x.PartnerId, x.Year });
                    table.ForeignKey(
                        name: "FK_PactReflections_couple_relationships_RelationshipId",
                        column: x => x.RelationshipId,
                        principalTable: "couple_relationships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pact_revisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PactId = table.Column<int>(type: "INTEGER", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Body = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Why = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Treat = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    ProposerId = table.Column<int>(type: "INTEGER", nullable: false),
                    PartnerId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProposerName = table.Column<string>(type: "TEXT", nullable: false),
                    PartnerName = table.Column<string>(type: "TEXT", nullable: false),
                    SignedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    CoSignedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ShelvedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pact_revisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_pact_revisions_love_pacts_PactId",
                        column: x => x.PactId,
                        principalTable: "love_pacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pact_comments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RevisionId = table.Column<int>(type: "INTEGER", nullable: false),
                    AuthorId = table.Column<int>(type: "INTEGER", nullable: false),
                    Body = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SentAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pact_comments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_pact_comments_pact_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "pact_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pact_gestures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    PactId = table.Column<int>(type: "INTEGER", nullable: false),
                    RevisionId = table.Column<int>(type: "INTEGER", nullable: false),
                    ActorId = table.Column<int>(type: "INTEGER", nullable: false),
                    PartnerId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsGift = table.Column<bool>(type: "INTEGER", nullable: false),
                    LetterId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Open = table.Column<bool>(type: "INTEGER", nullable: false),
                    Accepted = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pact_gestures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_pact_gestures_pact_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "pact_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_love_pacts_BoyId",
                table: "love_pacts",
                column: "BoyId");

            migrationBuilder.CreateIndex(
                name: "IX_love_pacts_GirlId",
                table: "love_pacts",
                column: "GirlId");

            migrationBuilder.CreateIndex(
                name: "IX_love_pacts_RelationshipId",
                table: "love_pacts",
                column: "RelationshipId");

            migrationBuilder.CreateIndex(
                name: "IX_pact_comments_RevisionId",
                table: "pact_comments",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_pact_gestures_PactId_RevisionId_IsGift_ActorId",
                table: "pact_gestures",
                columns: new[] { "PactId", "RevisionId", "IsGift", "ActorId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pact_gestures_RevisionId",
                table: "pact_gestures",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_pact_revisions_PactId",
                table: "pact_revisions",
                column: "PactId",
                unique: true,
                filter: "CoSignedAt IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_pact_revisions_PactId_Number",
                table: "pact_revisions",
                columns: new[] { "PactId", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pact_comments");

            migrationBuilder.DropTable(
                name: "pact_gestures");

            migrationBuilder.DropTable(
                name: "PactReflections");

            migrationBuilder.DropTable(
                name: "pact_revisions");

            migrationBuilder.DropTable(
                name: "love_pacts");
        }
    }
}
