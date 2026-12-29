using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class PrivateEditorDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SessionVersion",
                table: "users",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "EditorDraftId",
                table: "synology_references",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "editor_drafts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    MomentId = table.Column<int>(type: "INTEGER", nullable: true),
                    SourceVersion = table.Column<long>(type: "INTEGER", nullable: true),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ProtectedInput = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_editor_drafts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_editor_drafts_moments_MomentId",
                        column: x => x.MomentId,
                        principalTable: "moments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_editor_drafts_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_synology_references_EditorDraftId",
                table: "synology_references",
                column: "EditorDraftId");

            migrationBuilder.CreateIndex(
                name: "IX_editor_drafts_MomentId",
                table: "editor_drafts",
                column: "MomentId");

            migrationBuilder.CreateIndex(
                name: "IX_editor_drafts_UserId_UpdatedAt",
                table: "editor_drafts",
                columns: new[] { "UserId", "UpdatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_synology_references_editor_drafts_EditorDraftId",
                table: "synology_references",
                column: "EditorDraftId",
                principalTable: "editor_drafts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_synology_references_editor_drafts_EditorDraftId",
                table: "synology_references");

            migrationBuilder.DropTable(
                name: "editor_drafts");

            migrationBuilder.DropIndex(
                name: "IX_synology_references_EditorDraftId",
                table: "synology_references");

            migrationBuilder.DropColumn(
                name: "SessionVersion",
                table: "users");

            migrationBuilder.DropColumn(
                name: "EditorDraftId",
                table: "synology_references");
        }
    }
}
