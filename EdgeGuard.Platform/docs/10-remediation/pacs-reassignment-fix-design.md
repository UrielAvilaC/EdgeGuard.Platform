# Diseño de la corrección: asignación PACS–nodo (punto 2)

**Fecha:** 2026-12-06 · **Base:** `Production` @ `d249348` · **Estado:** entrega 1 y entrega 2 (fusionada, ADR-002) implementadas en la rama `fix/pacs-assignment-reactivation` (2026-12-06), sin commit. Migración `20261206203555_UniqueNodePacsAssignmentPair`.
**Complementa a:** [pacs-crud-and-reassignment-analysis.md](pacs-crud-and-reassignment-analysis.md).
Ese documento tiene el diagnóstico y la matriz de pruebas en local; este, cómo se corrige.

Las rutas son relativas a `EdgeGuard.Platform/src/`. No contiene datos de pacientes: todo lo que se
cita son identificadores de infraestructura sintéticos de las pruebas locales.

---

## 1. Resumen ejecutivo

El defecto que ve el cliente («desvinculo un PACS, lo vuelvo a asignar, o creo otro, y siguen
apareciendo filas que comparten nombre y estado») tiene **cuatro causas**, no una. Las cuatro están
confirmadas en código y reproducidas en local:

| # | Causa | Efecto visible | Evidencia |
|---|---|---|---|
| C1 | Reasignar crea una fila nueva en vez de reactivar la existente | Una fila más por cada ciclo de desvincular y asignar (9 filas tras 5 ciclos) | `Hub.Domain/Aggregates/Nodes/Node.cs:211-221`; casos A3 y A12 |
| C2 | El API devuelve también las asignaciones inactivas y la UI las pinta con el nombre y el C-ECHO del PACS vivo | Filas «Inactivo» con el mismo nombre y estado que la activa; el id crudo si el PACS se eliminó | `Hub.Api/Mapping/NodeMappingProfile.cs:42`; `node-detail-page.component.html:116-118`; casos A2, A9 y A10 |
| C3 | **(nuevo)** El diálogo «Gestionar» manda en paralelo los asignar y desvincular, y cada petición guarda el mismo `Node`, que lleva token de concurrencia | Con un cambio mixto (marcar uno y desmarcar otro), **10 de 10 guardados** terminan con un 500 y un cambio a medias: el PACS viejo puede quedar **activo** | `pacs-assign-dialog.component.ts:191-199` (`forkJoin`); `Hub.Persistence/Configurations/NodeConfiguration.cs:14`; prueba «carrera del diálogo», abajo |
| C4 | Con filas duplicadas, el Hub deja de persistir el C-ECHO del nodo y lo pierde al reiniciar | Todas las filas en «Sin C-ECHO» tras reciclar el app pool | `Hub.Application/Edge/NodePacsEchoWriter.cs:56`; casos A6 y A7 |

**C3 explica directamente el caso «lo editan, crean otro y siguen apareciendo».** El operador
desmarca el PACS viejo y marca el nuevo en el mismo diálogo. Una de las dos peticiones pierde la
carrera (500), la UI muestra «Ocurrió un error al guardar los cambios» y el PACS viejo sigue asignado.
Así queda también para el nodo, que sigue enviándole estudios.

**Recomendación**, en dos entregas:

- **Entrega 1 (versión 1.4.3), sin esquema, sin borrar datos y reversible.**
  - Reactivar en lugar de duplicar.
  - Un endpoint que aplica el conjunto completo de cambios del diálogo en una sola transacción.
  - Responder 409, y no 500, ante concurrencia.
  - Auditoría explícita con el snapshot del PACS.
  - El API devuelve solo las asignaciones activas, con su propio C-ECHO.
  - Defensas en los consumidores y la UI corregida.
- **Entrega 2 (posterior, con ADR previa).** Consolidar los duplicados históricos y crear un índice
  único `(node_id, pacs_id)` que impida volver a duplicar por construcción.

Esfuerzo estimado de la entrega 1: **4 a 5 días ideales** con pruebas (detalle en §9).

---

## 2. Evidencia adicional de esta revisión

### 2.1 Carrera del diálogo «Gestionar» (C3)

