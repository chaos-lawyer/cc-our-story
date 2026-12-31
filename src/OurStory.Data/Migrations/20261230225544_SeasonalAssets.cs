using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OurStory.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeasonalAssets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StickerAlt",
                table: "LoveNotes",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StickerAssetId",
                table: "LoveNotes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "skin_editions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerId = table.Column<int>(type: "INTEGER", nullable: false),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Manifest = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Digest = table.Column<string>(type: "TEXT", nullable: false),
                    Size = table.Column<int>(type: "INTEGER", nullable: false),
                    Current = table.Column<bool>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Shared = table.Column<bool>(type: "INTEGER", nullable: false),
                    Alias = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_skin_editions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "sticker_assets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Poster = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Animation = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sticker_assets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "skin_images",
                columns: table => new
                {
                    EditionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    WebP = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_skin_images", x => new { x.EditionId, x.Name });
                    table.ForeignKey(
                        name: "FK_skin_images_skin_editions_EditionId",
                        column: x => x.EditionId,
                        principalTable: "skin_editions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sticker_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RelationshipId = table.Column<int>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Variant = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Alt = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    AssetId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sticker_entries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_sticker_entries_sticker_assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "sticker_assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LoveNotes_StickerAssetId",
                table: "LoveNotes",
                column: "StickerAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_skin_editions_RelationshipId_OwnerId_Key_Version",
                table: "skin_editions",
                columns: new[] { "RelationshipId", "OwnerId", "Key", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sticker_assets_RelationshipId_Digest",
                table: "sticker_assets",
                columns: new[] { "RelationshipId", "Digest" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sticker_entries_AssetId",
                table: "sticker_entries",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_sticker_entries_RelationshipId_Label_Variant",
                table: "sticker_entries",
                columns: new[] { "RelationshipId", "Label", "Variant" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "skin_images");

            migrationBuilder.DropTable(
                name: "sticker_entries");

            migrationBuilder.DropTable(
                name: "skin_editions");

            migrationBuilder.DropTable(
                name: "sticker_assets");

            migrationBuilder.DropIndex(
                name: "IX_LoveNotes_StickerAssetId",
                table: "LoveNotes");

            migrationBuilder.DropColumn(
                name: "StickerAlt",
                table: "LoveNotes");

            migrationBuilder.DropColumn(
                name: "StickerAssetId",
                table: "LoveNotes");
        }
    }
}
