/**
 * Guardarraíl de la lista de PACS asignados del detalle del nodo.
 *
 * Revisa el fuente de la plantilla, como hace `ui-dialog.spec.ts`: montar la página
 * entera exige su fachada, el diálogo y media docena de servicios, y lo que se fija aquí
 * son dos decisiones de marcado.
 *
 * 1. `track pa.id`, no `pa.pacsId`. Con datos de versiones anteriores podía haber varias
 *    filas del mismo PACS; con la clave repetida Angular reutiliza mal los nodos del DOM.
 *    El id de la asignación es único por construcción.
 * 2. Un PACS que ya no está en el catálogo se rotula «PACS eliminado». Antes la fila
 *    mostraba el id crudo (`20261206…-…`) en lugar del nombre.
 */
const plantilla = import.meta.glob('/src/app/features/nodes/presentation/node-detail-page/node-detail-page.component.html', {
  query: '?raw', import: 'default', eager: true,
}) as Record<string, string>;

describe('node-detail-page: lista de PACS asignados', () => {
  const html = Object.values(plantilla)[0];

  it('existe la plantilla', () => {
    expect(html).toBeTruthy();
  });

  it('rastrea cada fila por el id de la asignación', () => {
    expect(html).toMatch(/@for \(pa of n\.pacsAssignments; track pa\.id\)/);
  });

  it('no muestra el id crudo del PACS cuando no está en el catálogo', () => {
    expect(html).not.toMatch(/\?\?\s*pa\.pacsId/);
    expect(html).toContain("'PACS eliminado'");
  });
});