El diálogo calcula `toAssign` y `toUnassign` y los manda **todos a la vez** con `forkJoin`
(`frontend/dicomedge-ui/src/app/features/nodes/presentation/pacs-assign-dialog/pacs-assign-dialog.component.ts:191-199`).
Cada petición hace lo mismo en el servidor (`Hub.Application/Nodes/NodeService.cs:133-167` y
`169-200`):

1. carga el `Node` con sus asignaciones;
2. lo modifica, y `AssignPacs`/`UnassignPacs` tocan `Node.UpdatedAt`;
3. guarda.

`Node.UpdatedAt` es token de concurrencia (`NodeConfiguration.cs:14`). La primera petición que guarda
cambia el token y las demás fallan con `DbUpdateConcurrencyException`. Nadie la captura y el
middleware la convierte en un 500.

**Prueba en local** (Hub 1.4.2 en Kestrel, script `dialog-race.mjs` de la sesión). Partiendo de dos
PACS asignados, se desmarcan esos dos y se marcan otros dos, igual que lo enviaría el diálogo:

| Rondas | Resultado | Excepción en el log del Hub |
|---|---|---|
| 10 | **10 de 10 con 500**. En la primera, los estados fueron `204, 204, 500, 500` | `DbUpdateConcurrencyException` en `PUT` y `DELETE /api/nodes/{id}/pacs/{pacsId}` (29 en total) |

El resultado es un cambio **parcial y no determinista**: depende de qué peticiones lleguen primero.
Esto no aparece en los logs del cliente revisados (25-11 al 02-12). O los cambios se hicieron uno a
uno, o fue en otras fechas. Pero cualquier guardado del diálogo con más de un cambio lo dispara.

### 2.2 La auditoría genérica de eventos de dominio no persiste nada

El análisis anterior decía que los eventos `PacsAssignedToNodeEvent` y `PacsUnassignedFromNodeEvent`
no tenían consumidor. **Esa afirmación es inexacta** y aquí se corrige. Sí hay un consumidor, pero no
deja rastro:

- `AuditDomainEventHandler` (`Hub.Infrastructure/EventHandlers/AuditDomainEventHandler.cs:13-31`)
  recibe todos los eventos de dominio y crea un `HubAuditLog`.
- El interceptor lo invoca **después** de `SaveChanges`, en un *scope* nuevo
  (`Hub.Persistence/Interceptors/DomainEventDispatchInterceptor.cs:27-38` y `50-51`). El handler
  llama a `HubAuditLogRepository.AddAsync`, que solo agrega la entidad al contexto
  (`Hub.Persistence/Repositories/HubAuditLogRepository.cs:17-21`). **Nadie guarda ese contexto.**
- Comprobado en la base local: tras cientos de eventos (asignaciones, heartbeats, altas),
  `hub_audit_logs` tiene **0 filas**.
- Aunque persistiera, el registro solo lleva el nombre del evento y la hora: ni nodo, ni PACS, ni
  usuario.

Consecuencia para el diseño: **la auditoría de asignaciones no puede apoyarse en ese handler.** Se
escribe de forma explícita, en la misma unidad de trabajo, como ya hace `WhatsAppTemplateService`
(`Hub.Application/WhatsApp/WhatsAppTemplateService.cs:32-38`).

Que el handler genérico no persista nada afecta a **todos** los eventos de dominio del Hub, no solo a
este módulo. Es un defecto aparte (§11) y no se corrige dentro de este cambio.

### 2.3 El modelo del SPA declara campos que el API no envía

`NodePacsAssignment` en `features/nodes/models/node.models.ts:11-18` declara `assignedAt`,
`lastCEchoAt`, `lastCEchoSuccess` y `cEchoIntervalSeconds`. El DTO del Hub solo envía `pacsId`,
`isActive` e `inheritedFromHub` (`NodeMappingProfile.cs:45-50`). Por eso el diálogo siempre muestra un
intervalo de C-ECHO de 300 s (`pacs-assign-dialog.component.ts:144`), sea cual sea el guardado. La
entrega 1 alinea el contrato.

---

## 3. Flujo propuesto

