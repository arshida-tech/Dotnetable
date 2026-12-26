using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261226094200_AddBaleSocialPublishing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PostBalePublications",
            schema: "dbo",
            columns: table => new
            {
                PostID = table.Column<int>(type: "int", nullable: false),
                MessageId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                PublishedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PostBalePublications", x => x.PostID);
                table.ForeignKey(
                    name: "FK_PostBalePublications_Posts",
                    column: x => x.PostID,
                    principalSchema: "dbo",
                    principalTable: "Posts",
                    principalColumn: "PostID");
            });

        migrationBuilder.CreateTable(
            name: "ProductBalePublications",
            schema: "dbo",
            columns: table => new
            {
                ProductID = table.Column<int>(type: "int", nullable: false),
                MessageId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                PublishedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductBalePublications", x => x.ProductID);
                table.ForeignKey(
                    name: "FK_ProductBalePublications_Products",
                    column: x => x.ProductID,
                    principalSchema: "dbo",
                    principalTable: "Products",
                    principalColumn: "ProductID");
            });

        migrationBuilder.CreateTable(
            name: "WebsiteBaleAccounts",
            schema: "dbo",
            columns: table => new
            {
                WebsiteBaleAccountID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                WebsiteID = table.Column<int>(type: "int", nullable: false),
                Title = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                LanguageCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                BotToken = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ChatId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Username = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebsiteBaleAccounts", x => x.WebsiteBaleAccountID);
                table.ForeignKey(
                    name: "FK_WebsiteBaleAccounts_Websites",
                    column: x => x.WebsiteID,
                    principalSchema: "dbo",
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteBaleAccounts_WebsiteID",
            schema: "dbo",
            table: "WebsiteBaleAccounts",
            column: "WebsiteID");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PostBalePublications",
            schema: "dbo");

        migrationBuilder.DropTable(
            name: "ProductBalePublications",
            schema: "dbo");

        migrationBuilder.DropTable(
            name: "WebsiteBaleAccounts",
            schema: "dbo");
    }
}
