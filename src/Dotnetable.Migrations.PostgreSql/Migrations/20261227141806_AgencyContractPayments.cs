using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dotnetable.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class _20261227141806_AgencyContractPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgencyContractPayments",
            columns: table => new
            {
                AgencyContractPaymentID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                AgencyContractInstallmentID = table.Column<int>(type: "integer", nullable: false),
                PaymentGatewayID = table.Column<int>(type: "integer", nullable: true),
                BankAccountID = table.Column<int>(type: "integer", nullable: true),
                CreatedByMemberID = table.Column<int>(type: "integer", nullable: false),
                ReviewedByMemberID = table.Column<int>(type: "integer", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                CurrencyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                Status = table.Column<byte>(type: "smallint", nullable: false),
                ReturnKey = table.Column<Guid>(type: "uuid", nullable: false),
                Authority = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                Reference = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                ReceiptJpeg = table.Column<byte[]>(type: "bytea", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgencyContractPayments", x => x.AgencyContractPaymentID);
                table.ForeignKey(
                    name: "FK_AgencyContractPayments_AgencyContractInstallments_AgencyCon~",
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
