using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class PartnerSale : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PartnerKey",
                table: "Orders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PartnerKind",
                table: "Orders",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PartnerPayload",
                table: "Orders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PartnerReference",
                table: "Orders",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_PartnerReference",
                table: "Orders",
                columns: new[] { "WebsiteID", "PartnerKey", "PartnerReference" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_PartnerReference",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "PartnerKey",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "PartnerKind",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "PartnerPayload",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "PartnerReference",
                table: "Orders");
        }
    }
}
