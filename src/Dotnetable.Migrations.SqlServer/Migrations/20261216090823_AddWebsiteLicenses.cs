using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261216090823_AddWebsiteLicenses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WebsiteLicenses",
            schema: "dbo",
            columns: table => new
            {
                WebsiteLicenseID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                WebsiteID = table.Column<int>(type: "int", nullable: false),
                LicenseType = table.Column<byte>(type: "tinyint", nullable: false),
                Title = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Link = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Code = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                ImageFileID = table.Column<int>(type: "int", nullable: false),
                Priority = table.Column<int>(type: "int", nullable: false),
                ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebsiteLicenses", x => x.WebsiteLicenseID);
                table.ForeignKey(
                    name: "FK_WebsiteLicenses_FileRecords",
                    column: x => x.ImageFileID,
                    principalSchema: "dbo",
                    principalTable: "FileRecords",
                    principalColumn: "FileRecordID");
                table.ForeignKey(
                    name: "FK_WebsiteLicenses_Websites",
                    column: x => x.WebsiteID,
                    principalSchema: "dbo",
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteLicenses_ImageFileID",
            schema: "dbo",
            table: "WebsiteLicenses",
            column: "ImageFileID");

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteLicenses_WebsiteID",
            schema: "dbo",
            table: "WebsiteLicenses",
            column: "WebsiteID");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WebsiteLicenses",
            schema: "dbo");
    }
}
