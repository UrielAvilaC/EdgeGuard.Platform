# Análisis: CRUD de servidores PACS sobre IIS y reasignación PACS–nodo

**Fecha:** 2026-12-05, actualizado el 2026-12-06 con pruebas en local · **Base analizada:** `Production` @ `d249348` · **Estado:** análisis, sin cambios de código.

Este documento analiza dos defectos del módulo de servidores PACS que reportó el cliente. Las rutas son
relativas a `EdgeGuard.Platform/`. No contiene datos de pacientes: los logs del cliente no se han
copiado aquí y no deben copiarse.

| Punto | Defecto | Confianza en la causa | ¿Toca esquema o ADR? |
|---|---|---|---|
| 1 | El modal guarda y responde con error: editar PACS, eliminar PACS, dar de alta un PACS, editar nodo | **Hipótesis principal (WebDAV en IIS), sin confirmar.** En local se confirmaron dos causas de código que dan 500: el alta con AE repetido (siempre) y editar nodo en carrera con un heartbeat (rara). Ver «Pruebas en local» | No. ADR-001 (firma de paquetes, `propuesta`) no se ve afectada |
| 2 | Al reasignar un PACS desvinculado, las filas del historial «heredan» nombre, estado y error | **Confirmada en el código y reproducida en local** | Hay una solución que no toca el esquema (recomendada). El índice único opcional sí lo toca: necesita ADR antes |

---

## Pruebas en local (2026-12-06)

**Entorno.** El paquete sellado `edgeguard-hub-1.4.2` (el mismo binario y `wwwroot` que se entregan,
construido de `d249348`) corriendo en **Kestrel** con `ASPNETCORE_ENVIRONMENT=Production`, contra un
PostgreSQL 16 desechable en Docker. Las migraciones se aplicaron al arrancar. El nodo se simuló por el
API de edge (`POST /api/edge/token` → `register` → API key → `heartbeat` / `pacs-echo` /
`configuration`). Todos los datos son sintéticos (`QA_*`, `10.10.0.x`). El script de la matriz no está
en el repo: es de la sesión de análisis y se puede convertir en prueba de integración si se aprueba la
corrección.

**Qué demuestra este entorno y qué no.** Prueba el código y la base, **no IIS**: un `PUT`/`DELETE`
que funciona aquí y falla en la sede apunta al hospedaje (H1) o a los datos de la sede, no a la lógica.

### Punto 1 — escrituras

| Caso | Acción | Esperado | Obtenido | Lectura |
|---|---|---|---|---|
| P1 | Alta de PACS | 201 | **201** | El alta funciona con un AE nuevo |
| P2 | Alta con un AE que ya tiene un PACS vivo | 409 o 400 | **500** genérico. Log: `DbUpdateException`, `23505` sobre `ix_pacs_servers_ae_title` | **H2 confirmada.** El operador ve «No se pudo crear» sin saber por qué |
| P3 | Editar IP de un PACS | 2xx | **204** | El `PUT` funciona en Kestrel |
| P4 | Eliminar un PACS | 2xx | **204** | El `DELETE` funciona en Kestrel |
| P5 | Editar nodo | 2xx | **204** | Igual |
| P6 | Editar nodo con 8 heartbeats en paralelo, 10 rondas | 2xx | `PUT` 10/10 en 204; **heartbeats: 61 de 80 en 500** | Ver H4. Los heartbeats en paralelo de un mismo nodo no son realistas, pero muestran que el token de concurrencia se convierte en 500 |
| P6b | 60 `PUT` del nodo seguidos, contra un flujo continuo de heartbeats | 2xx | **59 en 204, 1 en 500** (`DbUpdateConcurrencyException` en `PUT /api/nodes/{id}`) | **H4 confirmada, pero rara**: hace falta que un heartbeat caiga entre la lectura y el guardado del `PUT` |
| A8 | P3, P4 y P5 con asignaciones duplicadas presentes | 2xx | **204/204/204** | Los duplicados del punto 2 **no** explican el punto 1 |

**H4 (nueva): el token de concurrencia de `Node.UpdatedAt` sale como 500.**
`NodeConfiguration.cs:14` declara `UpdatedAt.IsConcurrencyToken()`. Cualquier escritura del nodo
(heartbeat, telemetría, configuración aplicada, edición desde la UI) que se cruce con otra lanza
`DbUpdateConcurrencyException`. Nadie la captura ni reintenta, y el middleware la convierte en un 500.
En la prueba la perdió casi siempre el heartbeat, y una vez el `PUT` del usuario. Con el intervalo real
del heartbeat (60 s por omisión) la ventana es de milisegundos, así que **no explica un fallo
sistemático** de «editar nodo», pero sí un fallo esporádico. Corrección: capturarla y responder `409`
(la UI pide recargar), o reintentar una vez releyendo, en el `PUT`; y en el heartbeat, reintentar o
actualizar sin token (`ExecuteUpdate` de las columnas de telemetría).

**Qué dicen las pruebas sobre la causa del punto 1:**

- En Kestrel, editar PACS, eliminar PACS y editar nodo **funcionan**. El código de esas rutas no
  explica un fallo sistemático.
- Las dos causas de código que sí dan 500 (H2 y H4) **dejan una entrada `Error` «Unhandled exception
  processing…» en el log del Hub**. En los logs del cliente revisados (25-11 al 02-12) no hay ninguna.
  O la petición no llegó a la aplicación (H1, o un 401/403), o el fallo ocurrió fuera de esas fechas.
  Por eso sigue siendo imprescindible la fecha y hora del intento (ítem 0 de «Qué logs pedirle»).