```
Hoy
  Asignar A          → fila A1 (activa)
  Desvincular A      → A1 inactiva
  Asignar A          → fila A2 (activa)                ← C1
  Diálogo: -A +B     → PUT B ‖ DELETE A en paralelo    ← C3: uno de los dos da 500
  GET nodo           → A1, A2, B (inactivas incluidas)  ← C2

Propuesto
  Asignar A          → fila A1 (activa)                 + auditoría «asignado» con snapshot
  Desvincular A      → A1 inactiva                      + auditoría «desvinculado»
  Asignar A          → A1 reactivada, C-ECHO limpio      + auditoría «reasignado»
  Diálogo: -A +B     → PUT /api/nodes/{id}/pacs  { desired: [B] }  → una transacción, un push
  GET nodo           → solo B (las activas), cada una con su id y su propio C-ECHO
```

---

## 4. Diseño por capa (entrega 1)

### 4.1 Dominio

**`NodePacsAssignment`** (`Hub.Domain/Aggregates/Nodes/NodePacsAssignment.cs`):

```csharp
// Reactivar en vez de crear: la conectividad es del par (nodo, PACS), no del periodo,
// y una fila por periodo rompía a todos los consumidores que indexan por PacsId.
public void Reactivate(bool inheritedFromHub, int cEchoIntervalSeconds)
{
    IsActive = true;
    AssignedAt = DateTime.UtcNow;
    InheritedFromHub = inheritedFromHub;
    CEchoIntervalSeconds = cEchoIntervalSeconds;

    // El veredicto anterior a la desvinculación ya no describe nada: el nodo dejó de
    // sondear ese destino. Mostrarlo inventaría un estado hasta el próximo ciclo.
    LastCEchoAt = null; LastCEchoSuccess = null; LastCEchoLatencyMs = null;
    LastCEchoError = null; LastCEchoErrorReason = null;

    UpdatedAt = DateTime.UtcNow;
}
```

**`Node.AssignPacs`** (`Node.cs:211-221`) devuelve qué pasó, para que la aplicación audite solo los
cambios reales:

```csharp
public PacsAssignmentChange AssignPacs(string pacsId, bool inheritedFromHub = false, int cEchoIntervalSeconds = 300)
{
    // Con datos heredados puede haber varias filas del mismo PacsId: se prefiere la
    // activa y, si no hay, la más reciente. Las demás quedan muertas e invisibles.
    var existente = _pacsAssignments
        .Where(a => a.PacsId == pacsId)
        .OrderByDescending(a => a.IsActive).ThenByDescending(a => a.AssignedAt)
        .FirstOrDefault();

    if (existente is { IsActive: true }) return PacsAssignmentChange.None;

    if (existente is not null)
        existente.Reactivate(inheritedFromHub, cEchoIntervalSeconds);
    else
        _pacsAssignments.Add(NodePacsAssignment.Create(Id, pacsId, inheritedFromHub, cEchoIntervalSeconds));

    UpdatedAt = DateTime.UtcNow;
    AddDomainEvent(new PacsAssignedToNodeEvent(Id, pacsId, inheritedFromHub));
    return existente is null ? PacsAssignmentChange.Created : PacsAssignmentChange.Reactivated;
}
```

`UnassignPacs` mantiene su lógica (`Node.cs:223-232`) y devuelve un `bool` («hubo cambio»). Si hubiera
dos filas activas del mismo PACS, que hoy no puede pasar por la guarda de `AssignPacs`, desactiva
todas.

Nuevo método de agregado para el diálogo, que aplica el conjunto completo sobre una sola carga:

```csharp
public IReadOnlyList<(string PacsId, PacsAssignmentChange Change)> SyncPacs(
    IReadOnlyCollection<(string PacsId, int CEchoIntervalSeconds)> desired)
```

`SyncPacs` desvincula las asignaciones activas **no heredadas** que no están en `desired` y asigna o
reactiva las que sí están. Las heredadas del Hub (`InheritedFromHub`) no se tocan desde el diálogo,
igual que hoy (el diálogo las bloquea en `pacs-assign-dialog.component.ts:158`).

**Lo que cubre de paso:** la herencia global (`Hub.Infrastructure/Services/PacsInheritanceService.cs:40`
y `65`) pasa por el mismo `AssignPacs`, así que también reactiva en vez de duplicar.

### 4.2 Aplicación

`NodeService` (`Hub.Application/Nodes/NodeService.cs`):

