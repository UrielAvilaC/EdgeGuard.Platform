# PACS destino del estudio: análisis y plan de registro y muestra

Fecha: 2026-12-16 · Estado: decidido en [ADR-003](../03-architecture/adr/ADR-003-registro-de-envio-por-destino-pacs.md) (propuesta), sin implementar

## Síntoma

En el detalle del estudio, la sección **PACS Destino** siempre muestra `—`, aunque el
estudio se haya enviado. «Enviado a PACS» sí muestra la fecha.

## Diagnóstico

El dato se pierde en tres puntos y, además, el modelo no puede representarlo bien.

| # | Dónde | Qué pasa |
|---|---|---|
| 1 | Hub, `Study.TargetPacsId` | Solo lo escriben `MarkQueuedForPacs` —que **nadie llama**— y `MarkRequeuedManually` (reenvío manual). En el flujo normal nunca se escribe. |
| 2 | Hub, `EdgeNodeService.ProcessStudyPacsStatusAsync` | El aviso del nodo trae `TargetPacsAeTitle`, pero el Hub solo lo usa para un log y lo descarta. |
| 3 | Nodo, `StudyPipeline` | Envía en paralelo a **todos** los destinos resueltos, pero al Hub solo le reporta el AE del primero (`destinations[0]`) y un estado global: `SentToPacs` si **al menos uno** aceptó. Un fallo parcial queda oculto. |
| 4 | Hub, reenvío manual | Con varios PACS guarda los ids unidos por coma (`"id1,id2"`) en una columna de un solo valor. `StudyInfrastructureService` busca ese texto como un id, no lo encuentra y la pantalla muestra los ids crudos. |
| 5 | Nodo, `study_transfers` | La tabla existe en el esquema del nodo, pero nada escribe en ella. |

La causa de fondo: **el ruteo es de N destinos y el Hub modela uno solo**. Aunque se tapen los
puntos 1 y 2, la pantalla mostraría el primer PACS como si fuera el único, y un estudio que
llegó a un PACS y falló en otro se vería como «enviado».

## Opciones

| Opción | Qué hace | Veredicto |
|---|---|---|
| A. Guardar el AE que ya llega | En `ProcessStudyPacsStatusAsync`, resolver `TargetPacsAeTitle` a un `PacsServer` y escribir `TargetPacsId`. | **Descartada como solución**: se arregla en un día, pero sigue mostrando un solo PACS y oculta los envíos parciales. Sirve como respaldo para nodos viejos (ver «Compatibilidad»). |
| B. Registro por destino | Una fila por (estudio, PACS) en el Hub con estado, intentos, último error y fecha de envío. El nodo reporta el resultado de cada destino. | **Recomendada.** Es el único que refleja lo que pasó y permite reintentar o diagnosticar un destino concreto. |
| C. Deducirlo en el Hub desde las reglas de ruteo | El Hub calcula a qué PACS *debería* haber ido. | **Descartada**: muestra una intención, no un hecho. Si la regla cambió o el nodo tenía otra configuración, miente. |

## Diseño propuesto (opción B)

### Registro en el Hub

Nueva entidad `StudyPacsDelivery`, hija del agregado `Study`. Tabla `study_pacs_deliveries`:

| Columna | Nota |
|---|---|
| `id` | |
| `study_id` | FK al estudio |
| `pacs_id` | FK lógica a `pacs_servers`; nullable si el AE ya no existe en el Hub |
| `pacs_ae_title` | Copia del AE al momento del envío: el PACS puede renombrarse o borrarse después |
| `node_id` | Nodo que hizo el envío |
| `status` | `Queued` · `Sending` · `Sent` · `Failed` |
| `attempts`, `last_error`, `sent_at`, `updated_at` | |

Índice único `(study_id, pacs_id)` cuando `pacs_id` no es nulo.

`Study.PacsStatus` deja de ser independiente: se **deriva** de sus entregas. `TargetPacsId` queda
obsoleto; se conserva una versión para leer datos viejos y se retira después.