- La hipótesis principal sigue siendo **H1 (WebDAV)**, ahora **por descarte**: no hay confirmación
  positiva. Se confirma con el log W3C de IIS (un 405 en `PUT`/`DELETE`) o con la matriz E1–E6 en la VM
  de QA con IIS.

### Punto 2 — asignaciones

| Caso | Acción | Esperado (corregido) | Obtenido hoy |
|---|---|---|---|
| A1 | Asignar PACS A | 1 fila activa | 1 fila activa |
| A2 | Desvincular | 0 filas visibles | **1 fila «Inactivo»** visible |
| A3 | Asignar, desvincular, asignar (×2) | 1 fila | **3 filas**: 2 inactivas, 1 activa |
| A4 | Renombrar el PACS asignado | — | Las 3 filas cambian de nombre: comparten `PacsId` |
| A6 | El nodo reporta C-ECHO con duplicados presentes | Estado persistido | `POST` 200, pero en el log: **`ArgumentException: An item with the same key has already been added`** en `NodePacsEchoWriter` → *Warning* «Could not persist the PACS echo report». Confirmado |
| A7 | Reiniciar el Hub y consultar `GET /api/nodes/{id}/pacs-echo` | Último estado | **404** «No PACS echo report received yet»: el estado vivía solo en memoria. Todas las filas quedan «Sin C-ECHO». Confirmado |
| A9 | Editar A, crear B, asignar B, desvincular A (el caso «lo editan y crean otro y siguen apareciendo») | Solo B | **A sigue en pantalla** (sus filas inactivas acumuladas) junto a B |
| A10 | Eliminar un PACS asignado (B), crear otro con el mismo AE y asignarlo | Solo el nuevo | El `DELETE` responde 204 aunque B estaba asignado, y su fila queda inactiva. **En la UI esa fila muestra el id crudo del PACS** (`20261206…-…`) en lugar del nombre, porque el PACS borrado ya no está en el catálogo |
| A11 | Alta con el AE de un PACS vivo | 409 | **500** (igual que P2) |
| A12 | 5 ciclos asignar/desvincular y una asignación final | 1 fila de A | **9 filas** de A: crece una por ciclo |
| A13 | Configuración que descarga el nodo | Cada destino una vez | **Correcta**: cada PACS activo una vez. El nodo no sufre los duplicados, porque `EdgeNodeService.cs:529` filtra por `IsActive` |

**Vista en la SPA** (navegador, mismo build): el detalle del nodo pinta 11 filas. Hay 9 «QA PACS A
renombrado · Sin C-ECHO» (8 «Inactivo» y 1 «Activo»), una fila con el id crudo del PACS eliminado y
«QA PACS B bis». Es el mismo cuadro que la captura del cliente. El aviso NG0955 de Angular no sale en
la consola porque el build de producción lo omite. El riesgo de reutilizar mal los nodos del DOM sigue
ahí.

**Lo que agregan las pruebas a la recomendación del punto 2:**

- **El caso A10 suma un requisito:** al eliminar un PACS, sus asignaciones deben salir de la vista del
  nodo (con la recomendación, solo se devuelven las activas, y eliminar ya desactiva). Si algún día se
  muestra historial, debe leerse del snapshot de la auditoría y no del catálogo vivo.
- **El AE Title no es editable** (`PacsServer.UpdateConfiguration`, `PacsServer.cs:100-115`). Por eso el
  operador «crea otro» en lugar de corregir el existente, y choca con H2. Hay dos salidas:
  - Responder `409` con un mensaje claro: «ya existe un PACS con ese AE; edítelo o elimínelo». Es
    barato y no cambia el contrato.
  - Hacer editable el AE, validando la unicidad. Cambia el contrato de `UpdatePacsServerRequest` y el
    push al nodo. Es una decisión de producto que hay que tomar con Uriel e Isaac antes de
    implementarla.

  **Se recomienda el 409** y se deja la edición del AE como pregunta abierta.

## Punto 1. No se puede editar, eliminar ni dar de alta un servidor PACS (tras reinstalar)

### Síntoma

Los modales «Editar Servidor PACS» y «Editar Nodo» abren y cargan bien, porque las lecturas (`GET`)
funcionan. Al guardar aparece un toast genérico. El cliente también reporta que no puede eliminar ni
dar de alta. `C:\inetpub\EdgeGuard\Hub\logs` está vacío.

### Qué peticiones fallan

| Acción en la UI | Petición | Política |
|---|---|---|
| Editar PACS | `PUT /api/pacs-servers/{id}` — `src/backend/Dicom.Edge.Hub.Api/Controllers/PacsServersController.cs:65` | `EditConfiguration` |
| Eliminar PACS | `DELETE /api/pacs-servers/{id}` — `PacsServersController.cs:89` | `EditConfiguration` |
| Alta de PACS | `POST /api/pacs-servers` — `PacsServersController.cs:57` | `EditConfiguration` |
| Editar nodo | `PUT /api/nodes/{id}` — `Controllers/NodesController.cs:86` | `ManageEdgeNodes` |

El patrón común es que **todas las escrituras fallan y todas las lecturas funcionan**. Editar y
eliminar usan `PUT` y `DELETE`. El alta usa `POST`, que se comporta distinto en IIS, así que
probablemente tiene otra causa (ver H2).

### Hipótesis (la principal, H1, sin confirmar)

**H1: el módulo WebDAV de IIS intercepta `PUT` y `DELETE` y responde `405 Method Not Allowed`.**
Explica editar PACS, editar nodo y eliminar PACS.

