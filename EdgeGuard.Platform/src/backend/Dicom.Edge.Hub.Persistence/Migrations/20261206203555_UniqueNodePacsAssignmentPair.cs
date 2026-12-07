using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dicom.Edge.Hub.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UniqueNodePacsAssignmentPair : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_node_pacs_assignments_node_id_pacs_id_is_active",
                table: "node_pacs_assignments");

            // Consolidación (ADR-002 §3). Hasta la 1.4.2 reasignar creaba una fila nueva por
            // ciclo, y el índice único no se puede crear sobre esos duplicados. Por cada par se
            // conserva la activa (la más reciente si hubiera varias) o, sin activas, la de
            // assigned_at más reciente; el id desempata para que el resultado sea determinista.
            // Va aquí y no en un sembrado porque MigrateAsync corre antes que los sembrados.
            // Un par con una sola fila no se toca, así que sin duplicados no borra nada. Es
            // irreversible: Down no recupera estas filas, solo el respaldo previo a actualizar.
            migrationBuilder.Sql(
                """
                DELETE FROM node_pacs_assignments AS t
                USING (
                    SELECT id,
                           ROW_NUMBER() OVER (
                               PARTITION BY node_id, pacs_id
                               ORDER BY is_active DESC, assigned_at DESC, id DESC) AS rn
                    FROM node_pacs_assignments
                ) AS r
                WHERE t.id = r.id AND r.rn > 1;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_node_pacs_assignments_node_id_pacs_id",
                table: "node_pacs_assignments",
                columns: new[] { "node_id", "pacs_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_node_pacs_assignments_node_id_pacs_id",
                table: "node_pacs_assignments");

            migrationBuilder.CreateIndex(
                name: "ix_node_pacs_assignments_node_id_pacs_id_is_active",
                table: "node_pacs_assignments",
                columns: new[] { "node_id", "pacs_id", "is_active" });
        }
    }
}
