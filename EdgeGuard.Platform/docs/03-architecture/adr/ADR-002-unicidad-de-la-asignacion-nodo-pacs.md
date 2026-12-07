# ADR-002 — Unicidad de la asignación nodo–PACS

## Contexto

`node_pacs_assignments` guarda qué PACS tiene asignados cada nodo. Hasta la 1.4.2, desvincular
marcaba la fila como inactiva y reasignar **creaba una fila nueva**, así que cada ciclo dejaba un
duplicado del par `(node_id, pacs_id)`. El esquema no lo impide: el único índice es
`(NodeId, PacsId, IsActive)` y **no es único**
(`src/backend/Dicom.Edge.Hub.Persistence/Configurations/NodePacsAssignmentConfiguration.cs:23`).

Los duplicados causan los defectos del punto 2, analizados en
`docs/10-remediation/pacs-crud-and-reassignment-analysis.md` y en
`docs/10-remediation/pacs-reassignment-fix-design.md`:

- filas repetidas en el detalle del nodo;
- el escritor de C-ECHO falla al indexar por PACS;
- tras reiniciar, el estado reconstruido incluye asignaciones inactivas.

En una base local con datos de 1.4.x se midió un nodo con 11 filas para 2 asignaciones vigentes.

La entrega 1 (rama `fix/pacs-assignment-reactivation`) corrige el código. Reasignar **reactiva la
fila existente**, el diálogo guarda en una sola operación y los consumidores leen solo las activas.
Pero la regla «una fila por par» solo la sostiene el dominio. El esquema sigue aceptando
duplicados, y el código defensivo para los heredados (agrupar en el escritor de C-ECHO, elegir la
fila más reciente) tiene que quedarse mientras existan.

El diseño original dejaba el índice único para una entrega 2 posterior, con esta ADR antes. El
líder técnico (Isaac) indicó **fusionar la entrega 2 en la entrega 1** y que la versión se
despliegue como **instalación nueva, borrando todo**. Esa indicación todavía no está escrita como
decisión.

Restricciones del sistema existente que condicionan la decisión:

- El Hub aplica las migraciones pendientes **al arrancar**, con `MigrateAsync`
  (`Hub.Persistence/Extensions/HubPersistenceServiceCollectionExtensions.cs:134`), **antes** de los
  sembrados de `Hub.Persistence/Seed/*`.
- El instalador no crea ni borra la base. El paso 04 solo la verifica y distingue «base vacía» de
  «ya tiene historial de migraciones» (`setup/hub/bin/04-Test-Database.ps1`). `Uninstall-Hub.ps1`
  declara que nunca toca la base porque contiene datos clínicos.
- El repo ya tiene migraciones con SQL de datos: `20260922173435_SeedNodeStorageLimitAndDropRetiredSettings`
  hace `UPDATE` y `DELETE` con `migrationBuilder.Sql`.
- `node_pacs_assignments` no contiene PHI. Guarda identificadores internos de nodo, PACS y
  asignación, fechas, intervalo y el último diagnóstico de C-ECHO (texto técnico acotado a 512).

## Decisión

1. **Una fila por par `(node_id, pacs_id)` durante toda su vida.** La fila inactiva significa
   «desvinculado», y reasignar la reactiva. El comportamiento ya está implementado en la entrega 1:
   `Node.AssignPacs`, `Node.SyncPacs` y `NodePacsAssignment.Reactivate`.
2. **El esquema lo garantiza con un índice único `(node_id, pacs_id)`** en `node_pacs_assignments`.
   Reemplaza al índice no único `(NodeId, PacsId, IsActive)`. La migración se genera con
   `dotnet ef migrations add`, a partir del cambio en `NodePacsAssignmentConfiguration`.
3. **La misma migración consolida los duplicados antes de crear el índice.** Lo hace con un
   `migrationBuilder.Sql` idempotente que va primero en `Up`. Por cada par conserva una fila, en
   este orden de preferencia:
   - la activa;
   - si hay varias activas, la de `assigned_at` más reciente;
   - si no hay activas, la de `assigned_at` más reciente;
   - ante un empate, el `id` mayor.

   El resto de las filas del par se borra. En una base vacía o sin duplicados no hace nada. `Down`
   restaura el índice anterior y no puede devolver las filas borradas.