- El instalador no habilita WebDAV (`setup/hub/bin/03-Enable-IisFeatures.ps1:18-25`), pero tampoco lo
  neutraliza. Si el servidor ya tiene la característica *WebDAV Publishing* (es habitual cuando IIS
  aloja otros sitios, o cuando se instaló con «todas las características»), su `WebDAVModule` y su
  handler se registran a nivel servidor. Ganan la petición `PUT`/`DELETE` antes de que llegue a
  `AspNetCoreModuleV2`.
- El `web.config` del paquete es el que genera `dotnet publish`: no hay uno propio en el repo y el
  `.csproj` no lo personaliza (`src/backend/Dicom.Edge.Hub.Api/Dicom.Edge.Hub.Api.csproj`, sin
  `web.config` ni `IsTransformWebConfigDisabled`). El paso 05 solo comprueba que el archivo exista
  (`setup/hub/bin/05-Deploy-Package.ps1:163`). Ese `web.config` por defecto **no** quita
  `WebDAVModule`.
- Encaja con «después de reinstalar»: lo que cambia entre una instalación que funcionaba y una que no
  es la máquina o sus características de IIS, no el código.
- Encaja con que los logs del Hub estén vacíos (ver H3): la petición rechazada por WebDAV **nunca
  llega a la aplicación**, así que aunque Serilog escribiera, no habría nada que registrar. Solo la
  ve el log W3C de IIS.

**H2: el alta (`POST`) falla con un 500 porque el AE Title ya existe entre los PACS vivos.**

- `pacs_servers.ae_title` tiene un índice único filtrado `is_deleted = false`
  (`src/backend/Dicom.Edge.Hub.Persistence/Configurations/PacsServerConfiguration.cs:28-30`).
- `PacsServerService.CreateAsync` no comprueba duplicados antes de guardar
  (`src/backend/Dicom.Edge.Hub.Application/PacsServers/PacsServerService.cs:27-44`). La violación de
  unicidad sale como `DbUpdateException`, el middleware la convierte en un 500 genérico
  (`src/shared/Dicom.Edge.Diagnostics/Middleware/ExceptionHandlingMiddleware.cs:45-70`) y la UI
  muestra «No se pudo crear el servidor PACS»
  (`src/frontend/dicomedge-ui/src/app/features/pacs/services/pacs.facade.ts:85`).
- Es justo lo que haría un operador que no puede editar el PACS existente: intentar darlo de alta otra
  vez con el mismo AE (`POLAPACS`). Las validaciones del agregado (`PacsServer.Create`,
  `Domain/Aggregates/Pacs/PacsServer.cs:49-54`) también lanzan `ArgumentException` y terminan en 500,
  no en 400.

**H3: por qué `C:\inetpub\EdgeGuard\Hub\logs` está vacío.** Hay dos causas posibles, compatibles entre
sí:

1. **Identidad del app pool sin permiso de escritura.** El instalador acepta `ApplicationPoolIdentity`,
   `NetworkService` y `LocalService` (`setup/hub/install.ps1:87`). Sin embargo, el paso 08 crea
   `logs\` sin conceder ningún permiso, porque supone LocalSystem
   (`setup/hub/bin/08-New-Directories.ps1:9-10`). Si el cliente eligió otra identidad, Serilog no
   puede escribir. El sink de archivo falla **en silencio** (solo lo reporta `SelfLog`), así que el
   Hub sigue funcionando sin dejar log.
2. **Ruta relativa resuelta contra el directorio actual del proceso.** Tanto el bootstrap logger
   (`Constants/HubApiConstants.cs:53`, `"logs/hub-bootstrap-.log"`) como el sink principal
   (`appsettings.json` → `Diagnostics:File:Path = "logs"`, resuelto con `Path.GetFullPath` en
   `src/shared/Dicom.Edge.Diagnostics/Extensions/PlatformDiagnosticsExtensions.cs:200-203`) dependen
   del *current directory* de `w3wp.exe`, no de `AppContext.BaseDirectory`. Con hosting in-process y
   ANCM v2 ese directorio debería ser la carpeta del sitio. **Hay que verificarlo en sitio**: si en esa
   instalación es otro, los logs estarán en `C:\Windows\System32\inetsrv\logs\`.

Con H1 confirmada, además, no aparecería ningún error en los logs del Hub aunque se escribieran.
Por eso H3 importa por su cuenta: sin log de aplicación, el soporte depende del log W3C de IIS.

**Hipótesis descartadas, con el porqué:**

| Hipótesis | Por qué se descarta |
|---|---|
| CORS | El SPA se sirve desde el mismo sitio (`wwwroot`) y llama a `/api` relativo (`src/frontend/dicomedge-ui/src/environments/environment.ts`). Una petición del mismo origen no pasa por CORS. Solo aplicaría si el cliente abre el SPA desde otro host o puerto |
| Antiforgery | La API autentica con JWT (`[Authorize(Policy=…)]`) y no registra antiforgery en `Program.cs` |
| Base URL del nodo | Las escrituras en el Hub no esperan al nodo: el push del PACS al nodo se encola en el outbox (`PacsServerService.cs:144-158`). Un nodo caído no hace fallar el `PUT` |
| Migraciones sin aplicar | `MigrateHubAsync` corre al arrancar (`Program.cs:143`). Si fallara, el Hub no arrancaría y tampoco funcionarían las lecturas |
| 403 por permisos del rol | Es posible pero improbable: editar nodo (`ManageEdgeNodes`) y editar PACS (`EditConfiguration`) son políticas distintas y fallan las dos. El log W3C lo resuelve (403 frente a 405) |

### Hallazgos en los logs del Hub recibidos (2026-12-05)

Se revisaron 8 archivos `hub-YYYYMMDD.log` (del 25-11 al 02-12), exportados de
`C:\inetpub\EdgeGuard\Hub\logs`, máquina `VMUSER8`. Solo se extrajeron plantillas de mensaje, niveles e
identificadores sustitutos. No se copia contenido de los archivos a este documento.

| # | Hallazgo | Qué implica |
|---|---|---|
| 1 | **El Hub sí escribe su log** en la carpeta del sitio (`ContentRoot = C:\inetpub\EdgeGuard\Hub`), con app pool `EdgeGuardHub` y hosting in-process | **H3 queda refutada en esta instalación**: no hay problema de permisos ni de directorio actual. Si en otra sede la carpeta está vacía, la causa es de esa sede (identidad del app pool) y no del código |
| 2 | **Cero errores** en los 8 días: ningún `Error`/`Fatal` y ningún «Unhandled exception». El middleware que los registra está en el pipeline (`Program.cs:150`) | Ninguna petición llegó a la aplicación y terminó en 500 dentro de este periodo |
| 3 | 25-11: las altas **sí funcionan**. A las 22:44 UTC hay un `PACS server created` (AE de prueba `PX-DEMO`, entra por `PacsServersController.Create`) y a las 22:46 un `Node created` | El `POST` llega y persiste. Eso debilita H2 como causa general del «no puedo dar de alta», salvo que el AE estuviera repetido |
| 4 | **No hay ni un `PACS server updated`, `PACS server soft-deleted` ni ninguna entrada de `PUT`/`DELETE`** en todo el periodo | Hay dos posibilidades: no se intentó editar ni borrar, o se intentó y la petición **no llegó a la app**, que es lo que produciría el `405` de WebDAV (H1). El log de aplicación no distingue entre las dos: lo resuelve el log W3C de IIS |
| 5 | Después del 25-11 23:22 UTC **no hay actividad de usuarios**: ningún login del 26-11 al 02-12. El proceso es el mismo (`ProcessId` 9624) todo el periodo y solo corre el ciclo de retención | **Los logs no cubren el momento del fallo reportado**, si este ocurrió después del 25-11. Hay que pedir los del día exacto del intento (y el log W3C de ese mismo día) |
| 6 | Ningún identificador del escenario de las capturas (nodo `RIS_HOSPITAL_SUR`, PACS `PolaPacs`, AE `POLAPACS`, `10.10.10.133`). Aparecen nodos y PACS de prueba (`Prueba1`, `PX-DEMO`) | **Hay que confirmar con el cliente que estos logs son de la instalación donde falla.** Pueden ser de un equipo de pruebas o de otra reinstalación |
| 7 | `CORS AllowedOrigins (0)`. Con el array vacío, `Get<string[]>()` devuelve `null` y la política cae al valor por defecto: solo `localhost:4200/5173` (`Program.cs:42-43`) | No afecta si el SPA se abre desde el mismo sitio, porque una petición del mismo origen no pasa por CORS. **Sí afecta si el cliente usa el SPA desde otro host o puerto**, o detrás de un proxy que cambie el origen. Además, el instalador dejó `CorsAllowedOrigins` vacío y el aviso de arranque lo señala en cada inicio. Hay que preguntar al cliente con qué URL abre el SPA |
| 8 | El sitio se reinicia 4 veces el 25-11 (18:06, 18:19, 18:23, 19:26 UTC). La primera vez `Admin seed skipped` (falta `EDGEGUARD_ADMIN_PASSWORD`) y en la siguiente `Default super-administrator created`. Un nodo creado el 12-10 sigue existiendo | Es la reinstalación **sobre una base existente**, con un primer intento sin la contraseña de admin. Encaja con «tras reinstalar» |
| 9 | El nodo existente hace `Config pull` cada 15 min **con 0 destinos PACS**. Lo marcan offline a las 23:39 UTC y no vuelve a reportar en 7 días | El nodo no tenía PACS asignados en el Hub y después dejó de hablar con él. Hay que revisar el nodo (`C:\EdgeGuard\log`) para ese corte. No explica el punto 1, pero es un incidente aparte que conviene preguntar |
| 10 | Un `GET /health` → 404 (`SpaFallback`) al arrancar a las 19:26 | Algo sondea `/health`, que no existe (el Hub mapea `/health/live` y `/health/ready`). No es el paso 10 del instalador, que usa `/health/live`. Probablemente es un monitor o una prueba manual. Inocuo |

**Conclusión de los logs:** no contradicen H1 y, por el hallazgo 4, la hacen más probable. Tampoco
alcanzan a confirmarla: no cubren el día del fallo y no son el log que registra un `405`. Sí descartan
que la app esté lanzando excepciones en las escrituras durante este periodo, y refutan el problema de
logging en esta máquina.

### Qué logs pedirle al cliente

Los logs pueden contener PHI en las URL de otros módulos (búsquedas de pacientes). Hay que pedir
**solo las líneas filtradas** y no el archivo completo:

0. **Antes que nada, tres datos** (ver hallazgos 5 a 7):
   - **fecha y hora aproximada** de un intento fallido, y que lo repitan apuntando la hora;
   - **la URL exacta** con la que abren el SPA;
   - **confirmación de que es la misma máquina** que generó estos logs (`VMUSER8`).

   El `hub-<fecha>.log` de ese día debería mostrar el `PUT` o el error; si no aparece nada, la
   petición no llegó a la app.
1. **Log W3C de IIS** (`C:\inetpub\logs\LogFiles\W3SVC<id del sitio>\u_ex<fecha>.log`): las líneas
   del día del fallo cuyo `cs-uri-stem` empiece por `/api/pacs-servers` o `/api/nodes/`, con los
   campos `cs-method`, `cs-uri-stem`, `sc-status`, `sc-substatus`, `sc-win32-status` y `time-taken`.
   Así se lee la respuesta:
   - `405 0` en `PUT`/`DELETE` → **H1 confirmada** (WebDAV).
   - `500` en `POST` → H2. Para confirmarla, el log de aplicación (punto 3).
   - `401`/`403` → sesión o permisos.
   - `404` → enrutamiento o ruta del sitio.
2. **Características de IIS instaladas**: la salida de
   `Get-WindowsFeature Web-DAV-Publishing` en Windows Server, o de
   `Get-WindowsOptionalFeature -Online -FeatureName IIS-WebDAV` en Windows cliente.
3. **Identidad del app pool y permisos de la carpeta**: la salida de
   `Get-ItemProperty IIS:\AppPools\<pool> -Name processModel.identityType` y de
   `icacls C:\inetpub\EdgeGuard\Hub\logs`.
4. **Si existe, el contenido de `C:\Windows\System32\inetsrv\logs\`.** Confirma o descarta la causa
   de la ruta relativa.
5. **Visor de eventos → Aplicación**, origen *IIS AspNetCore Module V2*, del día del fallo: errores de
   arranque del proceso.
6. Nodo local (`C:\EdgeGuard\log`): no es necesario para el punto 1. Solo sirve para confirmar después
   que el push del PACS llega al nodo una vez que el Hub guarde.

### Propuesta de solución

1. **`web.config` propio del Hub, versionado y empaquetado**, que quite `WebDAVModule` y el handler
   `WebDAV` dentro de `<system.webServer>` (`<modules><remove name="WebDAVModule"/></modules>` y
   `<handlers><remove name="WebDAV"/>…`). Va en el proyecto `Dicom.Edge.Hub.Api` para que `dotnet
   publish` lo transforme conservando el `aspNetCore`. El paso 10 (`10-Test-Installation.ps1`) añade
   una prueba de humo: `OPTIONS` o un `PUT` sin cuerpo contra `/api/pacs-servers/__probe` debe
   responder 401 o 404 de la aplicación, nunca `405` de IIS.
   - **Prueba automatizada:** en `tests/Setup.Tests`, comprobar que el `web.config` del paquete contiene
     los dos `remove`.
2. **Errores de dominio y unicidad como 4xx.** `CreateAsync` comprueba el AE vivo antes de guardar y
   responde `409 Conflict` con un mensaje claro. Las `ArgumentException` del agregado responden `400`.
   La fachada del SPA muestra el motivo («Ya existe un PACS con ese AE Title») en lugar del genérico.
   - **Prueba:** una prueba de integración en `Dicom.Edge.Hub.Tests` con dos altas con el mismo AE →
     la segunda responde 409.
3. **Logs del Hub anclados y con permiso.**
   - Resolver `Diagnostics:File:Path` y la ruta del bootstrap contra `AppContext.BaseDirectory` cuando
     son relativas.
   - En el paso 08, si `AppPoolIdentity ≠ LocalSystem`, conceder *Modify* sobre `logs\` y `workspace\`
     a `IIS AppPool\<pool>`, o a la cuenta que corresponda.
   - El paso 10 verifica que aparezca `hub-bootstrap-*.log` tras el primer arranque.
   - **Prueba:** una unitaria de la resolución de rutas.

4. **Concurrencia del nodo como 409, no 500 (H4).** En `NodeService.UpdateAsync`, capturar
   `DbUpdateConcurrencyException` y responder `409 Conflict`, para que la UI pida recargar; o releer y
   reintentar una vez. En el heartbeat y la telemetría, reintentar releyendo, o actualizar las columnas
   de telemetría con `ExecuteUpdate` sin pasar por el token. **Alternativa descartada:** quitar
   `UpdatedAt` como token de concurrencia. Resuelve el síntoma, pero deja que una edición de la UI pise
   en silencio a otra.
   - **Prueba:** una de integración que fuerce la carrera (dos contextos que leen el mismo nodo y
     guardan en orden) y espere 409 en el segundo.

**Mitigación inmediata en sitio**, sin esperar una versión: quitar WebDAV del sitio desde el
Administrador de IIS (Módulos → WebDAVModule → Quitar, y Asignaciones de controlador → WebDAV →
Quitar), o desinstalar la característica si nada más la usa.

### Recomendación de arquitectura (cinco piezas)

1. **Ejes:**
   - Dónde vive la neutralización de WebDAV: en el artefacto que se entrega (`web.config`), en el
     servidor (configuración de IIS a nivel máquina) o en el instalador (script que modifica IIS).
   - Cuándo se detecta el fallo: al instalar o en producción.
2. **Opciones:**
   - (a) `web.config` en el paquete.
   - (b) El instalador desinstala la característica WebDAV.
   - (c) El paso 06 quita el módulo a nivel sitio con `appcmd`.
   - (d) No hacer nada y documentarlo en el runbook.
3. **Premisas:**
   - El Hub corre siempre en IIS — **confirmada** (`setup/hub`).
   - El servidor puede alojar otros sitios que usen WebDAV — **supuesta**; por eso se descarta (b).
   - El cliente reinstala con el paquete y no edita el `web.config` a mano — **supuesta**.
4. **Qué la invierte:** si el Hub pasara a Kestrel como servicio de Windows, como el nodo, (a) dejaría
   de importar y no haría falta nada. Si el cliente exigiera no tocar el `web.config`, por ejemplo por
   una política de cambio, ganaría (c).
5. **Reversibilidad:** alta. Son dos líneas en un archivo del paquete y no afectan a otros sitios.
   (b) es la menos reversible, porque rompe a terceros en el mismo servidor.

**Recomendada: (a) + prueba de humo en el paso 10.** Se descarta (b) porque afecta a otros sitios del
servidor. Se descarta (c) porque duplica en el script lo que el artefacto ya puede declarar, y se pierde
si alguien recrea el sitio a mano. Se descarta (d) porque el fallo reaparecería en cada reinstalación.
**Costo:** un `web.config` propio que mantener sincronizado con lo que genera el SDK: `hostingModel`,
`processPath` y variables. Es poco, pero es superficie nueva.

---

## Punto 2. Desvincular un PACS y volver a asignarlo (este sí se corrige)

### Síntoma

Al desvincular un PACS de un nodo, la asignación queda en pantalla como «Inactivo». Al volver a
asignarlo, aparecen varias filas para el mismo PACS. En la captura hay tres «PolaPacsPacs ·
POLAPACS · 10.10.10.133:104»: dos inactivas y una activa. Comparten nombre, chip de fallo y mensaje de
error. Cambiar el nombre del PACS cambia el de todas las filas.

### Modelo de datos (confirmado)

- `PacsServer` es una **entidad de catálogo compartida**: nombre, AE, host, puerto
  (`src/backend/Dicom.Edge.Hub.Domain/Aggregates/Pacs/PacsServer.cs:10-35`).
- `NodePacsAssignment` es el par (nodo, PACS). **Solo guarda `PacsId`**, sin copia del nombre ni del
  host (`Domain/Aggregates/Nodes/NodePacsAssignment.cs:10-60`). Guarda su propio último C-ECHO.
- **No hay match por host/puerto/AE.** El alta (`PacsServerService.cs:27-44`) siempre crea una entidad
  nueva, y el índice único de AE (`PacsServerConfiguration.cs:28-30`) impide tener dos PACS vivos con
  el mismo AE. Por eso, lo que el cliente percibe como «agregar de nuevo con otro nombre» es en realidad:
  1. reasignar **el mismo `PacsServer`** (mismo `PacsId`), y
  2. renombrarlo en el catálogo (PolaPacs → PolaPacsPacs).

  Ese renombre se ve en todas las filas porque todas apuntan al mismo `PacsId`.

### Causa raíz (cadena completa, con evidencia)

1. **Desvincular no borra: desactiva.** `Node.UnassignPacs` llama a `Deactivate()`
   (`Domain/Aggregates/Nodes/Node.cs:223-232`; `NodePacsAssignment.cs:91-95`).
2. **Reasignar crea otra fila.** `Node.AssignPacs` solo evita el duplicado si ya hay una fila
   **activa**. Si la que existe está inactiva, crea una nueva (`Node.cs:211-221`). Cada ciclo de
   desvincular y asignar suma una fila. Así salen 2 inactivas y 1 activa.
3. **El API devuelve todas, también las inactivas.** El DTO del nodo mapea `PacsAssignments` sin
   filtrar (`src/backend/Dicom.Edge.Hub.Api/Mapping/NodeMappingProfile.cs:42`) y el DTO de la
   asignación no expone su propio C-ECHO (`NodeMappingProfile.cs:45-50`).
4. **La UI resuelve el nombre por `pacsId` y el estado por AE Title.**
   - El nombre sale del catálogo vivo: `pacsMap().get(pa.pacsId)`
     (`src/frontend/dicomedge-ui/src/app/features/nodes/presentation/node-detail-page/node-detail-page.component.html:117`).
   - El chip y el error salen de `echoMap().get(aeTitle)`, el último reporte del nodo indexado por AE
     (`node-detail-page.component.html:118`; `node-detail-page.component.ts:129-133`).
   - Por eso **las tres filas muestran el mismo nombre y el mismo error**: comparten `PacsId` y AE.
     Ese estado no es «de la asignación inactiva»: es el del PACS vivo, pintado tres veces.
5. **`@for … track pa.pacsId` con claves repetidas** (`node-detail-page.component.html:116`). Angular
   avisa (NG0955) y puede reutilizar mal los nodos del DOM.

Los mismos duplicados rompen además tres cosas que **no se ven en la captura** y que agravan el
defecto:

- **La persistencia del C-ECHO del nodo deja de funcionar.**
  `NodePacsEchoWriter.PersistAsync` hace `node.PacsAssignments.ToDictionary(a => a.PacsId)`
  (`src/backend/Dicom.Edge.Hub.Application/Edge/NodePacsEchoWriter.cs:56`). Con dos filas del mismo
  `PacsId` lanza `ArgumentException`. El `catch` la convierte en un `LogWarning`
  (`NodePacsEchoWriter.cs:81-89`) y **ningún** resultado de ese nodo vuelve a persistirse: tampoco
  los de otros PACS. Mientras el Hub no se reinicia no se nota, porque gana el store en vivo
  (`NodePacsEchoQuery.cs:40-43`). Tras un reciclaje del app pool, el estado reconstruido desde la base
  queda congelado en el último valor anterior a la reasignación.
- **El estado reconstruido incluye asignaciones inactivas.** `NodePacsEchoQuery` filtra por «tiene
  sondeo» y no por `IsActive` (`Edge/NodePacsEchoQuery.cs:50-52`).
- **La infraestructura del estudio puede leer la asignación equivocada.** `StudyInfrastructureService`
  usa `FirstOrDefault(a => a.PacsId == …)` sin `IsActive` (`Application/Studies/StudyInfrastructureService.cs:43-44`),
  así que puede reportar la alcanzabilidad de una fila histórica.
- **El diálogo «Gestionar» puede mostrar desmarcado un PACS activo.** Construye
  `new Map(currentAssignments.map(a => [a.pacsId, a]))`: con claves repetidas gana la última, que puede
  ser una inactiva (`nodes/presentation/pacs-assign-dialog/pacs-assign-dialog.component.ts:132-143`).

Los consumidores que sí filtran por `IsActive`, y por eso el nodo recibe bien sus destinos, son:
`NodePacsDestinationPushService.cs:34`, `EdgeNodeService.cs:529` y `StudyResendService.cs:39`.

**Conclusión:** el «historial» que hoy existe no es un historial. Es un efecto secundario del borrado
lógico, sin snapshot y sin auditoría. Los eventos `PacsAssignedToNodeEvent` y
`PacsUnassignedFromNodeEvent` se emiten y los recibe el handler genérico `AuditDomainEventHandler`, pero **no queda
ningún registro en `HubAuditLog`**: el handler agrega la entrada en un contexto que nadie guarda
(corregido el 2026-12-06; detalle en [pacs-reassignment-fix-design.md](pacs-reassignment-fix-design.md) §2.2). Las filas inactivas no cuentan qué pasó. Solo duplican la clave lógica
(nodo, PACS).

### Opciones evaluadas

| | Opción | Qué resuelve | Qué cuesta o rompe |
|---|---|---|---|
| a | Borrar físicamente la asignación al desvincular | Quita los duplicados de raíz | Pierde la fecha de alta y el último C-ECHO. No deja rastro de quién desvinculó. Contradice la línea del repo de no borrar filas referenciables (`PacsServer.cs:123-135`). Sin auditoría, es peor que hoy en trazabilidad |
| b | Snapshot del nombre/host/AE en la asignación o historial inmutable aparte | El historial mostraría el nombre que tenía el PACS al asignarlo | **Cambio de esquema** (columnas o tabla nueva + migración → ADR). Sigue sin arreglar los duplicados de la clave lógica, que son los que rompen `NodePacsEchoWriter`. Resuelve un requisito que nadie ha pedido: el cliente no pidió ver nombres históricos |
| c | **Reactivar la asignación existente** en lugar de crear otra | Una sola fila por (nodo, PACS). Se acaban los duplicados y con ellos los cuatro fallos secundarios | El rastro de cuándo se desvinculó y se volvió a asignar debe ir a otro sitio (ver «auditoría» abajo). Hay que limpiar las filas duplicadas que ya existen en las instalaciones |
| d1 | Ocultar inactivas en el API/UI sin tocar el dominio | Arregla la captura | Deja vivo el `ToDictionary` que lanza, la consulta reconstruida y la infraestructura del estudio. Es un parche visual |
| d2 | No hacer nada | — | La persistencia del C-ECHO sigue rota de forma silenciosa en cada nodo con una reasignación |

### Recomendación: (c) reactivar, con auditoría en `HubAuditLog` y la vista solo de activas

**Cambio de flujo propuesto.** Lo que cambia respecto al flujo actual:

```
Hoy:     Asignar → fila A (activa) · Desvincular → A inactiva · Asignar → fila B (activa) …
Propuesto: Asignar → fila A (activa) · Desvincular → A inactiva · Asignar → A reactivada
           y cada transición deja un registro en HubAuditLog
