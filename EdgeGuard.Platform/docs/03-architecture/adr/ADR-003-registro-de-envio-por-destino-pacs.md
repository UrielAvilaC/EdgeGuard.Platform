# ADR-003 — Registro del envío por destino PACS

## Contexto

En el detalle del estudio, la sección **PACS Destino** del Hub siempre muestra `—`. El análisis
completo está en [study-pacs-destination-plan.md](../../10-remediation/study-pacs-destination-plan.md).
Los hechos que fuerzan la decisión:

- **El ruteo del nodo es de N destinos.** `StudyPipeline` resuelve los destinos por reglas, o
  todos los PACS habilitados por defecto, y envía a cada uno en paralelo.
- **El Hub modela un solo destino.** `Study.TargetPacsId` es una columna de un valor, y
  `Study.PacsStatus` un único estado de envío.
- **El nodo colapsa el resultado.** Al Hub solo le reporta el AE del primer destino
  (`destinations[0]`) y un estado global: `SentToPacs` si al menos uno aceptó. Un envío que falla
  en un PACS y entra en otro se ve como completo.
- **El Hub descarta incluso lo que recibe.** `ProcessStudyPacsStatusAsync` usa
  `TargetPacsAeTitle` solo para un log. `MarkQueuedForPacs`, el único método que escribe
  `TargetPacsId` en el flujo normal, no lo llama nadie.
- **El reenvío manual no cabe en el modelo.** `MarkRequeuedManually` une los ids de varios PACS
  con coma en esa misma columna, y la pantalla muestra los ids crudos.
- **Hay nodos desplegados que hablan el contrato actual.** Hub y nodos se actualizan por separado
  y no a la vez.

## Decisión

El Hub registra **una entrega por cada par (estudio, PACS)** en la tabla nueva
`study_pacs_deliveries`, hija del agregado `Study`. El nodo reporta el resultado **de cada
destino** en un campo opcional `Destinations` de `StudyPacsStatusNotifyRequest`.

Cuando al menos un destino acepta el estudio, su estado agregado es **Enviado**. Los destinos
fallidos se exponen como un **indicador** (`failedDestinationCount`), no como un estado aparte.

## Justificación

Es la única opción que guarda lo que de verdad pasó en cada destino. Con eso la pantalla dice a
dónde llegó el estudio y a dónde no, y se puede diagnosticar o reenviar un destino concreto.

Alternativas descartadas:

- **Guardar en `TargetPacsId` el AE que ya llega del nodo.** Se arregla en un día, pero sigue
  mostrando un solo PACS como si fuera el único, y deja oculto el envío parcial. Se conserva solo
  como respaldo para nodos que aún no reporten `Destinations`.
- **Deducir los destinos en el Hub a partir de las reglas de ruteo.** Mostraría a dónde *debía* ir
  el estudio, no a dónde fue. Si la regla cambió después, o el nodo tenía otra configuración
  sincronizada, la pantalla miente sin que nadie lo note.
- **Un estado nuevo `PartiallySent` para el envío parcial.** Es más explícito, pero cambia un enum
  que ya consumen filtros, reportes, el dashboard y las notificaciones. Además mezcla dos
  preguntas en una. El estado responde «¿llegó al PACS?», y en un parcial sí llegó; el indicador
  responde «¿falta algún destino?». Así el cambio queda acotado al detalle del estudio y a un
  distintivo en la lista.
- **Reutilizar `pacs_send_audits`.** La tabla ya existe, pero nadie escribe en ella. Es un
  historial por intento: una fila nueva cada vez, `PacsId` obligatorio, y pertenece al agregado
  de PACS. Para saber el estado actual de cada destino habría que buscar el último intento por
  par, y el estado del estudio dependería de un agregado ajeno. Además no admite el caso de un
  nodo viejo, que solo manda el AE. Se deja como está; llenarla como historial es otra decisión.

## Implicaciones

