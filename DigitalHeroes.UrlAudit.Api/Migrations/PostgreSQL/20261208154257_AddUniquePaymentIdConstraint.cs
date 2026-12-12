using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DigitalHeroes.UrlAudit.Api.Migrations.PostgreSQL
{
    /// <inheritdoc />
    public partial class AddUniquePaymentIdConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Payments_Provider_PaymentId",
                table: "Payments",
                columns: new[] { "Provider", "PaymentId" },
                unique: true,
                filter: "\"PaymentId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_Provider_PaymentId",
                table: "Payments");
        }
    }
}
