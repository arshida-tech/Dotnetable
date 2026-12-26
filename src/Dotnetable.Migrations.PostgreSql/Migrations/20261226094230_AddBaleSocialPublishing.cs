using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dotnetable.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20261226094230_AddBaleSocialPublishing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PostBalePublications",
            columns: table => new
            {
                PostID = table.Column<int>(type: "integer", nullable: false),
                MessageId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                PublishedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PostBalePublications", x => x.PostID);
                table.ForeignKey(
                    name: "FK_PostBalePublications_Posts",
                    column: x => x.PostID,
                    principalTable: "Posts",
                    principalColumn: "PostID");
            });

        migrationBuilder.CreateTable(
            name: "ProductBalePublications",
            columns: table => new
            {
                ProductID = table.Column<int>(type: "integer", nullable: false),
                MessageId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                PublishedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductBalePublications", x => x.ProductID);
                table.ForeignKey(
                    name: "FK_ProductBalePublications_Products",
                    column: x => x.ProductID,
                    principalTable: "Products",
                    principalColumn: "ProductID");
            });

        migrationBuilder.CreateTable(
            name: "WebsiteBaleAccounts",
            columns: table => new
            {
                WebsiteBaleAccountID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                WebsiteID = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                LanguageCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                BotToken = table.Column<string>(type: "text", nullable: false),
                ChatId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                Username = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebsiteBaleAccounts", x => x.WebsiteBaleAccountID);
                table.ForeignKey(
                    name: "FK_WebsiteBaleAccounts_Websites",
                    column: x => x.WebsiteID,
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateIndex(
            name: "IX_WebsiteBaleAccounts_WebsiteID",
            table: "WebsiteBaleAccounts",
            column: "WebsiteID");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PostBalePublications");

        migrationBuilder.DropTable(
            name: "ProductBalePublications");

        migrationBuilder.DropTable(
            name: "WebsiteBaleAccounts");
    }
}
