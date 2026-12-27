using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class _20261227141716_AgencyContractPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgencyContractPayments",
            schema: "dbo",
            columns: table => new
            {
                AgencyContractPaymentID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AgencyContractInstallmentID = table.Column<int>(type: "int", nullable: false),
                PaymentGatewayID = table.Column<int>(type: "int", nullable: true),
                BankAccountID = table.Column<int>(type: "int", nullable: true),
                CreatedByMemberID = table.Column<int>(type: "int", nullable: false),
                ReviewedByMemberID = table.Column<int>(type: "int", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime", nullable: false),
                ReviewedAt = table.Column<DateTime>(type: "datetime", nullable: true),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                CurrencyCode = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                Status = table.Column<byte>(type: "tinyint", nullable: false),
                ReturnKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Authority = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                Reference = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                ReceiptJpeg = table.Column<byte[]>(type: "varbinary(max)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgencyContractPayments", x => x.AgencyContractPaymentID);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_AgencyContractInstallments_AgencyContractInstallmentID",
                    column: x => x.AgencyContractInstallmentID,
                    principalSchema: "dbo",
                    principalTable: "AgencyContractInstallments",
                    principalColumn: "AgencyContractInstallmentID",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_BankAccounts_BankAccountID",
                    column: x => x.BankAccountID,
                    principalSchema: "dbo",
                    principalTable: "BankAccounts",
                    principalColumn: "BankAccountID",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_PaymentGateways_PaymentGatewayID",
                    column: x => x.PaymentGatewayID,
                    principalSchema: "dbo",
                    principalTable: "PaymentGateways",
                    principalColumn: "PaymentGatewayID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_AgencyContractInstallmentID",
            schema: "dbo",
            table: "AgencyContractPayments",
            column: "AgencyContractInstallmentID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_BankAccountID",
            schema: "dbo",
            table: "AgencyContractPayments",
            column: "BankAccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_PaymentGatewayID",
            schema: "dbo",
            table: "AgencyContractPayments",
            column: "PaymentGatewayID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_ReturnKey",
            schema: "dbo",
            table: "AgencyContractPayments",
            column: "ReturnKey",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgencyContractPayments",
            schema: "dbo");
    }
}