1. **`SyncPacsAsync(nodeId, request, actor)`**, que es nuevo:
   - una carga con `GetWithPacsAssignmentsAsync`;
   - valida que cada `pacsId` exista y no esté eliminado; si alguno falla, responde 400 y no aplica
     nada;
   - llama a `node.SyncPacs(...)`;
   - escribe **un `HubAuditLog` por cambio real**;
   - hace **un** `SaveChangesAsync` y encola **un** push `Config` y **un** `Pacs` al nodo, en lugar
     de uno por petición.
2. **`AssignPacsAsync` y `UnassignPacsAsync`** se conservan, porque son el contrato público, y se
   reescriben sobre el mismo flujo con auditoría.
3. **Concurrencia.** `DbUpdateConcurrencyException` se captura en el servicio y sale como resultado
   de conflicto, que el controlador traduce a **409**. Se descarta reintentar en silencio: en el
   diálogo, el usuario decidió sobre un estado que ya cambió, y reintentar podría deshacer el cambio
   de otro usuario. Con el endpoint de sincronización, el diálogo ya no compite contra sí mismo; el 409
   solo aparece si otro usuario, o un heartbeat, escribió en ese instante. La UI muestra «el nodo
   cambió, recargue» y vuelve a pedir el nodo.
4. **`PacsServerService.UnassignFromAllNodesAsync`** (`Hub.Application/PacsServers/PacsServerService.cs:118-135`)
   también audita cada desvinculación, con motivo «PACS eliminado».

**Auditoría:** el registro se escribe en la misma transacción que el cambio. O quedan los dos, o
ninguno.

```csharp
await auditRepository.AddAsync(HubAuditLog.Create(
    AuditEventType.NodePacsAssignmentChanged,      // valor nuevo del enum
    action: change switch { Created => "PACS asignado", Reactivated => "PACS reasignado", _ => "PACS desvinculado" },
    userId: actor.UserId, userName: actor.UserName, correlationId: actor.CorrelationId,
    entityId: assignment.Id, entityType: "NodePacsAssignment",
    details: JsonSerializer.Serialize(new {
        nodeId, pacsId, pacs.Name, AeTitle = pacs.AeTitle.Value, pacs.HostName, pacs.Port,
        reason, inheritedFromHub })), ct);
```

- **No necesita migración:** `event_type` se guarda como texto (`varchar(64)`, comprobado en la base
  local), así que un valor nuevo del enum no cambia el esquema.
- **No es PHI:** son datos de infraestructura (nombre, AE, host y puerto del PACS). El snapshot es lo
  que permite reconstruir «qué PACS estuvo asignado a qué nodo y cuándo», sin depender del catálogo
  vivo.
- **Quién actúa:** hoy ningún servicio de aplicación recibe el usuario. Se introduce un
  `AuditActor(UserId, UserName, CorrelationId)` que el controlador arma con los claims y el
  `X-Request-Id`, igual que ya hace `NodesController` para los bootstrap tokens
  (`Hub.Api/Controllers/NodesController.cs:199`). Para la herencia global, el actor es «sistema».

### 4.3 API

| Cambio | Detalle |
|---|---|
| **Nuevo** `PUT /api/nodes/{id}/pacs` | Cuerpo `{ "assignments": [{ "pacsId": "...", "cEchoIntervalSeconds": 300 }] }`, que es el conjunto deseado de PACS no heredados. Responde `204` (el SPA ya recarga el nodo al cerrar el diálogo), `404` si no existe el nodo o algún PACS (sin aplicar nada, igual que los endpoints sueltos) y `409` ante concurrencia. Usa la misma política `ManageEdgeNodes` |
| `PUT` y `DELETE /api/nodes/{id}/pacs/{pacsId}` | Se mantienen con la nueva semántica: reactivar, auditoría y 409 |
| `NodeDto.PacsAssignments` | Devuelve **solo las activas**. Es un cambio de semántica, documentado en el PR |
| `NodePacsAssignmentDto` | Agrega `id`, `assignedAt`, `cEchoIntervalSeconds`, `lastCEchoAt`, `lastCEchoSuccess`, `lastCEchoLatencyMs`, `lastCEchoError` y `lastCEchoErrorReason`. Así queda alineado con lo que el SPA ya declara (§2.3) |

**Consumidores de `NodeDto` revisados:**

- el detalle del nodo y el diálogo, ambos en el SPA;
- `study-requeue-dialog.component.ts:72`, que ya filtra por `isActive`, así que no le afecta;
- `DashboardService.cs:69`, que arma su propio `NodeDto` sin asignaciones.

