using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261227195658_OrderAdjustments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ParentOrderID",
            schema: "dbo",
            table: "Orders",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "CreditedAmount",
            schema: "dbo",
            table: "OrderItems",
            type: "decimal(18,4)",
            precision: 18,
            scale: 4,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<int>(
            name: "CreditedQuantity",
            schema: "dbo",
            table: "OrderItems",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_ParentOrderID",
            schema: "dbo",
            table: "Orders",
            column: "ParentOrderID");

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_Orders_ParentOrderID",
            schema: "dbo",
            table: "Orders",
            column: "ParentOrderID",
            principalSchema: "dbo",
            principalTable: "Orders",
            principalColumn: "OrderID",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Orders_Orders_ParentOrderID",
            schema: "dbo",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_ParentOrderID",
            schema: "dbo",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ParentOrderID",
            schema: "dbo",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "CreditedAmount",
            schema: "dbo",
            table: "OrderItems");

        migrationBuilder.DropColumn(
            name: "CreditedQuantity",
            schema: "dbo",
            table: "OrderItems");
    }
}
