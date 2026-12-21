# Hub EdgeGuard: guía de instalación

Esta guía instala el **Hub EdgeGuard** en un servidor Windows con IIS. Siga los
pasos en orden, de arriba abajo. Cada paso dice qué hacer, qué debe ver si salió
bien y, si no, a qué apartado de problemas ir.

> **Orden de instalación de la plataforma.** Las piezas se instalan en este
> orden, y cada una necesita la anterior:
>
> 1. **La base de datos PostgreSQL**, que entrega el DBA (el administrador de
>    bases de datos de su organización).
> 2. **El Hub**, con esta guía.
> 3. **Los nodos de cada sede**, con la guía *Nodo 1. Instalación*, que viaja en
>    el paquete del nodo. Se instalan cuando el Hub ya terminó.

> **En breve.**
>
> | Tema | Detalle |
> |---|---|
> | **Qué instala** | El Hub: la API, la consola web y el receptor de mensajes HL7 |
> | **Dónde** | Windows Server 2019 o 2022, con IIS 10 |
> | **Qué no instala** | La base de datos, los certificados HTTPS ni los nodos |
> | **Quién ejecuta** | Personal técnico con permisos de administrador en el servidor |
> | **Quién más participa** | El DBA (base de datos), el administrador de red (puertos y subred del HIS/RIS), Seguridad (certificado) y el responsable de la aplicación (cuenta del administrador y prueba final) |
> | **Cuánto tarda** | De 45 a 90 minutos. Reserve una ventana de 2 horas |
> | **Ventana de cambio** | Obligatoria para actualizar. En un servidor nuevo, según la política de su organización |
> | **Se puede deshacer** | Sí. Si algo falla después de copiar los archivos, el instalador vuelve solo a lo que había |

---

## Antes de empezar

No empiece la instalación hasta tener todo lo de este apartado. Lo que falte
aquí detiene la instalación a la mitad.

### Palabras que usa esta guía

| Palabra | Qué significa |
|---|---|
| **IIS** | El servidor web de Windows. El Hub vive dentro de él |
| **Sitio** | La dirección web que IIS publica para el Hub. Se llama `EdgeGuard.Hub` |
| **App pool** | El proceso de IIS donde corre el Hub. Se llama `EdgeGuardHub`. Reiniciar el Hub es reiniciar el app pool |
| **Hosting Bundle** | Un componente de Microsoft que IIS necesita para ejecutar el Hub. Viene en el paquete |
| **Consola elevada** | Una ventana de PowerShell abierta con «Ejecutar como administrador» |
| **HL7 y MLLP** | HL7 es el formato de los mensajes que envía el HIS/RIS (las órdenes de estudio). MLLP es la forma en que viajan por la red, al puerto 8001 |
| **Key ring** | La carpeta con las llaves de cifrado del Hub. Si se pierde, todos los nodos tienen que volver a registrarse |
| **PHI** | Información de salud que identifica a un paciente. Nunca debe quedar expuesta |
| **Ensayo (`-DryRun`)** | Una ejecución del instalador que revisa todo sin cambiar nada |

### Lo que debe existir

**El servidor**

- [ ] Windows Server 2019 o 2022, con su PowerShell 5.1. Windows 10/11 Pro solo para sitios pequeños o pruebas: el instalador avisa y sigue, y habilita IIS con el método propio de esos sistemas
- [ ] IIS y el Hosting Bundle **no** hace falta instalarlos antes: los instala el instalador
- [ ] IP fija (no DHCP), anotada
- [ ] Una cuenta con permisos de administrador local
- [ ] Al menos **5 GB libres** en la unidad donde se instala. Con menos, el instalador se detiene
- [ ] El puerto HTTP del Hub (80, salvo que elija otro) **libre**. Vea la nota de abajo
- [ ] Recomendado: el cliente de PostgreSQL (`psql.exe`) instalado en el servidor

| Recurso | Mínimo | Recomendado en producción |
|---|---|---|
| CPU | 2 núcleos | 4 o más |
| RAM | 4 GB | 8 GB o más |
| Disco | 50 GB | 200 GB o más, SSD |
| Red | 100 Mbps | 1 Gbps |

El Hub guarda metadatos de los estudios, auditoría y mensajes HL7. No guarda
imágenes.

> **El puerto 80 tiene que estar libre.** El instalador se detiene si otro sitio
> de IIS ya tiene ese puerto —aunque esté detenido, porque lo recupera al
> siguiente arranque— o si lo usa otro programa. En un servidor con el
> **Default Web Site** en el puerto 80, decida antes: elimine ese sitio, o dé al
> Hub un puerto propio con la clave `Port` (Paso 3).

> **Por qué conviene `psql`.** Sin él, el instalador solo comprueba que la base
> responde. La contraseña y los permisos se comprueban hasta el final, donde un
> error cuesta más de diagnosticar.

**La base de datos, entregada por el DBA**

El instalador **no crea la base**: solo comprueba que exista y que se pueda
usar. El DBA la prepara con algo equivalente a esto:

```sql
CREATE ROLE edgeguard LOGIN PASSWORD '<contraseña fuerte>';
CREATE DATABASE edgeguard_hub OWNER edgeguard ENCODING 'UTF8';
\c edgeguard_hub
GRANT CREATE ON SCHEMA public TO edgeguard;
```

- [ ] PostgreSQL 15 o 16, en otro servidor
- [ ] Base con codificación `UTF8`
- [ ] El rol (el usuario de la base) tiene `CONNECT`, `CREATE` en el esquema `public` y permisos de lectura y escritura. **No es superusuario**
- [ ] El puerto 5432 del servidor PostgreSQL se alcanza desde el servidor del Hub
- [ ] `pg_hba.conf` acepta conexiones desde la IP del Hub

El Hub crea y actualiza sus propias tablas al arrancar. Por eso necesita el
permiso `CREATE`.

Si hay `psql` en el servidor del Hub, el DBA puede comprobarlo desde ahí:

```powershell
psql -h <servidor-postgresql> -p 5432 -U edgeguard -d edgeguard_hub -c "SELECT has_schema_privilege(current_user,'public','CREATE');"
```

**Resultado esperado:** `t`. Si responde `f`, falta el `GRANT` y el instalador se
detendrá.

**Los puertos de red**

| Puerto | Dirección | Para qué | Quién lo abre |
|---|---|---|---|
| 80 (o el que elija) | Entrante | La consola web y la API | IIS, al crear el sitio |
| 443 | Entrante | HTTPS, obligatorio en producción | Usted, después de instalar (Paso 14) |
| 8001 | Entrante | Mensajes HL7 desde el HIS/RIS | El instalador |
| 5432 | Saliente | La base de datos | El firewall corporativo |

> **El puerto 8001 transporta datos de pacientes sin cifrar y sin contraseña.**
> Por defecto queda abierto a toda la red. Pida al administrador de red la
> subred del HIS/RIS (por ejemplo `10.20.30.0/24`) **antes** de instalar y
> póngala en `Hl7RemoteAddress` (Paso 3). Si instala con `Any`, el instalador
> lo avisa; anótelo como pendiente de seguridad con fecha de cierre.

### Datos a reunir

Complete esta tabla antes de empezar y guárdela con el registro de cambio.

