using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261227200930_QuickPaymentLink : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PaymentLinkKey",
            table: "Orders",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_WebsiteID_PaymentLinkKey",
            table: "Orders",
            columns: new[] { "WebsiteID", "PaymentLinkKey" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_WebsiteID_PaymentLinkKey",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PaymentLinkKey",
            table: "Orders");
    }
}
