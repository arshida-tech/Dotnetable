using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261216180121_AddSiteCredit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SiteCreditAccounts",
            columns: table => new
            {
                SiteCreditAccountID = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                WebsiteID = table.Column<int>(type: "INTEGER", nullable: false),
                CurrencyCode = table.Column<string>(type: "TEXT", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                Balance = table.Column<decimal>(type: "TEXT", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", precision: 0, nullable: false)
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
                SiteCreditEntryID = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                WebsiteID = table.Column<int>(type: "INTEGER", nullable: false),
                Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                BalanceAfter = table.Column<decimal>(type: "TEXT", nullable: false),
                Kind = table.Column<byte>(type: "INTEGER", nullable: false),
                ServiceKey = table.Column<string>(type: "TEXT", unicode: false, maxLength: 40, nullable: true),
                Description = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                PaymentID = table.Column<int>(type: "INTEGER", nullable: true),
                MemberID = table.Column<int>(type: "INTEGER", nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "TEXT", precision: 0, nullable: false)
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
                SiteCreditTopUpID = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PaymentID = table.Column<int>(type: "INTEGER", nullable: false),
                WebsiteID = table.Column<int>(type: "INTEGER", nullable: false),
                MemberID = table.Column<int>(type: "INTEGER", nullable: false),
                Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                CurrencyCode = table.Column<string>(type: "TEXT", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                Status = table.Column<byte>(type: "INTEGER", nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "TEXT", precision: 0, nullable: false),
                CreditedAtUtc = table.Column<DateTime>(type: "TEXT", precision: 0, nullable: true)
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