El nodo no consume `NodeDto`: recibe sus destinos por `EdgeNodeService.cs:529` y
`NodePacsDestinationPushService.cs:34`, que ya filtran por `IsActive`.

**Alternativa descartada para C3:** que el SPA mande las peticiones **en secuencia** (`concatMap`) en
lugar de `forkJoin`. Es más barato: un cambio de tres líneas, sin endpoint nuevo. Pero:

- deja el guardado no atómico: si falla la tercera de cinco, el nodo queda a medias;
- multiplica los push al nodo, porque cada petición encola el suyo;
- sigue expuesto a la carrera con el heartbeat en cada petición.

Sirve como **mitigación inmediata** si hace falta un parche antes de la 1.4.3; no como corrección.

### 4.4 Consumidores (defensas para los datos heredados)

Hasta que la entrega 2 consolide, las instalaciones conservan filas duplicadas. Para que no rompan
nada:

| Archivo | Hoy | Cambio |
|---|---|---|
| `Hub.Application/Edge/NodePacsEchoWriter.cs:56` | `ToDictionary(a => a.PacsId)` lanza con duplicados y se pierde todo el reporte (C4) | Indexar solo las **activas**, con `GroupBy` y la más reciente como desempate. Un destino sin asignación activa no se persiste, igual que hoy uno sin asignar |
| `Hub.Application/Edge/NodePacsEchoQuery.cs:50-52` | Reconstruye el estado con las inactivas | Filtrar `IsActive` |
| `Hub.Application/Studies/StudyInfrastructureService.cs:43-44` | `FirstOrDefault` sin `IsActive`: puede tomar una fila histórica | Preferir la activa |

### 4.5 UI (SPA)

| Archivo | Cambio |
|---|---|
| `node-detail-page.component.html:116` | `track pa.id` en lugar de `pa.pacsId` |
| `node-detail-page.component.html:117-118` | El nombre sigue saliendo del catálogo. Si el PACS ya no está, la fila muestra «PACS eliminado», nunca el id crudo; con solo activas no debería pasar, pero se cubre. El estado C-ECHO sale del reporte vivo cuando existe y, si no, de los `lastCEcho*` de la propia asignación. Así sobrevive a un reinicio del Hub |
| `pacs-assign-dialog.component.ts:132-146` | El mapa se arma con las asignaciones activas, ya garantizado por el API, y el intervalo real llega en el DTO |
| `pacs-assign-dialog.component.ts:176-210` | Un solo `PUT /api/nodes/{id}/pacs` con el conjunto deseado, en lugar del `forkJoin`. Ante un 409: toast «El nodo cambió mientras editaba; se recargaron sus asignaciones» y recarga |
| `node.models.ts:11-18` | Agrega `id` y los campos de C-ECHO que el API empieza a enviar |

---

## 5. Lo que la entrega 1 no hace, a propósito

- **No borra filas.** Las inactivas duplicadas quedan en la tabla, invisibles e inofensivas: el API
  no las devuelve, los consumidores las ignoran y `AssignPacs` reactiva la más reciente. Así la
  entrega 1 es **totalmente reversible**: volver a la 1.4.2 deja los datos como estaban.
- **No toca el esquema.** No hay migración ni ADR. Lo nuevo (un valor del enum de auditoría y un
  endpoint) no cruza fronteras de módulo ni de schema.
- **No muestra historial en pantalla.** El historial vive en `HubAuditLog`. Si se pide verlo, va en un
  endpoint aparte que lea la auditoría (§10, pregunta 1).

---

## 6. Entrega 2 (con ADR previa): consolidación e índice único

> **Nota (2026-12-06):** por indicación del líder técnico, esta entrega se fusiona con la entrega 1 en la 1.4.3. La decisión y sus condiciones están en [ADR-002](../03-architecture/adr/ADR-002-unicidad-de-la-asignacion-nodo-pacs.md), en `propuesta`. Elige consolidar dentro de la migración, no en el arranque, porque `MigrateAsync` corre antes que los sembrados. El argumento «por qué esperar» de abajo queda superado por esa indicación.

Su objetivo es que duplicar sea **imposible por construcción**, no solo evitado por el código.