- **Esquema nuevo en el Hub.** La tabla `study_pacs_deliveries` lleva estas columnas:
  - `study_id`, `pacs_id` (nullable) y `pacs_ae_title`;
  - `node_id`, `status`, `attempts`, `last_error`, `sent_at` y `updated_at`.

  Tiene un índice único `(study_id, pacs_id)` donde `pacs_id` no es nulo. El AE se copia al
  momento del envío porque el PACS puede renombrarse o borrarse después.
- **`Study.PacsStatus` pasa a ser derivado** de sus entregas:
  - **Enviado** si alguna entregó;
  - **Fallido** si todas fallaron;
  - **Enviando** o **En cola** mientras alguna siga en curso.

  Deja de moverse por su cuenta, y `AdvancePacs` se reescribe sobre esa regla.
- **`TargetPacsId` queda obsoleto.** Se mantiene una versión para leer estudios anteriores y se
  retira con una migración posterior.
- **Contrato nodo → Hub ampliado.** `Destinations` se vuelve superficie pública que se sostiene
  mientras haya nodos que lo envíen. El Hub debe seguir aceptando avisos sin `Destinations`: en ese
  caso resuelve `TargetPacsAeTitle` a un `PacsServer` y crea una sola entrega.
- **Orden de despliegue obligado: Hub primero, nodos después.** Un nodo nuevo contra un Hub viejo
  manda un campo que el Hub ignora y no pierde nada que hoy funcione. Aun así, los manuales de
  actualización lo deben decir.
- **Sin recuperación histórica.** Los estudios anteriores nunca guardaron el destino. Mostrarán
  «Sin registro de destino»; no hay migración de datos posible.
- **Factura:**
  - una fila más por estudio y destino;
  - una consulta adicional en el detalle del estudio;
  - el enum de estado del nodo y el del Hub siguen sin coincidir, y la traducción vive en
    `EdgeNodeService`.
- **Trabajo obligado en la implementación:**
  - `StudyPipeline` del nodo deja de colapsar a `destinations[0]`;
  - `PacsBackfillService` reporta por destino;
  - `MarkRequeuedManually` crea una entrega `Queued` por PACS elegido;
  - el detalle del estudio lista los destinos;
  - la lista de estudios muestra el indicador de destinos fallidos.
- **PHI.** `last_error` guarda solo el error de transporte o el estado DICOM, nunca el dataset ni
  identificadores del paciente. La tabla se relaciona con el estudio por su id interno, no por
  `StudyInstanceUID`. No abre un canal de salida nuevo: la información ya viaja del nodo al Hub
  en el mismo aviso.
- **Versión:** cambia el esquema y el contrato, así que se publica como versión menor (1.6.0), no
  como parche.
- **Relación con ADR-002:** la complementa, no la reemplaza. ADR-002 fija qué PACS tiene asignados
  un nodo; esta registra a cuáles de ellos se envió cada estudio.

## Estado

propuesta

## Fecha

2026-12-16

## Trazabilidad

- **Requisitos:** no hay requisito formal registrado en el repositorio (no existe matriz de
  trazabilidad). El origen es el reporte de que «PACS Destino» nunca se llena en el detalle del
  estudio.
- **Módulos:**
  - Hub: `Hub.Domain` (`Study`, entidad nueva `StudyPacsDelivery`), `Hub.Persistence` (tabla
    y migración), `Hub.Application` (`EdgeNodeService`, `StudyResendService`,
    `StudyInfrastructureService`) y `Hub.Api` (DTO de infraestructura).
  - Compartido: `Dicom.Edge.Contracts` (`StudyPacsStatusNotifyRequest`).
  - Nodo: `Node.Processing` (`StudyPipeline`), `Node.Configuration` (`StudyHubNotifier`) y
    `Node.Persistence` (`PacsBackfillService`).
  - SPA: detalle y lista de estudios.
- **Pruebas:** por escribir con la implementación:
  - derivación del estado agregado (todas entregadas, parcial, todas fallidas, en curso);
  - aviso con y sin `Destinations`;
  - reenvío manual con varios PACS;
  - reporte por destino en el pipeline del nodo;
  - componente del detalle.
- **Reemplaza:** —
- **Reemplazada por:** —
