using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dotnetable.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20261216180038_AddSiteCredit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SiteCreditAccounts",
            columns: table => new
            {
                SiteCreditAccountID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                WebsiteID = table.Column<int>(type: "integer", nullable: false),
                CurrencyCode = table.Column<string>(type: "character(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                Balance = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SiteCreditAccounts", x => x.SiteCreditAccountID);
                table.ForeignKey(
                    name: "FK_SiteCreditAccounts_Currencies",
                    column: x => x.CurrencyCode,
                    principalTable: "Currencies",
                    principalColumn: "CurrencyCode");
                table.ForeignKey(
                    name: "FK_SiteCreditAccounts_Websites",
                    column: x => x.WebsiteID,
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateTable(
            name: "SiteCreditEntries",
            columns: table => new
            {
                SiteCreditEntryID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                WebsiteID = table.Column<int>(type: "integer", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                BalanceAfter = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                Kind = table.Column<byte>(type: "smallint", nullable: false),
                ServiceKey = table.Column<string>(type: "character varying(40)", unicode: false, maxLength: 40, nullable: true),
                Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                PaymentID = table.Column<int>(type: "integer", nullable: true),
                MemberID = table.Column<int>(type: "integer", nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SiteCreditEntries", x => x.SiteCreditEntryID);
                table.ForeignKey(
                    name: "FK_SiteCreditEntries_Members",
                    column: x => x.MemberID,
                    principalTable: "Members",
                    principalColumn: "MemberID");
                table.ForeignKey(
                    name: "FK_SiteCreditEntries_Payments",
                    column: x => x.PaymentID,
                    principalTable: "Payments",
                    principalColumn: "PaymentID");
                table.ForeignKey(
                    name: "FK_SiteCreditEntries_Websites",
                    column: x => x.WebsiteID,
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateTable(
            name: "SiteCreditTopUps",
            columns: table => new
            {
                SiteCreditTopUpID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PaymentID = table.Column<int>(type: "integer", nullable: false),
                WebsiteID = table.Column<int>(type: "integer", nullable: false),
                MemberID = table.Column<int>(type: "integer", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                CurrencyCode = table.Column<string>(type: "character(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                Status = table.Column<byte>(type: "smallint", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: false),
                CreditedAtUtc = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SiteCreditTopUps", x => x.SiteCreditTopUpID);
                table.ForeignKey(
                    name: "FK_SiteCreditTopUps_Members",
                    column: x => x.MemberID,
                    principalTable: "Members",
                    principalColumn: "MemberID");
                table.ForeignKey(
                    name: "FK_SiteCreditTopUps_Payments",
                    column: x => x.PaymentID,
                    principalTable: "Payments",
                    principalColumn: "PaymentID");
                table.ForeignKey(
                    name: "FK_SiteCreditTopUps_Websites",
                    column: x => x.WebsiteID,
                    principalTable: "Websites",
                    principalColumn: "WebsiteID");
            });

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditAccounts_CurrencyCode",
            table: "SiteCreditAccounts",
            column: "CurrencyCode");

        migrationBuilder.CreateIndex(
            name: "UX_SiteCreditAccounts_WebsiteID",
            table: "SiteCreditAccounts",
            column: "WebsiteID",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditEntries_MemberID",
            table: "SiteCreditEntries",
            column: "MemberID");

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditEntries_PaymentID",
            table: "SiteCreditEntries",
            column: "PaymentID");

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditEntries_WebsiteID",
            table: "SiteCreditEntries",
            column: "WebsiteID");

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditTopUps_MemberID",
            table: "SiteCreditTopUps",
            column: "MemberID");

        migrationBuilder.CreateIndex(
            name: "IX_SiteCreditTopUps_WebsiteID",
            table: "SiteCreditTopUps",
            column: "WebsiteID");

        migrationBuilder.CreateIndex(
            name: "UX_SiteCreditTopUps_PaymentID",
            table: "SiteCreditTopUps",
            column: "PaymentID",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SiteCreditAccounts");

        migrationBuilder.DropTable(
            name: "SiteCreditEntries");

        migrationBuilder.DropTable(
            name: "SiteCreditTopUps");
    }
}
