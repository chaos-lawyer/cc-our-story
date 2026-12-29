using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class MomentSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LastWriteId",
                table: "editor_drafts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "moment_submissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceId = table.Column<int>(type: "INTEGER", nullable: true),
                    MomentId = table.Column<int>(type: "INTEGER", nullable: true),
                    Intent = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_moment_submissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_moment_submissions_moments_MomentId",
                        column: x => x.MomentId,
                        principalTable: "moments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_moment_submissions_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_moment_submissions_MomentId",
                table: "moment_submissions",
                column: "MomentId");

            migrationBuilder.CreateIndex(
                name: "IX_moment_submissions_UserId",
                table: "moment_submissions",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "moment_submissions");

            migrationBuilder.DropColumn(
                name: "LastWriteId",
                table: "editor_drafts");
        }
    }
}