```

1. **Dominio.**
   - `Node.AssignPacs`: si existe una asignación con ese `PacsId`, activa o no, la **reactiva**
     (`NodePacsAssignment.Reactivate(inheritedFromHub, cEchoIntervalSeconds)`), y solo crea una fila si
     no existe ninguna.
   - `Reactivate` pone `IsActive = true`, renueva `AssignedAt` y **limpia el último C-ECHO**: el
     veredicto anterior a la desvinculación ya no vale y mostrarlo inventaría un estado.
   - `UnassignPacs` queda igual.
   - Esto también cubre la herencia global (`PacsInheritanceService.cs:38-43, 63-64`), que pasa por
     el mismo `AssignPacs`.
2. **Auditoría (el historial de verdad, sin cambio de esquema).** En `NodeService.AssignPacsAsync`,
   `UnassignPacsAsync` y `PacsServerService.UnassignFromAllNodesAsync`, se registra un `HubAuditLog`:
   - tipo `UserAction`, o un valor nuevo `NodePacsAssigned`/`NodePacsUnassigned`. `EventType` se guarda
     como texto (`HubAuditLogConfiguration.cs:14`), así que un valor nuevo del enum **no necesita
     migración**;
   - `entityType = "NodePacsAssignment"`, `entityId` = id de la asignación;
   - usuario y `correlationId`;
   - en `details`, el **snapshot** del PACS en ese momento: nombre, AE, host:puerto.

   Así se cubre lo que pedía (b) sin tocar el esquema. No es PHI: son datos de infraestructura.
3. **API.** `NodeDto.PacsAssignments` devuelve **solo las activas**. Si más adelante se quiere ver el
   historial, irá en un endpoint aparte que lea `HubAuditLog`. El DTO de la asignación expone su propio
   `LastCEcho*` y su `Id`.
4. **UI.**
   - `track pa.id`.
   - El estado de cada fila sale de la asignación, o del reporte vivo filtrado por las activas, y no de
     un mapa por AE sin filtrar.
   - El diálogo «Gestionar» construye su mapa solo con las activas.
5. **Defensas en los consumidores**, por si quedan datos antiguos:
   - `NodePacsEchoWriter`: agrupar y preferir la activa, en vez de `ToDictionary`.
   - `NodePacsEchoQuery` y `StudyInfrastructureService`: filtrar por `IsActive`.
6. **Reparación de los datos existentes**, sin migración de esquema. Un paso idempotente al arrancar
   (como los *seeds* existentes en `Persistence/Seed`) o un script SQL del instalador consolida, por
   (nodo, PACS):
   - conserva la activa si la hay; si no, la más reciente;
   - borra el resto de duplicados;
   - deja en `HubAuditLog` un registro por consolidación.

   Ojo: borrar filas de datos es una operación de datos, no de esquema, pero **es irreversible**. Hay
   que hacer un respaldo previo. El paso 05 ya respalda los binarios, no la base.
7. **Pruebas** (en `tests/Dicom.Edge.Hub.Tests`, junto a `NodePacsEchoPersistenceTests.cs`, que hoy no
   cubre la reasignación):
   - desvincular y reasignar deja **una** fila, activa, con el C-ECHO limpio;
   - un reporte C-ECHO de un nodo con datos duplicados heredados se persiste sin lanzar;
   - el DTO del nodo no incluye inactivas;
   - asignar, desvincular y reasignar escribe tres registros de auditoría con el snapshot;
   - la consolidación es idempotente;
   - en el SPA, un spec del detalle del nodo con dos asignaciones del mismo PACS.

**Opcional, en un segundo paso, y con ADR previa:** un índice **único** `(node_id, pacs_id)` en
`node_pacs_assignments`, en lugar del actual no único `(NodeId, PacsId, IsActive)`
(`Persistence/Configurations/NodePacsAssignmentConfiguration.cs:23`). Haría imposible por
construcción volver a duplicar. **Es un cambio de esquema**, y por las reglas del proyecto necesita ADR
antes del código, una migración propia y que la consolidación del punto 6 haya corrido antes. Si no,
la migración falla en las instalaciones con duplicados. Se recomienda posponerlo hasta comprobar que la
consolidación funciona en las sedes.

### Recomendación de arquitectura (cinco piezas)

1. **Ejes:**
   - **Identidad de la asignación**: ¿una fila por (nodo, PACS) o una fila por periodo de vigencia?
   - **Dónde vive el historial**: en la propia tabla de asignaciones, en una tabla de historial o en la
     auditoría.
   - **De dónde sale lo que pinta la UI**: el catálogo vivo, un snapshot o el reporte del nodo.
2. **Opciones:** (a) borrar · (b) snapshot o historial inmutable · (c) reactivar + auditoría ·
   (d1) ocultar inactivas · (d2) no hacer nada. Ver la tabla.
3. **Premisas del futuro:**
   - Nadie necesita ver «qué nombre tenía el PACS cuando estuvo asignado» en la pantalla del nodo; basta
     con poder reconstruirlo desde la auditoría — **supuesta**. Preguntar al cliente o a Isaac.
   - La conectividad es del par (nodo, PACS) y no del periodo — **confirmada** por el diseño vigente
     (`NodePacsAssignment.cs:20-26`).
   - Los estudios referencian `TargetPacsId` y no la asignación, así que fusionar filas de asignación no
     deja huérfano ningún registro clínico — **confirmada** (`PacsServer.cs:126-131`; ningún agregado
     guarda un `AssignmentId`).
   - Cada sede tiene pocas reasignaciones, así que el volumen de consolidación es trivial —
     **supuesta**.
4. **Qué la invierte:** si regulación o auditoría externa exigieran el historial de vigencias consultable
   en la propia entidad (por ejemplo, «a qué PACS enviaba el nodo X el día D», con fechas de alta y baja
   como datos de primera clase), gana (b) con una tabla de vigencias inmutable. Entonces la fila por
   periodo es el modelo correcto y lo que hay que corregir es la clave de los consumidores, no la
   reactivación.
5. **Reversibilidad:**
   - El cambio de dominio, de API y de UI es reversible: no toca esquema.
   - La auditoría solo añade filas.
   - **La consolidación de duplicados es la única pieza irreversible**: borra filas. Por eso va con
     respaldo, un registro de auditoría por fila fusionada y en un paso separado.
   - El índice único es reversible con una migración `Down`, pero solo se puede aplicar después de
     consolidar.

**Costo explícito de la recomendación:**

- **Migración:** ninguna de esquema en el paso 1. Una de datos, idempotente. El índice único es
  opcional, con ADR.
- **Auditoría:** gana registros nuevos que antes no existían (mejora neta).
- **Trazabilidad:** el repo no tiene matriz de trazabilidad ni plan de fases versionado (solo ADR-001 y
  planes de remediación en esta carpeta). Si se adopta, las pruebas listadas arriba son las que
  cerrarían la cadena requisito → módulo → prueba de este defecto.
- **Superficie que se sostiene:**
  - el contrato de `NodeDto.PacsAssignments` cambia de semántica: deja de incluir inactivas. Hoy solo lo
    consume el SPA (`node-detail-page`, `pacs-assign-dialog`, `study-requeue-dialog`); hay que revisar
    `study-requeue-dialog.component.ts`, que también lo lee;
  - el `details` de auditoría se convierte en un formato que alguien leerá.

### ¿Choca con alguna ADR vigente?

No. La única ADR del repo es **ADR-001 — Autenticidad de los paquetes de entrega** (`propuesta`, no
implementada), que trata de firmar los scripts y el catálogo del paquete. El `web.config` propio del
punto 1 entra en el paquete, pero no cambia el flujo de sellado ni el paso 01 que regula ADR-001. Lo
único que necesitaría ADR nueva es el **índice único opcional** del punto 2, por ser un cambio de
esquema.