1. **ADR-002** «Unicidad de la asignación nodo–PACS». Es un cambio de esquema y por las reglas del
   proyecto la ADR va antes del código.
2. **Respaldo de la base** antes de actualizar. El paso 05 del instalador hoy respalda los binarios,
   no la base (`setup/hub/bin/05-Deploy-Package.ps1`). Se agrega un `pg_dump` al paso, o como mínimo
   una instrucción en el runbook.
3. **Consolidación de datos**, idempotente. Por cada `(node_id, pacs_id)`:
   - conserva la fila activa o, si no hay, la de `assigned_at` más reciente;
   - borra el resto;
   - escribe un `HubAuditLog` por grupo consolidado, con cuántas filas se quitaron.

   Va como paso del arranque, con el patrón de `Hub.Persistence/Seed/*`, o dentro de la migración que
   crea el índice, con `migrationBuilder.Sql`. Elegir entre las dos es parte de la ADR: en la
   migración queda atada al esquema y su `Down` no puede devolver lo borrado; en el arranque se audita
   mejor, pero queda código que corre en cada inicio.
4. **Migración** que reemplaza el índice no único `(NodeId, PacsId, IsActive)`
   (`Hub.Persistence/Configurations/NodePacsAssignmentConfiguration.cs:23`) por uno **único**
   `(node_id, pacs_id)`. Solo se puede aplicar después de consolidar: en una sede con duplicados, la
   migración fallaría.

**Por qué esperar:** la consolidación es la **única pieza irreversible** de toda la corrección, porque
borra filas. Conviene que la 1.4.3 demuestre en las sedes que reactivar funciona antes de borrar
datos.

---

## 7. Pruebas (entrega 1)

En `tests/Dicom.Edge.Hub.Tests`, con el fixture `HubSqliteFixture` que ya usan
`NodePacsEchoPersistenceTests` y `NodeAeTitleMirrorTests`. Hoy ninguna prueba cubre la reasignación.

| Prueba (nombre propuesto) | Qué demuestra | Cubre |
|---|---|---|
| `AssignPacs_after_unassign_reactivates_same_row` | Desvincular y reasignar deja **una** fila, con el mismo `Id`, activa y con el C-ECHO limpio | C1 |
| `AssignPacs_when_active_is_noop_and_reports_None` | No se duplica ni se audita si ya está activa | C1 |
| `AssignPacs_with_legacy_duplicates_reactivates_most_recent` | Con dos inactivas heredadas, reactiva la más reciente y no crea una tercera | C1, datos viejos |
| `SyncPacs_applies_mixed_changes_in_one_save` | El diálogo con −A +B aplica los dos cambios y emite un solo push | C3 |
| `SyncPacs_ignores_inherited_assignments` | No desvincula las heredadas del Hub | C3 |
| `SyncPacs_concurrent_write_returns_conflict` | Dos contextos leen el nodo, el primero guarda y el segundo recibe conflicto (409), no excepción | C3 |
| `NodeDto_excludes_inactive_assignments` | El DTO solo trae activas, con `id` y `lastCEcho*` | C2 |
| `EchoWriter_persists_with_legacy_duplicates` | Un reporte C-ECHO con duplicados heredados se persiste sin lanzar y en la fila activa | C4 |
| `EchoQuery_rebuild_ignores_inactive` | Tras «reiniciar» (store vacío), el estado reconstruido no incluye inactivas | C4 |
| `Assign_unassign_reassign_writes_three_audit_entries_with_snapshot` | Tres `HubAuditLog` con nombre, AE, host y puerto del PACS, el usuario y el `correlationId` | auditoría |
| `DeletePacs_audits_each_unassignment` | Eliminar un PACS asignado a dos nodos deja dos registros con motivo «PACS eliminado» | A10 |

En el SPA (Jest/Karma, según el repo):

- `node-detail-page`: con dos asignaciones del mismo PACS y distinto `id` pinta dos filas sin aviso;
  un PACS ausente del catálogo muestra «PACS eliminado».
- `pacs-assign-dialog`: un cambio mixto produce **una** llamada a `syncPacs`; ante un 409 recarga.

**Regresión de punta a punta:** la matriz A1–A13 y la carrera del diálogo, que hoy son scripts de la
sesión de análisis. Se pueden convertir en una prueba de integración HTTP (`WebApplicationFactory`)
si el repo la adopta. Si no, quedan como lista de verificación manual en el PR.

