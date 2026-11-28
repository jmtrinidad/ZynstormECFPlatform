using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ZynstormECFPlatform.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEasyInvoiceRiFormat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Engine",
                table: "RiHtmlTemplates",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Html");

            // Formato fijo del sistema: PDF de EasyInvoice. Html vacío (no se rellena con marcadores).
            // GuidId fijo (RiTemplateEngine.EasyInvoiceGuidId); idempotente por si ya existe.
            migrationBuilder.Sql("""
                INSERT INTO "RiHtmlTemplates" ("Name", "FileName", "Html", "Engine", "GuidId", "RegisteredAt", "IsDeleted")
                SELECT 'EasyInvoice', 'EasyInvoice (PDF)', '', 'EasyInvoice', '6f1c2a3e-7d84-4b0e-9a51-ea5e1f0ce001', CURRENT_TIMESTAMP, FALSE
                WHERE NOT EXISTS (
                    SELECT 1 FROM "RiHtmlTemplates" WHERE "GuidId" = '6f1c2a3e-7d84-4b0e-9a51-ea5e1f0ce001');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Los tipos/clientes que lo usaban vuelven al PDF por defecto (FK ON DELETE SET NULL).
            migrationBuilder.Sql("""
                DELETE FROM "ClientTypeTemplates" WHERE "RiHtmlTemplateId" IN (
                    SELECT "RiHtmlTemplateId" FROM "RiHtmlTemplates" WHERE "Engine" = 'EasyInvoice');
                DELETE FROM "RiHtmlTemplates" WHERE "Engine" = 'EasyInvoice';
                """);

            migrationBuilder.DropColumn(
                name: "Engine",
                table: "RiHtmlTemplates");
        }
    }
}
