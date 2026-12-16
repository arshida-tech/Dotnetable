using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261216090942_AddWebsiteLicenses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WebsiteLicenses",
            columns: table => new
            {
                WebsiteLicenseID = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                WebsiteID = table.Column<int>(type: "INTEGER", nullable: false),
                LicenseType = table.Column<byte>(type: "INTEGER", nullable: false),
                Title = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Link = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                Code = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                ImageFileID = table.Column<int>(type: "INTEGER", nullable: false),
                Priority = table.Column<int>(type: "INTEGER", nullable: false),
                ExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebsiteLicenses", x => x.WebsiteLicenseID);
                table.ForeignKey(
                    name: "FK_WebsiteLicenses_FileRecords",
                    column: x => x.ImageFileID,
                    principalTable: "FileRecords",
                    principalColumn: "FileRecordID");
                table.ForeignKey(
                    name: "FK_WebsiteLicenses_Websites",
                    column: x => x.WebsiteID,
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteLicenses_ImageFileID",
            table: "WebsiteLicenses",
            column: "ImageFileID");

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteLicenses_WebsiteID",
            table: "WebsiteLicenses",
            column: "WebsiteID");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WebsiteLicenses");
    }
}