4. **Va en la misma versión que la entrega 1 (1.4.3)**, en la misma rama.
5. **Antes de actualizar una base existente se exige un respaldo** (`pg_dump`). Queda como paso
   obligatorio en el runbook de actualización del Hub, en el mismo cambio que la migración. El
   respaldo es el único medio para recuperar lo que borra el punto 3.
6. **Esta ADR no decide borrar datos de la instalación.** Si «instalación nueva, borrar todo»
   incluye la base del Hub (nodos, estudios, auditoría y cualquier dato clínico), eso es un cambio
   de política de retención con PHI. Lo decide el líder técnico, explícitamente y con respaldo
   previo, en su propia decisión escrita. La migración del punto 3 funciona igual en los dos casos.

## Justificación

El objetivo es que duplicar sea **imposible por construcción**, no solo evitado por el código.
Hoy el dominio lo evita, y además el token de concurrencia de `Node.UpdatedAt` convierte en 409 las
escrituras simultáneas. Pero cualquier camino futuro que inserte filas sin pasar por el agregado
volvería a duplicar sin que nada fallara: un sembrado, la herencia global
(`PacsInheritanceService`) o un script de soporte. El índice convierte ese error silencioso en una
excepción visible.

**Consolidar dentro de la migración** es la consecuencia de que el índice no se puede crear sobre
datos duplicados. Además, la migración corre sola al arrancar, así que la limpieza no depende de
que alguien la recuerde. Esto protege también el caso en que la premisa de instalación nueva no se
cumpla en alguna sede: la actualización no falla y deja la base consistente. Si la premisa sí se
cumple, el SQL no encuentra nada que hacer.

Alternativas contrastadas:

- **Índice único parcial `(node_id, pacs_id) WHERE is_active`.** El repo ya usa índices parciales
  (`20260920222520_SoftDeletePacsAndPartialAeIndexes`), no borra nada y es totalmente reversible.
  Garantiza una sola fila *activa*, pero deja que las inactivas se sigan acumulando. Con eso
  conserva la ambigüedad de qué fila reactivar y obliga a mantener para siempre el código
  defensivo (`FindLatestPacsAssignment`, el agrupado del escritor de C-ECHO). Contradice el modelo
  de la entrega 1, que es «una fila por par». Se descarta, pero es la opción que gana si cambia la
  premisa P4 (ver *Implicaciones*).
- **Consolidar en un sembrado del arranque** (patrón `Hub.Persistence/Seed/*`), que se auditaría
  mejor. Se descarta por el orden de arranque: `MigrateAsync` corre antes que los sembrados, así
  que la migración del índice fallaría sobre una base con duplicados antes de que el sembrado
  llegara a limpiar. Además dejaría código que corre en cada inicio para una limpieza de una sola
  vez.
- **Que el instalador rechace actualizar desde 1.4.x** y exija una base vacía (el paso 04 ya sabe
  distinguirlas). Se descarta porque convierte en requisito técnico lo que hoy es una indicación
  sin escribir: obligaría a borrar la base, con sus datos clínicos y su auditoría, para poder
  instalar. Una decisión de retención de PHI la tomaría el instalador. También bloquea a una sede
  que no pueda reinstalar.
- **No crear el índice y quedarse con la entrega 1.** Era el plan original: el índice iba después,
  cuando la 1.4.3 demostrara en las sedes que reactivar funciona. Se descarta por la indicación del
  líder técnico de fusionar las entregas. Además, la regla quedaría solo en el código.

Qué se rompe si cambian las condiciones: si una sede necesita conservar las filas históricas de
asignación como registro (por auditoría o por un requisito del cliente), el borrado del punto 3 es
inaceptable. En ese caso gana el índice parcial, que no borra nada.

## Implicaciones

- **Pieza irreversible.** La consolidación borra filas, y su `Down` no las recupera. Lo que se
  pierde son las filas inactivas duplicadas: fechas de asignaciones pasadas y diagnósticos de
  C-ECHO viejos. No contienen PHI, pero **son el único rastro de las asignaciones anteriores a la
  1.4.3**: el manejador genérico de auditoría (`AuditDomainEventHandler`) no persistía sus
  entradas, y en la base local se midieron 0 filas. La auditoría de asignaciones existe a partir de
  la entrega 1. Mitigación: el respaldo obligatorio del punto 5.