**Trazabilidad:** el repo no tiene matriz de trazabilidad versionada. Si se adopta, estas pruebas
cierran la cadena «defecto del punto 2 → `Node`/`NodeService`/`node-detail-page` → prueba».

---

## 8. Despliegue y efecto en las sedes

- **Al actualizar a 1.4.3**, las filas duplicadas desaparecen de la pantalla de inmediato, porque el
  API solo devuelve las activas. No hace falta tocar la base.
- **El C-ECHO vuelve a persistirse** en el siguiente ciclo del nodo. Tras eso, reiniciar el Hub ya no
  deja las filas en «Sin C-ECHO».
- **El nodo no cambia.** Ya recibía bien sus destinos (caso A13) y el contrato de edge no se toca.
- **Sedes donde el PACS viejo quedó activo por C3:** la pantalla nueva lo mostrará como asignado,
  porque **lo está**, y el nodo lo tiene en su lista de destinos. Hay que avisarle al soporte que
  revise cada nodo tras actualizar y desvincule lo que sobre. Esto es corregir datos de operación, no
  un defecto de la versión.

---

## 9. Plan de trabajo y estimación (entrega 1)

| Bloque | Contenido | Días ideales |
|---|---|---|
| Dominio | `Reactivate`, `AssignPacs` con resultado, `SyncPacs` y sus pruebas | 1 |
| Aplicación y API | `SyncPacsAsync`, 409, `AuditActor`, auditoría explícita, endpoint nuevo, DTO ampliado y pruebas | 1.5 |
| Consumidores | Writer, query e infraestructura del estudio, con pruebas | 0.5 |
| SPA | Modelo, detalle, diálogo y specs | 1 |
| Verificación | Matriz A1–A13 y carrera del diálogo contra el paquete sellado, y notas de versión | 0.5–1 |
| **Total** | | **4.5–5** |

Va en una rama (`fix/pacs-assignment-reactivation`) y un PR. El dominio y la API no se separan porque
el endpoint nuevo no tiene sentido sin `SyncPacs`. El 409 del alta con AE duplicado (H2 del punto 1)
**no** entra aquí: es otro defecto y otro PR, aunque se refuerzan.

---

## 10. Recomendación de arquitectura (cinco piezas)

Hay dos decisiones con ejes distintos, y cada una lleva sus cinco piezas.

### 10.1 Identidad de la asignación: reactivar contra fila por periodo

1. **Ejes:**
   - ¿una fila por par (nodo, PACS) o una por periodo de vigencia?
   - ¿dónde vive el historial: en la tabla de asignaciones, en una tabla de vigencias o en la
     auditoría?
2. **Opciones:**
   - (a) Borrar físicamente al desvincular.
   - (b) Fila por periodo, con snapshot o tabla de vigencias inmutable.
   - (c) **Reactivar, más auditoría con snapshot.**
   - (d1) Solo ocultar las inactivas.
   - (d2) No hacer nada.
3. **Premisas:**
   - La conectividad es del par, no del periodo — **confirmada** (comentario de diseño en
     `NodePacsAssignment.cs:20-26`).
   - Ningún registro clínico referencia la asignación: los estudios guardan `TargetPacsId` —
     **confirmada**.
   - Nadie necesita ver el historial de vigencias en la pantalla del nodo; basta con reconstruirlo
     desde la auditoría — **supuesta**: preguntar a Isaac o al cliente.
4. **Qué la invierte:** que una auditoría o regulación externa exija «a qué PACS enviaba el nodo X el
   día D» como dato de primera clase y consultable. Entonces gana (b), y lo que se corrige es la clave
   de los consumidores, no la reactivación.
5. **Reversibilidad:** alta. En la entrega 1 no se toca el esquema ni se borra nada. Pasar a (b) más
   adelante es posible: la auditoría con snapshot ya contiene los periodos para poblar una tabla de
   vigencias.

**Descartadas:**

- (a), porque pierde el rastro y contradice la línea del repo de no borrar filas referenciables.
- (d1), porque es un parche visual: deja vivos C3 y C4.
- (b), por ahora, porque agrega esquema para un requisito que nadie ha pedido y no arregla por sí
  sola los consumidores.

### 10.2 Escritura del diálogo: sincronización atómica contra peticiones sueltas

