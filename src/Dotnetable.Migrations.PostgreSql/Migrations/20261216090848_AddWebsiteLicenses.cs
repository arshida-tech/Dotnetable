using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dotnetable.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20261216090848_AddWebsiteLicenses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WebsiteLicenses",
            columns: table => new
            {
                WebsiteLicenseID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                WebsiteID = table.Column<int>(type: "integer", nullable: false),
                LicenseType = table.Column<byte>(type: "smallint", nullable: false),
                Title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                Link = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                Code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                ImageFileID = table.Column<int>(type: "integer", nullable: false),
                Priority = table.Column<int>(type: "integer", nullable: false),
                ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true)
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
