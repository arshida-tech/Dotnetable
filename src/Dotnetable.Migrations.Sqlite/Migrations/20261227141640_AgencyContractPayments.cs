using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261227141640_AgencyContractPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgencyContractPayments",
            columns: table => new
            {
                AgencyContractPaymentID = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AgencyContractInstallmentID = table.Column<int>(type: "INTEGER", nullable: false),
                PaymentGatewayID = table.Column<int>(type: "INTEGER", nullable: true),
                BankAccountID = table.Column<int>(type: "INTEGER", nullable: true),
                CreatedByMemberID = table.Column<int>(type: "INTEGER", nullable: false),
                ReviewedByMemberID = table.Column<int>(type: "INTEGER", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime", nullable: false),
                ReviewedAt = table.Column<DateTime>(type: "datetime", nullable: true),
                Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                CurrencyCode = table.Column<string>(type: "TEXT", maxLength: 3, nullable: false),
                Status = table.Column<byte>(type: "INTEGER", nullable: false),
                ReturnKey = table.Column<Guid>(type: "TEXT", nullable: false),
                Authority = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Reference = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                ReceiptJpeg = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgencyContractPayments", x => x.AgencyContractPaymentID);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_AgencyContractInstallments_AgencyContractInstallmentID",
                    column: x => x.AgencyContractInstallmentID,
                    principalTable: "AgencyContractInstallments",
                    principalColumn: "AgencyContractInstallmentID",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_BankAccounts_BankAccountID",
                    column: x => x.BankAccountID,
                    principalTable: "BankAccounts",
                    principalColumn: "BankAccountID",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_PaymentGateways_PaymentGatewayID",
                    column: x => x.PaymentGatewayID,
                    principalTable: "PaymentGateways",
                    principalColumn: "PaymentGatewayID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_AgencyContractInstallmentID",
            table: "AgencyContractPayments",
            column: "AgencyContractInstallmentID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_BankAccountID",
            table: "AgencyContractPayments",
            column: "BankAccountID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_PaymentGatewayID",
            table: "AgencyContractPayments",
            column: "PaymentGatewayID");

        migrationBuilder.CreateIndex(
            name: "IX_AgencyContractPayments_ReturnKey",
            table: "AgencyContractPayments",
            column: "ReturnKey",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgencyContractPayments");
    }
}