`last_error` guarda solo el error de transporte o el estado DICOM. Nunca el dataset ni
identificadores del paciente.

### Contrato nodo → Hub

`StudyPacsStatusNotifyRequest` gana un campo opcional `Destinations`: lista de
`{ PacsId, AeTitle, Status, Error, SentAt }`. El nodo lo llena al empezar (`Sending` por destino)
y al terminar (resultado de cada destino). `TargetPacsAeTitle` se mantiene por compatibilidad.

### Compatibilidad y orden de despliegue

- **Primero el Hub, después los nodos.** El Hub nuevo acepta avisos sin `Destinations`: en ese
  caso resuelve `TargetPacsAeTitle` a un PACS (opción A) y crea una sola entrega. Un nodo viejo
  sigue funcionando y la pantalla muestra al menos el PACS principal.
- **Estudios anteriores:** el dato nunca se guardó, así que no hay forma de recuperarlo. La
  pantalla mostrará «Sin registro de destino» en vez de `—`.
- **Reenvío manual:** `MarkRequeuedManually` crea una entrega `Queued` por cada PACS elegido, en
  vez de unir los ids con coma.

### Muestra

`GET /api/studies/{id}/infrastructure` devuelve `destinations[]`. En el detalle, «PACS Destino»
pasa a ser una lista con una fila por PACS:

```
PACS Destino
  ● PACS Central (CENTRAL_AE)     Enviado · hace 5 min
  ● PACS Respaldo (BACKUP_AE)     Falló · 3 intentos     [ver error]
```

El punto de color reutiliza el veredicto de alcanzabilidad que ya se calcula por par nodo–PACS.
La lista del estudio puede mostrar un indicador de «envío parcial».

## Plan de trabajo

| Paso | Qué | Dónde |
|---|---|---|
| 1 | ADR-003 en `propuesta`: registro por destino, contrato y regla del estado agregado | `docs/03-architecture/adr/` |
| 2 | Entidad, configuración EF y migración `study_pacs_deliveries`. Hay que verificar el nombre con el patrón vigente: van contra `edgeguard_db`, no contra `hub_design`. | Hub Domain y Persistence |
| 3 | Campo `Destinations` en el contrato y tolerancia a avisos viejos | `Dicom.Edge.Contracts`, `EdgeNodeService` |
| 4 | El nodo reporta por destino; `StudyPipeline` deja de colapsar a `destinations[0]` | Nodo Processing |
| 5 | Reenvío manual con una entrega por PACS | `StudyResendService`, `Study` |
| 6 | DTO y pantalla con la lista por destino | Hub Api y SPA, detalle del estudio |
| 7 | Pruebas: dominio (derivación del estado), servicio (con y sin `Destinations`), pipeline del nodo, componente | Hub.Tests, Node.Tests, `ng test` |

Pasos 2 a 7 en una rama por capa, o una sola rama si la migración y el contrato deben ir juntos.
El orden de merge sigue el de despliegue: el Hub antes que el nodo.

## Decisiones tomadas

1. **Estado agregado con envío parcial: «Enviado» más un indicador de destinos fallidos**
   (2026-12-16). Se descartó un estado nuevo `PartiallySent` porque cambia un enum que ya
   consumen filtros, reportes y notificaciones. El estado sigue respondiendo «¿llegó al PACS?»
   y el indicador, «¿falta algún destino?». Ver ADR-003.
2. **Versión.** Es un cambio de esquema y de contrato, así que va en una 1.6.0, no en un
   parche.

## Lo que no se revisó

- Que el `Id` del PACS que usa el nodo (sincronizado desde el Hub) sea el mismo que
  `PacsServer.Id` del Hub. El nodo lo recibe del Hub en `PacsDestinationsController`, pero no
  encontré el mapeo del lado del Hub. Hay que confirmarlo en el paso 3: si no coinciden, la
  entrega se resuelve por AE.
- El flujo de `PacsBackfillService`, que también reenvía estudios y tendría que reportar por
  destino.
