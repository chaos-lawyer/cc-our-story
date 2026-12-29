using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSynologyPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "synology_bindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Server = table.Column<string>(type: "TEXT", nullable: false),
                    Account = table.Column<string>(type: "TEXT", nullable: false),
                    NasUserId = table.Column<string>(type: "TEXT", nullable: true),
                    ProtectedSession = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_synology_bindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_synology_bindings_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "synology_references",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BindingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtectedPhoto = table.Column<string>(type: "TEXT", nullable: false),
                    MomentId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_synology_references", x => x.Id);
                    table.ForeignKey(
                        name: "FK_synology_references_moments_MomentId",
                        column: x => x.MomentId,
                        principalTable: "moments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_synology_references_synology_bindings_BindingId",
                        column: x => x.BindingId,
                        principalTable: "synology_bindings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_synology_bindings_UserId",
                table: "synology_bindings",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_synology_references_BindingId",
                table: "synology_references",
                column: "BindingId");

            migrationBuilder.CreateIndex(
                name: "IX_synology_references_MomentId",
                table: "synology_references",
                column: "MomentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "synology_references");

            migrationBuilder.DropTable(
                name: "synology_bindings");
        }
    }
}
