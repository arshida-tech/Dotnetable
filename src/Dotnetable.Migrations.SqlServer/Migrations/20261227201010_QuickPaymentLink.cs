using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261227201010_QuickPaymentLink : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PaymentLinkKey",
            schema: "dbo",
            table: "Orders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_WebsiteID_PaymentLinkKey",
            schema: "dbo",
            table: "Orders",
            columns: new[] { "WebsiteID", "PaymentLinkKey" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_WebsiteID_PaymentLinkKey",
            schema: "dbo",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PaymentLinkKey",
            schema: "dbo",
            table: "Orders");
    }
}