1. **Ejes:**
   - ¿quién define el estado final: el cliente (conjunto deseado) o el servidor aplicando deltas?
   - ¿una transacción por guardado o una por cambio?
2. **Opciones:**
   - (a) **Endpoint de sincronización con el conjunto deseado.**
   - (b) El SPA serializa las peticiones (`concatMap`).
   - (c) El servidor reintenta ante concurrencia.
   - (d) Quitar `UpdatedAt` como token de concurrencia.
3. **Premisas:**
   - El diálogo es el único cliente que hace cambios múltiples — **confirmada**
     (`pacs-assign-dialog` es el único llamador de `assignPacs` y `unassignPacs`).
   - Pocos usuarios editan el mismo nodo a la vez — **supuesta**.
4. **Qué la invierte:**
   - Si aparecieran integraciones externas que asignen PACS de uno en uno (por ejemplo, un
     aprovisionamiento automático), los endpoints sueltos con 409 seguirían haciendo falta. Por eso se
     conservan.
   - Si el nodo dejara de compartir el agregado con los heartbeats (telemetría en otra tabla), (c)
     sería suficiente.
5. **Reversibilidad:** media. El endpoint nuevo es superficie pública que hay que sostener; quitarlo
   después es un cambio incompatible para quien lo use, aunque hoy solo lo usaría el SPA. (b) es la
   más reversible, pero no da atomicidad.

**Descartadas:**

- (b) como solución final, porque no es atómica y multiplica los push; queda solo como mitigación
  inmediata.
- (c), porque reintentar a ciegas puede pisar el cambio de otro usuario.
- (d), porque elimina la protección contra ediciones simultáneas para todo el nodo.

**Costo explícito de la recomendación:**

- **Superficie pública nueva:** `PUT /api/nodes/{id}/pacs` y un DTO de asignación más ancho, que hay
  que mantener.
- **Contrato que cambia de semántica:** `NodeDto.PacsAssignments` deja de incluir inactivas. Hoy solo
  lo consume el SPA, pero queda escrito en las notas de versión.
- **Acoplamiento:** los servicios de aplicación empiezan a recibir un `AuditActor`. Es un patrón nuevo
  en el Hub; si se adopta, conviene usarlo igual en el resto de escrituras auditadas.
- **Formato de `details`:** el JSON de auditoría se vuelve un formato que alguien leerá. Hay que
  mantenerlo estable.

### ¿Choca con alguna ADR vigente?

No. La única ADR del repo es **ADR-001** (autenticidad de los paquetes de entrega, `propuesta`, no
implementada) y no trata nada de esto. La entrega 1 **no requiere ADR**: no hay esquema ni dependencia
nueva, ni PHI, ni frontera de módulo. La entrega 2 **sí la requiere** (índice único y borrado de datos):
ADR-002 antes del código.

---

## 11. Preguntas abiertas y hallazgos fuera de alcance

**Preguntas para decidir antes de implementar:**

1. ¿Alguien necesita ver en pantalla el historial de asignaciones de un nodo? Si la respuesta es sí,
   se agrega un endpoint de lectura sobre `HubAuditLog` (entrega 1.1); si es no, basta la auditoría.
2. La herencia global (`PacsInheritanceService`) vuelve a asignar un PACS global que un usuario
   desvinculó a mano, si se ejecuta otra vez para ese nodo. Pasa hoy y seguirá pasando con la
   reactivación. ¿Es lo deseado, o un PACS global desvinculado a mano debe respetarse?
3. ¿Se hace editable el AE Title de un PACS? Ver la nota del punto 1 en el análisis: hoy se recomienda
   un 409 claro y dejar la edición como decisión de producto.

**Hallazgos fuera de alcance**, que se proponen aparte y no se corrigen en este cambio:

- **La auditoría genérica de eventos de dominio no persiste nada** (§2.2). Afecta a todos los eventos
  del Hub. No es una fuga de PHI, pero es un hueco de auditoría: el código y su comentario prometen
  un rastro que no existe.
- **Heartbeat contra token de concurrencia:** la carrera de `Node.UpdatedAt` también tumba heartbeats
  con 500 (H4 del análisis). La entrega 1 la resuelve para el diálogo; para el heartbeat y la
  telemetría queda en el plan del punto 1.