| # | Dato | Quién lo entrega |
|---|---|---|
| 1 | El paquete `edgeguard-hub-<versión>-instalador.zip` y su huella SHA-256 | El proveedor |
| 2 | Servidor, puerto, base, usuario y contraseña de PostgreSQL | El DBA |
| 3 | IP fija del servidor del Hub | Red |
| 4 | Subred del HIS/RIS para el puerto 8001 | Red |
| 5 | Identificador de esta instalación (`InstanceId`, por ejemplo `HUB-001`) | Operaciones |
| 6 | Usuario y contraseña del administrador inicial | Responsable de la aplicación |
| 7 | Certificado HTTPS (`.pfx`) y su contraseña, para después de instalar | Seguridad |
| 8 | Ventana de cambio aprobada | Gestión de cambios |

> **Separación de funciones.** Quien ejecuta el instalador ve la contraseña de
> PostgreSQL, porque se escribe en el archivo de configuración o se teclea. Si
> su organización no lo acepta, hay dos formas de no escribirla en disco; están
> en [Contraseña de PostgreSQL: de dónde la toma el instalador](#contraseña-de-postgresql-de-dónde-la-toma-el-instalador).

---

## Instalación paso a paso

### Paso 1. Comprobar el paquete recibido

Recibe un archivo `edgeguard-hub-<versión>-instalador.zip`. El proveedor le
comunica aparte, por otro canal, su huella SHA-256 (un código que identifica el
archivo exacto). Compárelas:

```powershell
Get-FileHash .\edgeguard-hub-<versión>-instalador.zip -Algorithm SHA256
```

**Debe ver:** el mismo código que le dio el proveedor.

**Si no coincide:** no instale. El archivo está dañado o no es el que se envió.
Pida el paquete de nuevo.

### Paso 2. Copiar el paquete al servidor y descomprimirlo

Descomprímalo en una carpeta de trabajo, por ejemplo `C:\Deploy\EdgeGuard\hub`.
Esa carpeta **no** es donde queda instalado el Hub: es desde donde se ejecuta el
instalador.

```powershell
Expand-Archive -Path .\edgeguard-hub-<versión>-instalador.zip -DestinationPath C:\Deploy\EdgeGuard\hub
Get-ChildItem -Path C:\Deploy\EdgeGuard\hub -Recurse | Unblock-File
```

El segundo comando quita la marca que Windows pone a los archivos descargados.
Sin él, Windows puede impedir que se ejecuten los scripts.

**Debe ver** en `C:\Deploy\EdgeGuard\hub`:

- [ ] `install.ps1` y `hub-install.example.psd1`
- [ ] `bin\`, con los scripts del instalador
- [ ] `data\`, con `edgeguard-hub-<versión>.zip`, `checksums.sha256` y el instalador del Hosting Bundle (`dotnet-hosting-<versión>-win.exe`)
- [ ] `manuales\`, con esta guía y las otras dos

**Si falta algo:** no continúe. Pida el paquete de nuevo al proveedor.

> **No debe venir un `hub-install.psd1`**, solo el `.example`. Si llega uno, es
> la configuración de otra instalación y puede llevar contraseñas: bórrelo.

### Paso 3. Crear el archivo de configuración

El instalador lee sus datos de un archivo llamado `hub-install.psd1`. Se crea
copiando el ejemplo:

```powershell
cd C:\Deploy\EdgeGuard\hub
Copy-Item hub-install.example.psd1 hub-install.psd1
notepad hub-install.psd1
```

Es el **único** archivo que se edita. Cada clave trae un valor por defecto
razonable. Revise sí o sí estas:

| Clave | Qué poner |
|---|---|
| `DbHost`, `DbPort`, `DbName`, `DbUser` | Los datos del DBA |
| `DbPassword` | La contraseña del DBA, en lugar de `CAMBIAR_ANTES_DE_INSTALAR`. O déjela vacía y use otra vía ([ver aquí](#contraseña-de-postgresql-de-dónde-la-toma-el-instalador)) |
| `AdminUsername` | El usuario del administrador inicial. Se guarda en minúsculas |
| `AdminPassword` | **Obligatoria en una instalación nueva.** Sin ella no se crea ninguna cuenta y nadie podrá entrar a la consola. Mínimo 8 caracteres, con mayúscula, minúscula, número y un carácter especial |
| `Hl7RemoteAddress` | La subred del HIS/RIS. **No deje `Any` en producción** |
| `Port` | El puerto HTTP. `80`, salvo que ese puerto esté ocupado |
| `InstanceId` | El identificador de esta instalación |
| `RedactionMode` | `Strict` en producción: los registros ocultan los datos de pacientes |
| `DataProtectionKeyPath` | La carpeta del key ring. Debe quedar **fuera** de `InstallPath`. El valor por defecto ya lo cumple |
| `HostHeader` | Puede dejarlo como viene. Es solo una etiqueta interna de las sesiones; no cambia la dirección del Hub |
| `AppPoolIdentity` | La cuenta con la que corre el Hub. Por defecto `LocalSystem`. Vea el Paso 15 antes de cambiarla |
| `NodeAuthEnforce`, `Hl7ValidateBeforeAck` | Déjelas en `$false`. Se activan más adelante (Paso 19) |

**Debe ver:** el archivo guardado con sus valores.

**Si duda de una clave:** cada una está explicada dentro del propio archivo. El
instalador rechaza claves mal escritas y valores fuera de rango, y lo dice en el
ensayo del Paso 5.

### Paso 4. Abrir PowerShell como administrador

El instalador se detiene si la consola no está elevada.

```powershell
Start-Process powershell -Verb RunAs
```

En la ventana nueva, autorice los scripts **solo para esta sesión** y vaya a la
carpeta del paquete:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
cd C:\Deploy\EdgeGuard\hub
```

`-Scope Process` no cambia la política del servidor ni las directivas de grupo:
deja de aplicar al cerrar la ventana.

**Debe ver:** el título de la ventana empieza por «Administrador».

### Paso 5. Ensayar la instalación sin cambiar nada

**No se salte este paso.** El ensayo recorre la instalación completa sin escribir
nada. Las comprobaciones que solo leen se hacen de verdad: las huellas del
paquete, su contenido y la conexión a PostgreSQL.

```powershell
.\install.ps1 -DryRun
```

El instalador muestra un resumen con cada valor y su origen (`archivo`,
`parámetro`, `default` o `interactivo`) y pide confirmar con `s`.

**Debe ver:**

- [ ] `Configuración validada`
- [ ] Las etapas 01 a 10 recorridas sin error
- [ ] `artefacto(s) con checksum verificado`
- [ ] `Contenido del paquete válido (… entradas, SPA incluido)`
- [ ] `Modo resuelto: Auto → Install` en un servidor nuevo
- [ ] `Servidor PostgreSQL confirmado` en la etapa 04
- [ ] Sin el aviso de puerto MLLP abierto a cualquier origen, o con ese riesgo aceptado por escrito

**Si falla:** deténgase, corrija y repita el ensayo. Busque el mensaje en
[Problemas por etapa del instalador](#problemas-por-etapa-del-instalador). Un
ensayo que falla es una instalación que fallaría más caro.

### Paso 6. Instalar

```powershell
.\install.ps1
```

Con `hub-install.psd1` presente, el instalador no pregunta campo por campo:
valida, muestra el resumen y pide una sola confirmación (`s/N`). Escriba `s`.

El instalador avanza en diez etapas numeradas de 01 a 10. Aparecen así en la
pantalla y en el registro:

| Etapa | Qué hace | En qué fijarse |
|---|---|---|
| 01 | Comprueba permisos, sistema, IIS, puerto HTTP, disco, huellas y contenido del paquete. Decide el modo | Que el modo sea `Install` |
| 02 | Instala el Hosting Bundle desde `data\` | **Código 3010: hay que reiniciar el servidor** (Paso 18) |
| 03 | Habilita IIS y sus características, incluido WebSockets | WebSockets es imprescindible: si falla, se detiene |
| 04 | Comprueba la base de datos | Nivel alcanzado: `protocolo` sin `psql`, `completa` con `psql` |
| 05 | Respalda lo que hubiera y copia la aplicación | **Anote la ruta del respaldo**, si la hay |
| 06 | Crea el app pool y el sitio, en HTTP y en todas las IP del servidor | Le recuerda que HTTPS se configura a mano |
| 07 | Escribe la configuración del Hub en el app pool | Genera o conserva la clave de las sesiones |
| 08 | Crea las carpetas de registros, reportes y llaves | Que el key ring quede fuera de la instalación |
| 09 | Abre el puerto 8001 en el firewall | El puerto y el origen permitido |
| 10 | Arranca el Hub y lo verifica: que responda, que guarde sus llaves, que el módulo WebDAV no esté activo en el sitio, y que el administrador pueda entrar | La caja `ADMINISTRADOR INICIAL` |

**Debe ver** al final:

```
  ─────────────────────────────────────────────────────────────
   ADMINISTRADOR INICIAL
  ─────────────────────────────────────────────────────────────

   Usuario   admin
   Acceso    http://10.20.30.40/
```

y la línea `Instalación completada. Registro: …`.

La etapa 10 crea la cuenta del administrador, **inicia sesión de verdad** con ella
y después borra del servidor la contraseña que usó para crearla. Si quiere saber
cómo, está en [Cómo se crea el administrador inicial](#cómo-se-crea-el-administrador-inicial).

Todo lo que hace el instalador queda en `log\install-<fecha y hora>.log`, con
las contraseñas ocultas. Guárdelo con el registro de cambio.

**Si falla:** el instalador dice en qué etapa y por qué. Si ya había copiado
archivos (etapa 05 o posterior), vuelve solo a lo que había antes. Busque el
mensaje en [Problemas por etapa del instalador](#problemas-por-etapa-del-instalador).

### Paso 7. Comprobar que IIS levantó el Hub

Desde aquí hasta el Paso 13 se comprueba la instalación de forma independiente.
La etapa 10 ya verificó lo esencial; estos pasos son la prueba que firma el
responsable de la aplicación.

```powershell
Import-Module WebAdministration
Get-WebAppPoolState -Name EdgeGuardHub
Get-WebsiteState -Name EdgeGuard.Hub
```

**Debe ver:** `Started` en los dos.

**Si no:** vaya a [Problemas al verificar o después de instalar](#problemas-al-verificar-o-después-de-instalar).

### Paso 8. Comprobar la configuración del app pool

El Hub no lee su configuración de un archivo: la lee de variables guardadas en
el app pool. Liste sus nombres:

```powershell
Import-Module WebAdministration
(Get-ItemProperty "IIS:\AppPools\EdgeGuardHub" -Name environmentVariables).Collection | Select-Object name, value
```

**Debe ver** (compruebe que existan; algunos valores son secretos):

- [ ] `ASPNETCORE_ENVIRONMENT` = `Production`
- [ ] `EDGEGUARD_HUB_CONNECTIONSTRING`, con valor
- [ ] `Jwt__SecretKey`, de 64 caracteres
- [ ] `Jwt__Issuer` = `http://<HostHeader>`. Se queda así aunque después active HTTPS
- [ ] `DataProtection__KeyPath`, fuera de `InstallPath`
- [ ] `Diagnostics__Redaction__Mode` = `Strict`
- [ ] `Hl7Listener__Enabled` y `Hl7Listener__Port` según lo configurado

Después compruebe que el Hub nunca se apague solo. Una propiedad por comando, a
propósito: si se piden varias juntas, IIS devuelve solo la última sin avisar.

```powershell
Get-ItemProperty "IIS:\AppPools\EdgeGuardHub" -Name startMode
Get-ItemProperty "IIS:\AppPools\EdgeGuardHub" -Name processModel.idleTimeout
Get-ItemProperty "IIS:\AppPools\EdgeGuardHub" -Name managedRuntimeVersion
```

**Debe ver:**

- [ ] `startMode` = `AlwaysRunning`
- [ ] `idleTimeout` = `00:00:00`
- [ ] `managedRuntimeVersion` vacío

Si el app pool se apagara por inactividad, el receptor HL7 dejaría de aceptar
mensajes sin que nadie se entere.

### Paso 9. Comprobar que el Hub responde

```powershell
Invoke-WebRequest -Uri "http://localhost/health/live" -UseBasicParsing | Select-Object -ExpandProperty StatusCode
```

Si usó otro puerto, escríbalo después de `localhost`, por ejemplo
`http://localhost:8080/health/live`.

**Debe ver:** `200`.

El sitio atiende en todas las IP del servidor y sin nombre fijo: responde por
`localhost`, por la IP y por cualquier nombre que apunte al servidor.

### Paso 10. Abrir la consola en el navegador

Abra `http://<IP-del-servidor>/` desde el propio servidor y desde un equipo de la
red.

**Debe ver:**

- [ ] La pantalla de inicio de sesión de la consola, no un texto con datos en crudo
- [ ] En las herramientas de desarrollador del navegador (F12, pestaña Red), la conexión de actualización en tiempo real (SignalR) abierta como WebSocket

**Si aparece texto en crudo en lugar de la consola:** el paquete llegó sin la
interfaz web. Pida un paquete nuevo al proveedor.

**Si la conexión en tiempo real no usa WebSocket:** compruebe que esté habilitado
en el sitio. Debe decir `True`:

```powershell
Get-WebConfigurationProperty -PSPath "IIS:\Sites\EdgeGuard.Hub" -Filter "system.webServer/webSocket" -Name "enabled"
```

**Compruebe también el archivo `web.config` del Hub.** Desde la versión 1.5.1 el
Hub trae su propio `web.config`, que desactiva el módulo WebDAV de IIS **solo en
el sitio del Hub**. El instalador lo copia sin cambiarlo y lo comprueba en su
verificación final (etapa 10). Para verlo usted:

```powershell
Select-String -Path C:\inetpub\EdgeGuard\Hub\web.config -Pattern 'WebDAV'
```

**Debe ver:** dos líneas, `<remove name="WebDAVModule" />` y `<remove name="WebDAV" />`.

Sin esas líneas, en un servidor que tenga WebDAV la consola falla al guardar y
al asignar. Está explicado en [La consola falla al guardar o asignar (405 en PUT o DELETE)](#la-consola-falla-al-guardar-o-asignar-405-en-put-o-delete).

### Paso 11. Comprobar las llaves del Hub

```powershell
Get-ChildItem C:\inetpub\edgeguard\dp-keys -Filter 'key-*.xml'
```

**Debe ver:** al menos un archivo.

**Si la carpeta está vacía:** **no instale ningún nodo todavía.** En el siguiente
reinicio del app pool, el Hub perdería la credencial de cada nodo registrado.
Ejecute `.\install.ps1 -Mode Repair` y repita este paso.

### Paso 12. Comprobar el receptor HL7

```powershell
Get-NetFirewallRule -DisplayName 'EdgeGuard Hub - HL7 MLLP' | Get-NetFirewallAddressFilter
Get-NetFirewallRule -DisplayName 'EdgeGuard Hub - HL7 MLLP' | Get-NetFirewallPortFilter
Test-NetConnection -ComputerName localhost -Port 8001
```

**Debe ver:**

- [ ] La regla existe y apunta al puerto configurado (`LocalPort : 8001`)
- [ ] `RemoteAddress` es la subred del HIS/RIS, **no** `Any`
- [ ] `TcpTestSucceeded : True`

Para probar el envío de mensajes de verdad hay dos scripts de prueba
(`Test-Hl7Listener.ps1` y `Test-Hl7ConcurrentLoad.ps1`). No vienen en el paquete
de instalación: pídalos al proveedor si su procedimiento exige esa prueba.

### Paso 13. Entrar con el administrador y cambiar su contraseña

1. Inicie sesión en la consola con `AdminUsername` y `AdminPassword`.
2. Cambie la contraseña desde la consola.
3. Compruebe que la contraseña inicial ya no está en el servidor:

```powershell
Import-Module WebAdministration
(Get-ItemProperty "IIS:\AppPools\EdgeGuardHub" -Name environmentVariables).Collection | Where-Object { $_.name -like 'EDGEGUARD_ADMIN*' } | Select-Object name
```

**Debe ver:** nada. La etapa 10 borra `EDGEGUARD_ADMIN_USERNAME` y
`EDGEGUARD_ADMIN_PASSWORD` del app pool al confirmar la cuenta.

**Si aparece alguna:** el instalador avisó que no pudo borrarla. Bórrela a mano en
IIS Manager (app pool `EdgeGuardHub` → Configuración avanzada → variables de
entorno), empezando por la contraseña, que está en claro dentro de la
configuración de IIS.

---

## La instalación terminó cuando…

- [ ] El app pool y el sitio están en `Started` (Paso 7)
- [ ] Las variables del app pool están completas (Paso 8)
- [ ] `/health/live` responde `200` (Paso 9)
- [ ] La consola carga en el navegador y la conexión en tiempo real usa WebSocket (Paso 10)
- [ ] El `web.config` del Hub desactiva WebDAV en el sitio (Paso 10)
- [ ] Hay llaves en el key ring (Paso 11)
- [ ] La regla del puerto 8001 existe y está acotada (Paso 12)
- [ ] El administrador entra, ya cambió su contraseña y no queda ninguna variable `EDGEGUARD_ADMIN_*` (Paso 13)

Y para el registro de cambio:

- [ ] El registro del instalador (`log\install-<fecha y hora>.log`)
- [ ] `C:\inetpub\EdgeGuard\Hub\installed.json`, con la versión esperada
- [ ] La ruta del respaldo, si había una instalación anterior
- [ ] Si la etapa 02 devolvió 3010: la fecha del reinicio programado

Con esto el Hub **funciona**. Todavía no está listo para producción: faltan los
pasos siguientes.

---

## Después de instalar

Estas tareas son manuales y se cierran **antes** de poner el Hub en servicio.

### Paso 14. Configurar HTTPS

El instalador deja el sitio solo en HTTP, a propósito. El enlace HTTPS se añade a
mano y ninguna actualización lo toca ni lo borra.

1. Importe el certificado en IIS Manager → *Certificados de servidor* → *Importar*. Queda en el almacén `LocalMachine\My`.
2. Añada al sitio `EdgeGuard.Hub` un enlace HTTPS en el puerto 443, sin nombre de host, igual que el de HTTP, salvo que el certificado exija SNI.
3. Configure la redirección de HTTP a HTTPS.
4. Reinicie el app pool y repita los Pasos 9 y 10 con `https://`.
5. Limite el servidor a TLS 1.2 o superior, según la política de su organización.

**No cambie `Jwt__Issuer` al pasar a HTTPS.** Es solo una etiqueta del emisor de
las sesiones, no una dirección. Cambiarla cierra todas las sesiones abiertas y no
arregla nada.

**Hágalo antes de instalar los nodos.** Los nodos se configuran con la dirección
del Hub, y después de registrarse la guardan en su propia base.

### Paso 15. Revisar la cuenta con la que corre el Hub

Por defecto el app pool corre como `LocalSystem`, que tiene control total del
servidor. Es lo que deja el instalador, aunque la recomendación para producción
es una cuenta con menos privilegios.

Para usar otra, ponga en `hub-install.psd1` la clave `AppPoolIdentity` con
`ApplicationPoolIdentity`, `NetworkService` o `LocalService`, y ejecute
`.\install.ps1 -Mode Repair`. Después dé a esa cuenta permiso de escritura sobre
tres carpetas; el instalador no lo hace, porque con `LocalSystem` no hace falta:

```powershell
icacls "C:\inetpub\EdgeGuard\Hub\logs" /grant "IIS AppPool\EdgeGuardHub:(OI)(CI)M" /T
icacls "C:\inetpub\EdgeGuard\Hub\workspace" /grant "IIS AppPool\EdgeGuardHub:(OI)(CI)M" /T
icacls "C:\inetpub\edgeguard\dp-keys" /grant "IIS AppPool\EdgeGuardHub:(OI)(CI)M" /T
```

| Carpeta | Para qué la usa el Hub |
|---|---|
| `<InstallPath>\logs` | Sus registros |
| `<InstallPath>\workspace\reports` | Los PDF de reportes de los estudios |
| `<DataProtectionKeyPath>` | El key ring |

### Paso 16. Acotar el puerto 8001

Si instaló con `Hl7RemoteAddress = 'Any'`, ciérrelo a la subred del HIS/RIS. La
forma recomendada es cambiar la clave en `hub-install.psd1` y ejecutar:

```powershell
.\install.ps1 -Mode Repair
```

Así el servidor y el archivo de configuración quedan de acuerdo. La alternativa
directa, que no deja constancia en el archivo:

```powershell
Get-NetFirewallRule -DisplayName 'EdgeGuard Hub - HL7 MLLP' | Set-NetFirewallRule -RemoteAddress '10.20.30.0/24'
```

**Debe ver:** el Paso 12 con `RemoteAddress` igual a la subred.

### Paso 17. Retirar las contraseñas del servidor

- [ ] Guarde una copia de `hub-install.psd1` en el resguardo de credenciales de su organización: la necesitará para actualizar
- [ ] **Borre `hub-install.psd1` del servidor.** Tiene en claro la contraseña de PostgreSQL y la del administrador
- [ ] Si usó la variable `EDGEGUARD_SETUP_DBPASSWORD`, bórrela
- [ ] Archive el registro del instalador donde el acceso esté controlado

### Paso 18. Reiniciar el servidor, si quedó pendiente

Solo si la etapa 02 devolvió el código 3010. Hasta reiniciar, el Hub no atiende
de forma fiable. Después del reinicio repita el Paso 9.

### Paso 19. Programar respaldos y revisión diaria

Siga el manual *2. Operación y soporte*, que viene en este mismo paquete:

| Tarea | Dónde |
|---|---|
| Respaldo diario de la base | Apartado 3.3 |
| Respaldo del key ring y de la configuración | Apartado 3.4. Hágalo hoy mismo |
| Revisión diaria | Apartado 1 |

> **El key ring entra en el respaldo.** Si se pierde, cada nodo registrado tiene
> que volver a autenticarse con el Hub.

> **Más adelante, no hoy: las banderas de despliegue coordinado.** Dos claves
> quedan en `$false` a propósito y se activan **solo cuando todos los nodos ya
> tienen la versión nueva**. Se activan cambiando el `.psd1` y ejecutando
> `.\install.ps1 -Mode Repair`.
>
> | Clave | Qué cambia al activarla |
> |---|---|
> | `NodeAuthEnforce` | El Hub rechaza a los nodos que no firman sus peticiones. Los nodos antiguos dejan de comunicarse |
> | `Hl7ValidateBeforeAck` | El Hub valida cada mensaje HL7 antes de confirmarlo. Cambia el acuerdo con el HIS/RIS |

---

## Siguiente: instalar los nodos

Con el Hub instalado, verificado y con HTTPS, ya se pueden instalar los nodos de
las sedes. Se hace con el paquete del nodo y su guía, *Nodo 1. Instalación*.

Lo que quien instala los nodos necesita de usted:

| Dato | Ejemplo |
|---|---|
| La dirección del Hub, tal como la verá la sede | `https://10.20.30.40` |
| Una cuenta en la consola del Hub, para ver aparecer el nodo y asignarle su PACS | — |
| Que el servidor de la sede alcance al Hub, y que el Hub alcance al nodo en su puerto de API (5120 por defecto) | Lo confirma el administrador de red |

En el Hub no hay que emitir nada antes: cada nodo pide solo su permiso de
registro al arrancar.

---

## Si algo falla durante la instalación

### Antes de que arranque el instalador

| Lo que ve | Causa | Qué hacer |
|---|---|---|
| «la ejecución de scripts está deshabilitada en este sistema» | La política de PowerShell no deja ejecutar scripts | `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force` en la misma ventana (Paso 4) |
| «no está firmado digitalmente» | Windows marcó los archivos como descargados de internet | `Get-ChildItem -Path C:\Deploy\EdgeGuard\hub -Recurse \| Unblock-File` (Paso 2) |
| `Configuración inválida` | Hay errores en `hub-install.psd1`. El instalador los lista todos juntos | Corríjalos y repita el ensayo |
| `'DbPassword' sigue con el valor de ejemplo` | No se cambió `CAMBIAR_ANTES_DE_INSTALAR` | Ponga la contraseña real |
| `'AdminPassword' no cumple la política del Hub` | Contraseña demasiado simple | Mínimo 8 caracteres, con mayúscula, minúscula, número y carácter especial |
| `Falta 'AdminPassword' y es una instalación nueva` | No hay contraseña de administrador | Póngala en el `.psd1` |
| `Clave desconocida en el archivo de configuración` | Una clave mal escrita | Corrija el nombre; el instalador no la adivina |
| `'DataProtectionKeyPath' no puede estar dentro de 'InstallPath'` | El key ring quedaría dentro de la instalación | Use una carpeta fuera de `InstallPath` |

### Problemas por etapa del instalador

| Etapa y mensaje | Causa | Qué hacer |
|---|---|---|
| **01** — «requiere una consola elevada» | La ventana no se abrió como administrador | Paso 4 |
| **01** — «no contiene wwwroot/index.html» | El paquete llegó sin la interfaz web | No se repara en el servidor: pida un paquete nuevo al proveedor |
| **01** — «Checksum incorrecto» | Un archivo de `data\` está dañado o no es el declarado | Vuelva a descomprimir el paquete original (Paso 2) |
| **01** — «checksums.sha256 no verificó ningún archivo» | Los nombres no coinciden con los de `data\` | Vuelva a descomprimir el paquete original |
| **01** — «Espacio insuficiente» | Menos de 5 GB libres | Libere espacio o cambie `InstallPath` |
| **01** — «El puerto 80 ya está reservado en IIS» | Otro sitio, casi siempre el Default Web Site, tiene ese puerto | Elimine ese enlace en IIS Manager, o dé al Hub otro `Port`. **Detener el sitio no basta**: lo recupera al reiniciar |
| **01** — «está ocupado por un proceso ajeno a IIS» | Otro programa usa el puerto | `Get-NetTCPConnection -State Listen -LocalPort 80` dice cuál. Libérelo o cambie `Port` |
| **01** — aviso: «El puerto MLLP 8001 ya está en uso» | Otro programa usa el puerto HL7 | No detiene la instalación, pero el Hub no podrá recibir mensajes. Libere el puerto o cambie `Hl7Port` |
| **02** — «Falta el ASP.NET Core Hosting Bundle» | No está instalado ni viene en `data\` | Pida el paquete completo. La descarga automática está desactivada a propósito |
| **02** — código 3010 | Se instaló bien, pero pide reiniciar | Paso 18 |
| **03** — no se pudo habilitar WebSockets | La característica está bloqueada en el servidor | Imprescindible: sin ella no hay actualización en tiempo real. Habilítela a mano y repita |
| **04** — `3D000` | La base no existe | El DBA la crea. El instalador no lo hace |
| **04** — `28000` | El usuario no existe o `pg_hba.conf` rechaza la conexión | Coordine con el DBA |
| **04** — `28P01` | Contraseña incorrecta | Corrija `DbPassword` |
| **04** — «no tiene permiso CREATE» | Falta el permiso | El DBA ejecuta `GRANT CREATE ON SCHEMA public TO <usuario>;` |
| **04** — «psql no está disponible» | No hay cliente de PostgreSQL en el servidor | **No es un error.** La contraseña y los permisos se comprueban en la etapa 10 |
| **05** — no se puede descomprimir, archivos en uso | IIS no soltó los archivos de la versión anterior | Detenga el app pool a mano y repita |
| **06** — «El módulo WebAdministration no está disponible» | Falta la consola de administración de IIS | Revise el resultado de la etapa 03 |
| **07** — «La variable … no quedó escrita» | No se pudo escribir en la configuración de IIS | Revise los permisos sobre `applicationHost.config` |
| **08** — key ring dentro del directorio de instalación | `DataProtectionKeyPath` mal puesto | Muévalo fuera de `InstallPath` |
| **10** — llaves de Data Protection **EFÍMERAS** | La ruta del key ring no llegó al Hub | **Grave.** Revise las variables del app pool (Paso 8) y ejecute `-Mode Repair` antes de instalar nodos |
| **10** — «no respondió en /health/live» | El Hub no arrancó | Revise `C:\inetpub\EdgeGuard\Hub\logs`. Lo más común: contraseña de PostgreSQL incorrecta que la etapa 04 no pudo comprobar por falta de `psql` |
| **10** — «respondió 404 en /health/live» | El Hub arrancó, pero no tiene esa ruta | El paquete es anterior a este instalador o no es el correcto. No se reintenta: pida el paquete correcto |
| **10** — aviso `/health/ready HTTP 503` | Una de las comprobaciones de disponibilidad no está bien | **Solo informa, no detiene.** El texto dice cuál: `database`, `storage` o `hl7-listener`. Revísela antes de poner el Hub en servicio |
| **10** — «la cuenta de administrador no pudo iniciar sesión» | La cuenta ya existía con otra contraseña, o el Hub no la creó | El mensaje incluye el motivo que dio el Hub (`Admin seed skipped`). Vea la tabla siguiente |
| **10** — informa que `WebDAVModule` está activo en el sitio | El `web.config` del Hub no está o fue modificado | Vea [La consola falla al guardar o asignar (405 en PUT o DELETE)](#la-consola-falla-al-guardar-o-asignar-405-en-put-o-delete) |

### Problemas al verificar o después de instalar

| Lo que ve | Qué pasa y qué hacer |
|---|---|
| Error **500.19** en cada página | Está el runtime de ASP.NET Core pero falta el módulo de IIS (`AspNetCoreModuleV2`). Reinstale el Hosting Bundle completo; la etapa 02 lo detecta |
| Texto en crudo en lugar de la consola | El paquete llegó sin la interfaz web. Pida un paquete nuevo al proveedor |
| La consola no se actualiza sola, el resto funciona | WebSockets deshabilitado en el sitio (Paso 10) |
| **El HIS/RIS deja de recibir confirmaciones tras un rato sin actividad** | El app pool se apagó por inactividad. Compruebe el Paso 8 y ejecute `-Mode Repair` |
| Los usuarios pierden la sesión tras una actualización | Cambió la clave de las sesiones (`Jwt__SecretKey`). El instalador la conserva: revise si alguien recreó el app pool a mano |
| Los nodos fallan al autenticarse tras un reinicio del app pool | Llaves efímeras o key ring perdido (Paso 11) |
| La instalación terminó bien pero nadie puede entrar | `AdminPassword` iba vacía. La etapa 10 lo avisa. Póngala en el `.psd1` y ejecute `-Mode Repair` |
| La etapa 10 dice que el administrador no pudo iniciar sesión | El instalador no cambia la contraseña de una cuenta que ya existe. Use la contraseña que ya tenía esa cuenta, o vea la fila siguiente |
| Se perdió la contraseña del administrador | El instalador no la cambia en cuentas que ya existen. Cámbiela desde la consola, o dé de alta la cuenta con el script `seed-admin.sql`. Ese script no viene en el paquete de instalación: pídalo al proveedor |

### La consola falla al guardar o asignar (405 en PUT o DELETE)

**Lo que ve:** la consola muestra un error genérico al guardar o asignar algo
—por ejemplo, al asignar un PACS a un nodo, o al editar o deshabilitar un
servidor—. El registro del Hub no dice nada. El registro de IIS muestra esas
peticiones `PUT` o `DELETE` con el código `405`.

**La causa:** el servidor tiene instalada la característica de Windows
**WebDAV Publishing**. El módulo WebDAV de IIS se queda con las peticiones `PUT`
y `DELETE` y responde `405` antes de que lleguen al Hub. Por eso el Hub no
registra nada.

**La corrección ya viene en el Hub desde la versión 1.5.1:** un `web.config`
propio que quita el módulo WebDAV y su manejador **solo en el sitio del Hub**. El
instalador lo despliega sin cambiarlo y lo comprueba en su verificación final.

**Qué hacer:**

1. Confirme el síntoma en el registro de IIS. Primero, dónde está:

```powershell
Get-Website -Name EdgeGuard.Hub | Select-Object id, @{n='Carpeta';e={$_.logFile.directory}}
```

2. Busque las peticiones rechazadas en la subcarpeta `W3SVC<id>` de esa carpeta (con la configuración por defecto, `C:\inetpub\logs\LogFiles\W3SVC<id>`):

```powershell
Select-String -Path "C:\inetpub\logs\LogFiles\W3SVC<id>\*.log" -Pattern '(PUT|DELETE) .* 405 '
```

3. Compruebe el `web.config` del Hub (Paso 10). Debe tener `<remove name="WebDAVModule" />` y `<remove name="WebDAV" />`.
4. Si no las tiene, la versión instalada es anterior a la 1.5.1, o alguien cambió el archivo: actualice a la 1.5.1 o posterior, o ejecute el instalador de nuevo para reponerlo.
5. Si las tiene y el error sigue, escale con las líneas del registro de IIS del punto 2.

**No desinstale WebDAV Publishing del servidor.** Quitaría el síntoma, pero
rompería cualquier otro sitio del mismo IIS que use WebDAV. La corrección va solo
en el sitio del Hub, y en un servidor sin WebDAV no tiene ningún efecto.

### Reunir evidencia para escalar

```powershell
$stamp = Get-Date -Format yyyyMMdd-HHmmss
$out = "C:\Temp\edgeguard-diag-$stamp"; New-Item -ItemType Directory -Force -Path $out | Out-Null
Copy-Item "C:\Deploy\EdgeGuard\hub\log\*.log" $out -Force
Copy-Item "C:\inetpub\EdgeGuard\Hub\logs\*.log" $out -Force
Copy-Item "C:\inetpub\EdgeGuard\Hub\installed.json" $out -Force
Get-EventLog -LogName Application -Newest 200 | Export-Csv "$out\app-eventlog.csv" -NoTypeInformation
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip"
```

> **Revise el paquete antes de enviarlo.** El registro del instalador oculta las
> contraseñas, pero los registros del Hub pueden contener datos de pacientes si
> `RedactionMode` no es `Strict`.

---

## Más adelante: actualizar, reparar, revertir y desinstalar

Esta parte no se usa durante la instalación. Se usa después, con el mismo
instalador y la misma consola elevada.

### Cómo decide el instalador qué hacer

Por defecto (`-Mode Auto`) el instalador lee `installed.json` en la carpeta de
instalación:

| Lo que encuentra | Qué hace |
|---|---|
| No hay `installed.json` | `Install`: instalación nueva |
| Hay, y el paquete de `data\` es el mismo que ya está instalado | `Repair`: vuelve a aplicar la configuración |
| Hay, y el paquete es otro | `Update`: instala la versión nueva |

Compara la huella del paquete, no el número de versión: así distingue dos
paquetes de la misma versión.

### Qué conserva cada modo

| Modo | Aplicación | `workspace\` y `logs\` | Key ring | Clave de sesiones | Base de datos |
|---|---|---|---|---|---|
| `Install` | La reemplaza | Las conserva | Lo conserva | La conserva si existe | No la toca |
| `Update` | La reemplaza | Las conserva | Lo conserva | **La conserva** | No la toca |
| `Repair` | **No la toca** | Las conserva | Lo conserva | **La conserva** | **No la toca**: se salta la etapa 04 |

- La clave de sesiones no cambia en las actualizaciones a propósito: cambiarla sacaría a todos los usuarios de la consola.
- `workspace\` guarda los PDF de reportes de los estudios. Reemplazarla dejaría los estudios apuntando a archivos que ya no están.
- `logs\` conserva el rastro de la versión anterior, útil si la actualización sale mal.

### Actualizar a una versión nueva

Hay corte de servicio: la etapa 05 detiene el app pool y espera hasta 30
segundos a que IIS suelte los archivos. Pida ventana de cambio.

1. **Respalde la base de datos justo antes** (DBA), como indica el apartado 3.3 del manual *2. Operación y soporte*, y anote dónde quedó el archivo. Es obligatorio: algunas versiones depuran datos al arrancar y ese respaldo es la única forma de recuperarlos.
2. Compruebe y descomprima el paquete nuevo en una carpeta nueva, como en los Pasos 1 y 2. Por ejemplo `C:\Deploy\EdgeGuard\hub-<versión>`.
3. Ponga en esa carpeta su `hub-install.psd1`, con los mismos valores de la instalación. `AdminPassword` puede ir vacía: la cuenta ya existe.
4. Abra PowerShell como administrador en esa carpeta (Paso 4).
5. Ensaye: `.\install.ps1 -DryRun`. **Debe ver** `Modo resuelto: Auto → Update`.
6. Actualice: `.\install.ps1`.
7. **Anote la ruta del respaldo** que muestra la etapa 05: `<InstallPath>.backup-<fecha y hora>`.
8. Repita las comprobaciones de los Pasos 7 a 13.
9. Borre otra vez `hub-install.psd1` del servidor (Paso 17).
10. Conserve el respaldo de la etapa 05 hasta que acabe el periodo de estabilización acordado.

> **Si descomprime la versión nueva sobre la carpeta anterior**, en `data\`
> quedan dos paquetes. El instalador usa el de versión mayor y lo dice en el
> resumen. Para no depender de eso, use una carpeta nueva o indique el paquete con
> `-PackagePath`.

> **De la 1.4.2 a la 1.5.0 o posterior:** en el primer arranque, el Hub elimina
> las asignaciones nodo–PACS duplicadas que dejaron versiones anteriores. Conserva
> una por pareja y crea un índice que impide repetirlas. No toca nodos, PACS,
> estudios ni auditoría, pero las filas eliminadas solo se recuperan con el
> respaldo del punto 1.

> **A la 1.6.0: primero el Hub, después los nodos.** En el primer arranque, el
> Hub crea la tabla donde registra a qué PACS se envió cada estudio. No modifica
> ni borra datos existentes. Mientras un nodo siga en una versión anterior,
> funciona igual, pero el Hub solo registra el PACS principal de ese nodo. Los
> estudios recibidos antes de actualizar aparecen como «Sin registro de destino».

### Volver a aplicar la configuración (Repair)

Sirve cuando alguien tocó IIS a mano y algo dejó de funcionar: variables borradas
al recrear el app pool, sitio apuntando a otra carpeta, la carpeta del key ring
desaparecida. También para aplicar un cambio de configuración —como
`Hl7RemoteAddress`, `NodeAuthEnforce` o `CorsAllowedOrigins`— sin reinstalar la
aplicación.

```powershell
.\install.ps1 -Mode Repair
```

Se salta las etapas 02, 04 y 05: no toca el Hosting Bundle, ni la base, ni la
aplicación.

### Si la instalación o la actualización falla: reversión automática

Si una etapa **de la 05 en adelante** falla, el instalador:

1. Restaura el respaldo `<InstallPath>.backup-<fecha y hora>`.
2. Vuelve a arrancar el app pool anterior.
3. Conserva el respaldo.

Antes de la etapa 05 no hay nada que revertir: no se había tocado nada.

Si la reversión misma falla, el registro lo dice y el respaldo sigue completo en
su sitio. Restáurelo como en el apartado siguiente.

### Volver a la versión anterior a mano

```powershell
Import-Module WebAdministration
Stop-WebAppPool -Name EdgeGuardHub
Remove-Item -Path "C:\inetpub\EdgeGuard\Hub\*" -Recurse -Force -Exclude 'workspace','logs'
Copy-Item -Path "C:\inetpub\EdgeGuard\Hub.backup-<fecha y hora>\*" -Destination "C:\inetpub\EdgeGuard\Hub" -Recurse -Force
Start-WebAppPool -Name EdgeGuardHub
```

> **Cuidado con la base de datos.** El Hub actualiza sus tablas al arrancar y no
> deshace esos cambios. Una versión anterior sobre una base ya actualizada puede
> no funcionar. Coordine con el DBA antes de revertir.
>
> **Caso concreto: volver de la 1.5.0 o posterior a la 1.4.2.** La 1.4.2 crea una fila nueva
> al reasignar un PACS, y el índice de la 1.5.0 la rechaza: reasignar daría
> error. Para revertir, restaure **también** la base desde el respaldo del punto 1
> de la actualización, no solo la aplicación.

### Desinstalar

Primero vea qué se borraría, sin borrar nada; después desinstale:

```powershell
.\bin\Uninstall-Hub.ps1 -DryRun
.\bin\Uninstall-Hub.ps1
```

Pide escribir `DESINSTALAR` para confirmar. Borra el sitio, el app pool, la regla
del puerto 8001 y la aplicación.

**Conserva por defecto** el key ring, `workspace\` y `logs\`.

**La base de datos nunca se toca.** Los datos clínicos no son del instalador.

El desinstalador no lee `hub-install.psd1`: usa los nombres y rutas por defecto.
Si los cambió al instalar, indíquelos con `-SiteName`, `-AppPoolName`,
`-InstallPath` y `-DataProtectionKeyPath`.

`-Purge` borra también el key ring, `workspace\` y `logs\`. **No se puede
deshacer** y tiene consecuencias: sin el key ring, cada nodo registrado tiene que
volver a autenticarse con el Hub.

---

## Referencia

### Qué trae el paquete

El archivo `edgeguard-hub-<versión>-instalador.zip` contiene:

```
install.ps1                  El instalador. Es lo único que se ejecuta
hub-install.example.psd1     El ejemplo de configuración. Se copia como hub-install.psd1
README.md                    Referencia técnica del instalador
version.json                 Qué versión y qué código se entregan
bin\                         Las etapas del instalador y el desinstalador. No se tocan
data\
  edgeguard-hub-<versión>.zip        La aplicación: API, consola web y receptor HL7
  dotnet-hosting-<versión>-win.exe   El Hosting Bundle de Microsoft
  checksums.sha256                   Las huellas de lo anterior
manuales\                    Esta guía, el manual de operación y la tarjeta
log\                         Aquí escribe el instalador su registro
```

No hay nada que compilar ni descargar. Un servidor sin salida a internet instala
igual: el Hosting Bundle viaja en `data\`.

El paquete **no** incluye PostgreSQL.

**Las huellas se comprueban solas.** El instalador compara cada archivo de
`data\` con `checksums.sha256` antes de tocar nada, también en el ensayo, y se
detiene si algo no coincide. La huella del Paso 1, la que el proveedor le da por
otro canal, protege además contra un paquete alterado.

### Cómo se crea el administrador inicial

1. La etapa 07 guarda `AdminUsername` y `AdminPassword` como variables del app pool (`EDGEGUARD_ADMIN_USERNAME` y `EDGEGUARD_ADMIN_PASSWORD`).
2. Al arrancar, el Hub crea la cuenta si no existe ninguna con ese nombre. Si ya existe, no la toca.
3. La etapa 10 inicia sesión de verdad (`POST /api/auth/login`) para comprobar que se podrá entrar a la consola.
4. Confirmada la cuenta, la etapa 10 borra las dos variables del app pool, para no dejar la contraseña en claro en la configuración de IIS.

Se comprueba iniciando sesión, y no leyendo el registro, porque el Hub, ante una
contraseña vacía o que no cumple la política, solo escribe un aviso y no crea la
cuenta: arranca normal y responde a `/health/live`. Entrar es la única prueba.

El instalador valida la política de la contraseña antes de empezar, así que un
error se ve en el ensayo y no al final.

> **El token de arranque de los nodos es otra cosa.** Sirve para registrar
> nodos, no administradores. Lo pide el propio nodo al Hub
> (`POST /api/edge/token`) o lo emite un administrador con
> `POST /api/nodes/bootstrap-tokens`. Se emite cuando se pide, nunca al arrancar
> el Hub.

### Configuración y variables del app pool

| Clave de `hub-install.psd1` | Variable del app pool |
|---|---|
| `DbHost`, `DbPort`, `DbName`, `DbUser` y la contraseña | `EDGEGUARD_HUB_CONNECTIONSTRING` |
| *(la genera el instalador, 64 caracteres)* | `Jwt__SecretKey` |
| `HostHeader` | `Jwt__Issuer`, como `http://<HostHeader>`. Solo etiqueta; no cambia el enlace del sitio |
| `AdminUsername` | `EDGEGUARD_ADMIN_USERNAME`, en minúsculas. **La etapa 10 la borra** |
| `AdminPassword` | `EDGEGUARD_ADMIN_PASSWORD`. **La etapa 10 la borra** al confirmar la cuenta |
| `DataProtectionKeyPath` | `DataProtection__KeyPath` |
| `InstanceId` | `Diagnostics__InstanceId` |
| `RedactionMode` | `Diagnostics__Redaction__Mode` |
| `CorsAllowedOrigins` | `Cors__AllowedOrigins__0`, `__1`, … |
| `Hl7Enabled`, `Hl7Port` | `Hl7Listener__Enabled`, `Hl7Listener__Port` |
| `Hl7ValidateBeforeAck` | `Hl7Listener__ValidateBeforeAck` |
| `NodeAuthEnforce` | `NodeAuth__Enforce` |
| — | `ASPNETCORE_ENVIRONMENT` = `Production` |

Solo las usa el instalador y no llegan al Hub: `PackagePath`, `InstallPath`,
`SiteName`, `AppPoolName`, `AppPoolIdentity`, `Hl7RemoteAddress` y
`AllowHostingBundleDownload`.

Los nombres de las variables salen del código del Hub, no de guías anteriores:
es `EDGEGUARD_HUB_CONNECTIONSTRING` (no `HUB_DB_CONNECTION_STRING`) y
`Jwt__SecretKey` (no `Jwt__Secret`).

### Parámetros de install.ps1

| Parámetro | Para qué |
|---|---|
| `-DryRun` | Ensayo: recorre todo sin escribir nada |
| `-Mode Auto\|Install\|Update\|Repair` | Qué hacer. Por defecto `Auto` |
| `-NonInteractive` | No pregunta nada. Si falta algo, se detiene y lo lista todo |
| `-ConfigFile <ruta>` | Otro archivo de configuración. Por defecto, `hub-install.psd1` junto al instalador |
| `-PackagePath <ruta>` | Un paquete concreto de `data\` |
| `-AllowHostingBundleDownload` | Permite descargar el Hosting Bundle. Exige fijar dirección y huella en `bin\02-Install-HostingBundle.ps1`, que vienen vacías a propósito |
| `-InstallPath`, `-SiteName`, `-AppPoolName`, `-HostHeader`, `-Port` | Cambian un valor; ganan sobre el archivo |
| `-DbHost`, `-DbPort`, `-DbName`, `-DbUser` | Lo mismo para la base de datos |
| `-DbCredential <PSCredential>` | La credencial de PostgreSQL. Gana sobre todo lo demás |

**Al terminar devuelve:** `0` si todo salió bien, `1` si se detuvo por un error,
`2` si usted canceló en la confirmación.

### Contraseña de PostgreSQL: de dónde la toma el instalador

En este orden; gana la primera que encuentre:

1. `-DbCredential`
2. La variable de entorno `EDGEGUARD_SETUP_DBPASSWORD`
3. `DbPassword` en `hub-install.psd1`
4. La pregunta en pantalla
5. Con `-NonInteractive` y sin ninguna de las anteriores: se detiene y lo dice

Para no escribirla en disco, pídala en pantalla:

```powershell
$cred = Get-Credential -UserName edgeguard -Message "PostgreSQL"
.\install.ps1 -DbCredential $cred -NonInteractive
```

O tómela de una bóveda de secretos y bórrela al terminar:

```powershell
$env:EDGEGUARD_SETUP_DBPASSWORD = (Get-SecretFromVault); .\install.ps1 -NonInteractive; Remove-Item Env:\EDGEGUARD_SETUP_DBPASSWORD
```

### Con y sin archivo de configuración

| Situación | Qué hace el instalador |
|---|---|
| Sin `hub-install.psd1` | Pregunta campo por campo, muestra el resumen y pide confirmar |
| Con `hub-install.psd1` | Solo valida, muestra el resumen y pide confirmar |
| Con archivo y `-NonInteractive` | Valida y ejecuta sin preguntar. Útil para automatizar |
| Sin archivo y `-NonInteractive` | Se detiene y lista todo lo que falta |

### Dónde queda cada cosa

| Ruta | Qué hay | ¿Sobrevive a una actualización? |
|---|---|---|
| `C:\inetpub\EdgeGuard\Hub\` | La aplicación, con su `web.config` | No: se reemplaza |
| `…\Hub\logs\` | Los registros del Hub | **Sí** |
| `…\Hub\workspace\reports\` | Los PDF de reportes de los estudios | **Sí** |
| `…\Hub\installed.json` | Versión, huella, fecha, quién instaló y en qué equipo | No: se reescribe |
| `C:\inetpub\edgeguard\dp-keys\` | El key ring | **Sí**: está fuera de la instalación |
| `<InstallPath>.backup-<fecha y hora>` | El respaldo de la instalación anterior | Se conserva |
| `<carpeta del paquete>\log\install-<fecha y hora>.log` | El registro del instalador, sin contraseñas | Se acumulan |

---

## Control del documento

| Campo | Valor |
|---|---|
| Aplica a | El instalador del Hub EdgeGuard, versión del paquete de entrega |
| Documentos del mismo paquete | *2. Operación y soporte* y *3. Tarjeta de diagnóstico* |
| Revisión | 2.0 — 2026-12-16 |

> **Mantenimiento.** Esta guía describe el instalador tal como está hecho. Si una
> versión nueva añade una etapa, cambia una variable o agrega una comprobación,
> hay que revisar el Paso 6, «Después de instalar» y «Configuración y variables
> del app pool».