- **Premisas, cada una marcada:**
  - P1, *supuesta*: la 1.4.3 se despliega como instalación nueva. Lo indicará el líder técnico;
    todavía no está escrito.
  - P2, *confirmada en código*: el Hub es el único que escribe en `node_pacs_assignments` y aplica
    sus migraciones al arrancar.
  - P3, *confirmada en el esquema*: la tabla no contiene PHI.
  - P4, *supuesta*: nadie necesita las filas históricas de asignación, porque su historial vive en
    `HubAuditLog` desde la 1.4.3.
- **Reversibilidad:** el índice se deshace con `Down`, con costo bajo. Si después se quiere el
  índice parcial, basta otra migración. La consolidación solo se revierte restaurando el respaldo.
- **Volver a la 1.4.2 exige restaurar la base, no solo los binarios.** La 1.4.2 inserta una fila
  nueva al reasignar, y el índice único la rechaza. La reversión manual del runbook
  (`runbook-instalacion-hub.md` §10.2) queda advertida.
- **Superficie que sostener:** el índice se vuelve contrato del esquema. Cualquier inserción futura
  en la tabla tiene que reactivar, no insertar. Lo que hoy es código defensivo para duplicados
  heredados (`FindLatestPacsAssignment` con orden por `assigned_at`, el `GroupBy` de
  `NodePacsEchoWriter`) queda redundante después de la migración. Se puede simplificar en un cambio
  posterior, no en este.
- **Trabajo obligado en el mismo cambio:**
  - la migración, generada con la CLI y revisada con `/review-migrations`;
  - una prueba de la unicidad;
  - una prueba de la consolidación;
  - el paso de respaldo en el runbook de actualización del Hub (`docs/07-operations/runbook-instalacion-hub.md`, §9.3, con el procedimiento de `backup-recovery.md`);
  - la nota de versión: «la 1.4.3 consolida asignaciones duplicadas; respalde la base antes».
- **Cambia el plan de la remediación:** la §6 de `pacs-reassignment-fix-design.md` deja de ser una
  entrega posterior. Se anota allí en el mismo cambio que esta ADR.
- **No cambia el modelo de PHI** ni cruza fronteras de módulo o de schema. La decisión de borrar
  datos clínicos de una instalación queda fuera, como dice el punto 6.
- **Relación con ADR-001:** ninguna. Trata la firma de los paquetes de entrega.

## Estado

propuesta

## Fecha

2026-12-06

## Trazabilidad

- **Requisitos:** no hay requisito formal registrado en el repositorio (no existe matriz de
  trazabilidad). Origen: defecto del punto 2, asignaciones PACS–nodo duplicadas al desvincular y
  reasignar (`docs/10-remediation/pacs-crud-and-reassignment-analysis.md`).
- **Módulos:** `Hub.Domain` (`Node`, `NodePacsAssignment`), `Hub.Persistence`
  (`NodePacsAssignmentConfiguration` y la migración nueva), `docs/07-operations/runbook-instalacion-hub.md` (§9,
  actualización del Hub).
- **Pruebas:** comportamiento ya cubierto en
  `tests/Dicom.Edge.Hub.Tests/NodePacsAssignmentReactivationTests.cs`:
  - `Reasignar_TrasDesvincular_ReactivaLaMismaFila_ConElCEchoLimpio`
  - `CincoCiclos_DejanUnaSolaFila`
  - `GuardadoConcurrente_SobreElMismoNodo_Responde409_NoUnaExcepcion`

  Unicidad del esquema, en el mismo archivo. Se comprobó que fallan sin `IsUnique()`:
  - `ElEsquema_RechazaUnaSegundaFilaDelMismoPar`
  - `ElEsquema_RechazaElDuplicado_AunqueLaPrimeraFilaEsteInactiva`

  Reemplazan a las dos pruebas que sembraban duplicados heredados, un estado que el índice ya
  no admite.

  Pendiente: una prueba automatizada de la consolidación sobre PostgreSQL. El SQL de la
  migración no corre en el fixture de SQLite, y el repo no tiene Testcontainers; agregarlo es
  una dependencia de pruebas nueva que hay que decidir aparte. Mientras tanto, la verificación
  es manual (2026-12-06), sobre una base 1.4.x de QA con datos sintéticos:
  - de 51 filas en 17 pares quedaron 17;
  - ninguna activa se borró;
  - el esquema rechaza un duplicado insertado a mano;
  - los ciclos de reasignación siguen sin 500.
- **Reemplaza:** —
- **Reemplazada por:** —
