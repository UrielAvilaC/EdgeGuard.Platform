# Nodo EdgeGuard: guía de instalación

Esta guía instala un **nodo EdgeGuard** en el servidor de una sede. El nodo
recibe los estudios de las modalidades, los guarda un momento y los reenvía al
PACS. Siga los pasos en orden, de arriba abajo. Cada paso dice qué hacer, qué
debe ver si salió bien y, si no, a qué apartado de problemas ir.

> **Orden de instalación de la plataforma.** Las piezas se instalan en este
> orden, y cada una necesita la anterior:
>
> 1. **La base de datos PostgreSQL del Hub**, que entrega el DBA.
> 2. **El Hub**, con la guía *1. Instalación* del paquete del Hub.
> 3. **Los nodos**, uno por sede, con esta guía.
>
> **No instale un nodo sin un Hub instalado y accesible desde la sede.** El
> instalador lo comprueba antes de tocar nada y se detiene si no lo encuentra.

> **En breve.**
>
> | Tema | Detalle |
> |---|---|
> | **Qué instala** | El nodo, como servicio de Windows, con su configuración, sus carpetas de datos y dos reglas de firewall |
> | **Dónde** | Windows Server o Windows 10/11, en la sede |
> | **Qué no instala** | El Hub, el PACS, las reglas de ruteo ni la configuración de las modalidades |
> | **Quién ejecuta** | Personal técnico con permisos de administrador en el servidor de la sede |
> | **Quién más participa** | El administrador de red (alcance al Hub y direcciones de modalidades y PACS), el responsable de la aplicación (nombre del nodo, AE title, PACS) y el responsable de la sede (ventana y aviso a los técnicos) |
> | **Se puede deshacer** | Sí. Si algo falla después de copiar los archivos, el instalador vuelve solo a lo que había |

---

## Antes de empezar

No empiece la instalación hasta tener todo lo de este apartado. Lo que falte
aquí detiene la instalación a la mitad.

### Palabras que usa esta guía

| Palabra | Qué significa |
|---|---|
| **Hub** | El servidor central y su consola web, donde se ven y se configuran todos los nodos |
| **Modalidad** | El equipo que toma los estudios: tomógrafo, rayos X, ultrasonido |
| **PACS** | El sistema donde se archivan los estudios y los ven los médicos |
| **AE title** | El nombre con el que un equipo se identifica en DICOM, el protocolo de imágenes médicas. Máximo 16 caracteres, sin espacios |
| **Servicio** | Un programa que Windows mantiene en marcha sin ventana. El del nodo se llama `EdgeGuardNode` |
| **C-ECHO** | La prueba de conexión de DICOM: un «¿me oyes?» entre dos equipos |
| **Consola elevada** | Una ventana de PowerShell abierta con «Ejecutar como administrador» |
| **Ensayo (`-DryRun`)** | Una ejecución del instalador que revisa todo sin cambiar nada |

### Primero: el Hub

- [ ] El Hub está instalado y terminó su guía, incluido HTTPS si se va a usar. Después de registrarse, el nodo guarda la dirección del Hub en su propia base, y cambiarla ya no es tan simple
- [ ] Las llaves del Hub están en disco (Paso 11 de la guía del Hub). Si no lo están, no instale nodos todavía
- [ ] Tiene la dirección del Hub tal como la verá la sede, por ejemplo `https://10.20.30.40`
- [ ] Tiene una cuenta en la consola del Hub, para ver aparecer el nodo y asignarle su PACS
- [ ] Conoce los datos del PACS al que enviará el nodo, para darlo de alta y asignarlo en el Hub (Paso 10)

**En el Hub no hay que emitir nada antes.** Al arrancar, el nodo pide al Hub su
permiso de registro de un solo uso (el *token de arranque*) y se registra solo.
Hay una alternativa, para quien prefiera emitir ese token a mano; está en
[El token de arranque](#el-token-de-arranque).

Desde el servidor de la sede, compruebe que el Hub contesta:

```powershell
Invoke-RestMethod https://10.20.30.40/api/info
```

Cambie la dirección por la de su Hub.

**Debe ver:** una respuesta con los campos `service` y `version`.

**Si no contesta:** resuélvalo con el administrador de red antes de seguir. Si el
Hub todavía no existe y aun así hay que instalar el nodo, vea
[Instalar sin Hub disponible](#instalar-sin-hub-disponible).

### Lo que debe existir en la sede

- [ ] Windows Server o Windows 10/11
- [ ] Una cuenta con permisos de administrador local
- [ ] Al menos **3 GB libres** en la unidad de los programas y en la de los datos. Con menos, el instalador se detiene
- [ ] El puerto DICOM (11112 por defecto) libre
- [ ] El puerto de la API del nodo (5120 por defecto) libre

**No hace falta instalar .NET.** El paquete trae dentro todo lo que necesita.

> **Por qué los puertos se comprueban antes.** Si el nodo no puede abrir su
> puerto, arranca igual, falla, y Windows lo reinicia tres veces. El resultado
> es un servicio «en marcha» que no recibe nada: un síntoma que no se parece a su
> causa.

**En la red**, confirmado por el administrador de red:

| Desde | Hacia | Para qué |
|---|---|---|
| El servidor de la sede | El Hub, por HTTP o HTTPS | Registrarse y reportar. El instalador lo comprueba |
| El Hub | El nodo, en el puerto 5120 | Enviarle su configuración |
| Las modalidades | El nodo, en el puerto 11112 | Enviarle los estudios |
| El servidor de la sede | El PACS, en su puerto DICOM | Reenviar los estudios |

### Datos a reunir

Sin estos datos, la instalación se detiene a la mitad.

| Dato | Ejemplo | Quién lo entrega |
|---|---|---|
| **Dirección del Hub** | `https://10.20.30.40` | Responsable de la aplicación |
| **Nombre del nodo**, único entre todos los del Hub | `RIS_SEDE_NORTE` | Responsable de la aplicación |
| **AE title** del nodo | `EDGE_NORTE` | Responsable de la aplicación |
| **IP con la que el nodo se anuncia** | `192.168.1.50` | Administrador de red |
| **Identificador de instancia**, distinto en cada nodo | `NODE-NORTE` | Operaciones |
| Direcciones de las modalidades y del PACS | `192.168.1.0/24` | Administrador de red |
| Dirección del Hub, para acotar el puerto 5120 | `10.20.30.40` | Administrador de red |

> **El AE title es la identidad del nodo.** Con él se anuncia al Hub, con él lo
> llaman las modalidades y con él llama al PACS. Los tres salen de un solo valor,
> así que no pueden desalinearse entre sí, pero un nombre mal elegido los
> desalinea a los tres respecto del resto de la red. Acuérdelo con quien
> configura las modalidades **antes** de instalar.

---

## Instalación paso a paso

### Paso 1. Comprobar el paquete recibido

Recibe un archivo `edgeguard-node-<versión>-instalador.zip`. El proveedor le
comunica aparte, por otro canal, su huella SHA-256 (un código que identifica el
archivo exacto). Compárelas:

```powershell
Get-FileHash .\edgeguard-node-<versión>-instalador.zip -Algorithm SHA256
```

**Debe ver:** el mismo código que le dio el proveedor.

**Si no coincide:** no instale. El archivo está dañado o no es el que se envió.
Pida el paquete de nuevo.

### Paso 2. Descomprimir el paquete en el servidor

Descomprímalo en una carpeta de trabajo, por ejemplo
`C:\Instaladores\EdgeGuard\node`. Esa carpeta **no** es donde queda instalado el
nodo: es desde donde se ejecuta el instalador. El nodo se instala en
`C:\EdgeGuard\Node`.

```powershell
Expand-Archive -Path .\edgeguard-node-<versión>-instalador.zip -DestinationPath C:\Instaladores\EdgeGuard\node
Get-ChildItem -Path C:\Instaladores\EdgeGuard\node -Recurse | Unblock-File
```

El segundo comando quita la marca que Windows pone a los archivos descargados.
Sin él, Windows puede impedir que se ejecuten los scripts.

**Debe ver** en `C:\Instaladores\EdgeGuard\node`:

- [ ] `install.ps1` y `node-install.example.psd1`
- [ ] `bin\`, con los scripts del instalador
- [ ] `data\`, con **un solo** `edgeguard-node-<versión>.zip` y `checksums.sha256`
- [ ] `manuales\`, con esta guía y las otras dos

**No descomprima a mano** el `edgeguard-node-<versión>.zip` de `data\`: es la
aplicación, y la despliega el instalador.

> **No debe venir un `node-install.psd1`**, solo el `.example`. Si llega uno, es
> la configuración de **otra sede** y puede llevar su token de arranque: bórrelo.

### Paso 3. Crear el archivo de configuración

El instalador lee sus datos de un archivo llamado `node-install.psd1`. Se crea
copiando el ejemplo:

```powershell
cd C:\Instaladores\EdgeGuard\node
Copy-Item node-install.example.psd1 node-install.psd1
notepad node-install.psd1
```

Es el **único** archivo que se edita. Ponga los datos que reunió:

```powershell
HubBaseUrl       = 'https://10.20.30.40'
NodeName         = 'RIS_SEDE_NORTE'
AeTitle          = 'EDGE_NORTE'
IpAddress        = '192.168.1.50'
FacilityName     = 'Sede Norte'
Location         = 'Sala de RX - Piso 2'
InstanceId       = 'NODE-NORTE'
```

Si ya tiene las direcciones de las modalidades, del PACS y del Hub, acote
también el firewall desde ahora (si no, se hace en el Paso 13):

```powershell
DicomRemoteAddress   = @('192.168.1.0/24')
NodeApiRemoteAddress = @('10.20.30.40')
```

Las carpetas por defecto sirven para casi todas las sedes:

| Clave | Valor por defecto | Qué guarda |
|---|---|---|
| `InstallPath` | `C:\EdgeGuard\Node` | El programa. **Se reemplaza entero en cada actualización** |
| `DatabasePath` | `C:\ProgramData\EdgeGuard\Node\persistence\edge-node.db` | La base del nodo |
| `StorageRootPath` | `C:\ProgramData\EdgeGuard\Node\data` | Los estudios en tránsito |
| `LogPath` | `C:\ProgramData\EdgeGuard\Node\logs` | El registro diario |

> **La base y los estudios van en carpetas separadas.** Si estuvieran juntas, el
> nodo contaría el archivo de la base como si fueran estudios, y la limpieza de
> emergencia borraría estudios para liberar un espacio que no puede liberar. El
> instalador rechaza esa configuración, y el nodo se niega a arrancar con ella.

> **Nada de lo que debe conservarse puede ir dentro de `InstallPath`.** El
> instalador también lo rechaza: cada actualización reemplaza esa carpeta.

**Debe ver:** el archivo guardado con sus valores.

**Si duda de una clave:** cada una está explicada dentro del propio archivo. El
instalador rechaza claves mal escritas y los valores de ejemplo que nadie
cambió, y lo dice en el ensayo del Paso 5.

### Paso 4. Abrir PowerShell como administrador

El instalador se detiene si la consola no está elevada.

```powershell
Start-Process powershell -Verb RunAs
```

En la ventana nueva, autorice los scripts **solo para esta sesión** y vaya a la
carpeta del paquete:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
cd C:\Instaladores\EdgeGuard\node
```

**Debe ver:** el título de la ventana empieza por «Administrador».

### Paso 5. Ensayar la instalación sin cambiar nada

**No se salte este paso.** El ensayo recorre exactamente lo mismo que la
instalación y solo omite los cambios: valida la configuración, comprueba las
huellas del paquete y prueba la conexión con el Hub de verdad.

```powershell
.\install.ps1 -DryRun
```

El instalador muestra un resumen con cada valor y su origen (`archivo`,
`parámetro` o `default`) y pide confirmar con `s`.

**Debe ver:**

- [ ] `Configuración validada`
- [ ] `Auto → Install (no hay instalación previa)` en una sede nueva
- [ ] El paquete con la versión que pretende instalar
- [ ] `integridad verificada` y `paquete válido`
- [ ] `Hub alcanzable` con su versión, y `Hub sano (/health/live)`
- [ ] Ningún error al final

**Si falla:** deténgase, corrija y repita el ensayo. Busque el mensaje en
[Problemas durante la instalación](#problemas-durante-la-instalación).

### Paso 6. Avisar a la sede

Durante la instalación el nodo no recibe estudios.

- [ ] Confirme la ventana con el responsable de la sede
- [ ] Avise a los técnicos de las modalidades que no envíen durante la instalación
- [ ] Tenga abierta la consola del Hub

### Paso 7. Instalar

```powershell
.\install.ps1
```

El instalador muestra el resumen y pide una sola confirmación (`s/N`). Escriba
`s`.

El instalador avanza en etapas numeradas. Usa los mismos números que el
instalador del Hub, por eso no hay 02 ni 03:

| Etapa | Qué hace | Si falla |
|---|---|---|
| 01 | Comprueba permisos, sistema, disco, puertos, paquete y huellas. Decide el modo | No se tocó nada |
| 04 | Comprueba el Hub: que el nombre resuelva, el certificado, que responda, que **sea** un Hub y que esté sano | No se tocó nada |
| 05 | Detiene el servicio si existía, respalda, copia el programa y escribe `installed.json` | Vuelve a lo que había |
| 06 | Registra el servicio y su reinicio automático ante fallos. Lo deja **detenido** | Vuelve a lo que había |
| 07 | Escribe la configuración del nodo (`appsettings.Production.json`) a partir del `.psd1` | Vuelve a lo que había |
| 08 | Crea las carpetas de datos y, si hace falta, les da permisos | Vuelve a lo que había |
| 09 | Crea las dos reglas de firewall | Vuelve a lo que había |
| 10 | Arranca el servicio, espera a que esté sano, comprueba que escuche DICOM y que se registre en el Hub | Vuelve a lo que había |

El servicio arranca en la etapa 10, y no antes, a propósito: arrancarlo antes de
tener su configuración y sus carpetas solo produciría fallos y reinicios que
llenan el registro de errores que no son el problema real.

**Debe ver** al final:

- [ ] `Nodo '<NodeName>' instalado y en marcha.`
- [ ] Debajo, el AE title, el puerto DICOM, la dirección de salud y la del Hub
- [ ] `Queda por hacer desde la consola del Hub: asignar el PACS destino y las reglas de ruteo.`

También verá el aviso `El nodo responde 'Degraded'`. **Es lo esperado:** el nodo
todavía no tiene PACS asignado. Se resuelve en el Paso 10.

Todo lo que hace el instalador queda en `log\install-<fecha>.log`.

**Si falla:** el instalador dice en qué etapa y por qué. Si ya había copiado
archivos (etapa 05 o posterior), vuelve solo a lo que había antes. Busque el
mensaje en [Problemas durante la instalación](#problemas-durante-la-instalación).

### Paso 8. Comprobar que el nodo responde

```powershell
Invoke-RestMethod http://localhost:5120/health/ready
```

**Debe ver:**

| Revisión | Esperado ahora |
|---|---|
| `database` | `Healthy` |
| `storage` | `Healthy` |
| `pacs` | **`Degraded`**: todavía no hay PACS asignado. Es lo normal |

### Paso 9. Comprobar que el nodo aparece en el Hub

En la consola del Hub, busque el nodo por su nombre (`NodeName`).

**Debe ver:**

- [ ] El nodo **En línea**
- [ ] El AE title y el puerto DICOM acordados

**Si no aparece:** el servicio está en marcha y lo reintentará solo. Revise el
registro del día en `C:\ProgramData\EdgeGuard\Node\logs` antes de escalar.

### Paso 10. Asignar el PACS desde la consola del Hub

Con el responsable de la aplicación, en la consola del Hub:

1. Dé de alta el PACS destino, si todavía no existe.
2. Asígnelo al nodo.

**Debe ver:** en unos minutos, `pacs` en `Healthy` al repetir el Paso 8.

**Si la consola da error al asignar:** el problema está en el Hub, no en el nodo.
Vea en la guía del Hub *La consola falla al guardar o asignar (405 en PUT o
DELETE)*.

### Paso 11. Probar la conexión desde una modalidad

Pida a un técnico que envíe un **C-ECHO** desde una modalidad al nodo, con el AE
title y el puerto DICOM del nodo.

**Debe ver:** la modalidad informa que el nodo responde.

**Si no:** revise que la modalidad use el AE title, la IP y el puerto correctos,
y que el firewall deje pasar su dirección (Paso 13).

### Paso 12. Enviar un estudio de prueba y seguirlo

Use un **paciente de prueba**, nunca uno real.

1. Pida al técnico que envíe un estudio de prueba desde esa modalidad.
2. En la consola del Hub, sígalo: debe pasar de **Recibido** a **Enviando** y terminar en **Completado**.
3. Confirme que el estudio se ve en el PACS.

**Si se queda en *Enviando*:** el nodo recibe, pero el PACS no acepta. Casi
siempre es que el PACS no reconoce el AE title del nodo. Se resuelve en el PACS,
no en el nodo.

---

## La instalación terminó cuando…

- [ ] `/health/ready` responde, con `database` y `storage` en `Healthy` (Paso 8)
- [ ] El nodo aparece **En línea** en el Hub, con el AE title y el puerto acordados (Paso 9)
- [ ] El PACS está asignado y `pacs` está en `Healthy` (Paso 10)
- [ ] La modalidad recibe respuesta al C-ECHO (Paso 11)
- [ ] El estudio de prueba llegó a **Completado** y se ve en el PACS (Paso 12)

Y para el registro de cambio:

- [ ] El registro del instalador (`log\install-<fecha>.log`)
- [ ] La respuesta de `/health/ready`
- [ ] Una captura del nodo **En línea** en la consola del Hub
- [ ] Una captura del estudio de prueba en **Completado**, hecho con un paciente de prueba
- [ ] La versión instalada, de `C:\EdgeGuard\Node\installed.json`

---

## Después de instalar

### Paso 13. Acotar el firewall

Si el `.psd1` no dice otra cosa, el instalador deja los dos puertos abiertos a
cualquier origen. DICOM viaja sin cifrar y sin autenticación fuerte, y lleva
datos de pacientes.

En `node-install.psd1`:

```powershell
DicomRemoteAddress   = @('192.168.1.0/24')   # modalidades y PACS
NodeApiRemoteAddress = @('10.20.30.40')      # solo el Hub
```

Y aplíquelo sin reinstalar el programa:

```powershell
.\install.ps1 -Mode Repair
```

**Debe ver:**

```powershell
Get-NetFirewallRule -DisplayName 'EdgeGuard Node*' | Get-NetFirewallAddressFilter
```

con `RemoteAddress` igual a las direcciones que puso.

### Paso 14. Revisar la cuenta del servicio

El servicio queda registrado como `LocalSystem`. Si la política de su
institución exige una cuenta con menos privilegios:

1. Declare la cuenta en `ServiceAccount` dentro del `.psd1` y ejecute `.\install.ps1 -Mode Repair`. La etapa 08 da a esa cuenta permiso de escritura sobre las tres carpetas de datos.
2. Cambie la cuenta en `services.msc` → `EdgeGuard DICOM Node` → Propiedades → Iniciar sesión.

El servicio sigue registrado como `LocalSystem` hasta que haga el punto 2. La
contraseña de esa cuenta no pasa por el instalador, a propósito.

### Paso 15. Programar los respaldos

| Qué | Dónde | Cada cuánto |
|---|---|---|
| La base del nodo | `C:\ProgramData\EdgeGuard\Node\persistence\` | Diario |
| `node-install.psd1` | La carpeta del paquete | Cada vez que cambie. Se necesita para actualizar |

Los estudios de `C:\ProgramData\EdgeGuard\Node\data` **no se respaldan**: son
copias de paso y el original está en el PACS. El procedimiento está en el manual
*Nodo 2. Operación y soporte*, apartado «Los respaldos».

### Paso 16. Dejar los manuales en la sede

Deje en la sede los PDF de `manuales\`, e imprima la *Nodo 3. Tarjeta de
diagnóstico* para pegarla junto al servidor.

---

## Si algo falla durante la instalación

Cada ejecución deja su registro completo en `log\install-<fecha>.log`.

### Problemas durante la instalación

| Mensaje | Causa | Qué hacer |
|---|---|---|
| «la ejecución de scripts está deshabilitada en este sistema» | La política de PowerShell no deja ejecutar scripts | `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force` (Paso 4) |
| «no está firmado digitalmente» | Windows marcó los archivos como descargados de internet | `Unblock-File` (Paso 2) |
| `debe ejecutarse como Administrador` | La consola no está elevada | Paso 4 |
| `'HubBaseUrl' sigue con el valor de ejemplo` o `'NodeName' sigue con el valor de ejemplo` | No se cambiaron los datos del ejemplo | Ponga los datos reales (Paso 3) |
| `'HubBaseUrl' (…) no es una URL absoluta http/https` | La dirección del Hub está mal escrita | Escríbala completa, con `http://` o `https://` |
| `'DicomPort' y 'NodeApiPort' no pueden ser el mismo puerto` | Los dos puertos coinciden | Use puertos distintos |
| `'AeTitle' debe tener 16 caracteres o menos y no llevar espacios` | AE title demasiado largo o con espacios | Acórtelo o quite los espacios |
| `'DatabasePath' está dentro de 'StorageRootPath'` | La base quedaría dentro de la carpeta de estudios | Sepárelas (Paso 3) |
| `no puede estar dentro de 'InstallPath'` | Datos dentro de la carpeta del programa | Muévalos fuera (Paso 3) |
| `Clave desconocida en el archivo de configuración` | Una clave mal escrita | Corrija el nombre |
| `El puerto 11112 … ya lo escucha: <proceso>` | Otro programa tiene el puerto | Libérelo, o use otro puerto en el `.psd1` |
| `La unidad … tiene … GB libres y hacen falta al menos 3 GB` | Poco espacio | Libere espacio o cambie las carpetas |
| `El hash de '<archivo>' no coincide` | Un archivo de `data\` está dañado o incompleto | Vuelva a descomprimir el paquete original (Paso 2) |
| `El paquete no trae el runtime (falta hostfxr.dll)` | El paquete se armó mal | Pida un paquete nuevo al proveedor |
| `El nombre '<servidor>' no resuelve` | El DNS de la sede no conoce el nombre del Hub | Use la IP del Hub, o escale a redes |
| `La dirección respondió, pero no como un Hub EdgeGuard` | Hay un proxy o un portal de red en medio, o la dirección no es la del Hub | Revise `HubBaseUrl`; escale a redes |
| Aviso: `El certificado del Hub no valida` | El Hub usa un certificado que este servidor no reconoce, como uno autofirmado | El nodo no podrá conectar por HTTPS. Instale en el Hub un certificado de confianza, o use HTTP si la red entre sede y Hub es privada |
| Aviso: `El Hub es … y el paquete del nodo …: difieren en versión mayor` | Hub y nodo de generaciones distintas | No detiene la instalación. Confirme con el proveedor que sean compatibles |
| `'BootstrapToken' es demasiado corto` | El token de arranque está mal copiado | Déjelo vacío para que el nodo pida el suyo |
| `No se pudo verificar el Hub en '…'` | El Hub no contesta | Revise `HubBaseUrl` y la red. Si el Hub todavía no existe, vea el apartado siguiente |
| `El nodo no respondió en /health/ready` | El nodo no terminó de arrancar en 90 segundos | Revise `logs\node-bootstrap-*.log` dentro de `C:\EdgeGuard\Node` |
| `El nodo arrancó pero reporta 'Unhealthy'` | Falla el disco (`storage`), la base del nodo (`database`) o el PACS (`pacs`) | La salida dice cuál. Corríjalo y repita |
| `NO está escuchando DICOM en el puerto …` | El puerto se ocupó entre la etapa 01 y la 10 | Revise el registro del nodo del día |
| Aviso: `El nodo no reportó registro con el Hub en 60 s` | El nodo sigue intentándolo | No detiene la instalación. Confírmelo en el Paso 9 |

### Instalar sin Hub disponible

Si el Hub todavía no existe o el enlace con la sede no está tendido:

```powershell
.\install.ps1 -SkipHubCheck
```

La etapa 04 anota el fallo como aviso y sigue, y la etapa 10 no espera el
registro. El nodo lo intentará solo cuando el Hub esté disponible. Cuando lo
esté, haga los Pasos 9 a 12.

**Por defecto no se salta**, porque el caso más común no es un Hub que falta: es
una dirección mal escrita.

---

## Más adelante: actualizar, reparar, revertir y desinstalar

Esta parte no se usa durante la instalación. Se usa después, con el mismo
instalador y la misma consola elevada.

### Cómo decide el instalador qué hacer

Por defecto (`-Mode Auto`):

| Lo que encuentra | Qué hace |
|---|---|
| `installed.json` en `C:\EdgeGuard\Node` | `Update` |
| El servicio existe pero no hay `installed.json` | `Update`, con un aviso |
| Ninguno de los dos | `Install` |

| Modo | Qué hace | Etapas |
|---|---|---|
| `Install` | Instalación nueva | Todas |
| `Update` | Reemplaza el programa y vuelve a aplicar la configuración | Todas |
| `Repair` | Vuelve a aplicar la configuración sin tocar el programa | Todas menos la 05 |

`Repair` nunca se elige solo: se pide con `-Mode Repair`.

### Actualizar a una versión nueva

1. Compruebe y descomprima el paquete nuevo en una carpeta nueva, como en los Pasos 1 y 2.
2. Copie a esa carpeta su `node-install.psd1`.
3. Abra PowerShell como administrador en esa carpeta (Paso 4).
4. Ensaye: `.\install.ps1 -DryRun`. **Debe ver** `Auto → Update`.
5. Actualice, de preferencia fuera del horario de estudios: `.\install.ps1`.
6. Repita los Pasos 8 y 9.

**Qué se conserva:** la base, los estudios y los registros, que están fuera de
`C:\EdgeGuard\Node`. **Qué se reemplaza:** el programa y
`appsettings.Production.json`, que se vuelve a generar desde el `.psd1`.

> **No edite `appsettings.Production.json` a mano.** Cada actualización lo
> reescribe. Lo que se edita es el `.psd1`.

> **A la 1.6.0: actualice primero el Hub.** Un nodo 1.6.0 reporta al Hub el
> resultado del envío a cada PACS destino, y un Hub anterior no lo registra.
> Confirme con quien administra el Hub que ya está en la 1.6.0 antes de
> actualizar los nodos.

> **Si la etapa 05 avisa de «escrituras recientes sin consolidar»**, el nodo
> tenía trabajo en curso. No se pierde nada —la cola vive en la base y sobrevive
> al reinicio—, pero es mejor actualizar fuera del horario de estudios.

### Lo que una actualización no cambia

En un nodo **ya registrado**, la dirección del Hub, el AE title, los puertos y la
carpeta de estudios **los manda la base del nodo**, no el archivo de
configuración. Cambiarlos en el `.psd1` y reinstalar no tiene efecto.

Es a propósito: así sobreviven al reinicio los cambios hechos desde la consola
del Hub. La etapa 07 lo avisa cuando encuentra una base previa.

- **Para cambiarlos:** desde la consola del Hub.
- **Para pasar el nodo a otro Hub:** detenga el servicio y elimine la base del nodo. Se pierde el historial de qué estudios se entregaron; los estudios no.

### Si la instalación o la actualización falla: reversión automática

Si algo falla **después** de la etapa 05, el instalador restaura la instalación
anterior desde su respaldo y vuelve a arrancar el servicio. El respaldo queda en
`C:\EdgeGuard\Node.backup-<fecha>` y no se borra.

Antes de la etapa 05 no hay nada que revertir: no se tocó nada.

### Volver a la versión anterior a mano

La etapa 05 deja un respaldo completo en `C:\EdgeGuard\Node.backup-<fecha>`:

```powershell
Stop-Service -Name EdgeGuardNode
Remove-Item C:\EdgeGuard\Node -Recurse -Force
Copy-Item C:\EdgeGuard\Node.backup-<fecha> C:\EdgeGuard\Node -Recurse
Start-Service -Name EdgeGuardNode
```

### Desinstalar

Primero vea qué se borraría, sin borrar nada; después desinstale:

```powershell
.\bin\Uninstall-Node.ps1 -DryRun
.\bin\Uninstall-Node.ps1
```

Quita el servicio, las reglas de firewall y el programa. **Conserva** la base,
los estudios y los registros. Conservarlos es a propósito: casi siempre se
desinstala para reinstalar o para cambiar de servidor, no para retirar el nodo.

Para retirar el nodo del todo, borrando también la base, los estudios y los
registros:

```powershell
.\bin\Uninstall-Node.ps1 -PurgeData
```

Pide **escribir el nombre del servicio** para confirmar: una confirmación de una
letra se contesta por reflejo. `-Force` se salta esa confirmación; úselo solo en
procedimientos automatizados.

Si el servicio no se llama `EdgeGuardNode`, indíquelo con `-ServiceName`.

---

## Referencia

### Qué trae el paquete

El archivo `edgeguard-node-<versión>-instalador.zip` contiene:

```
install.ps1                    El instalador
node-install.example.psd1      El ejemplo de configuración. Se copia como node-install.psd1
README.md                      Referencia técnica del instalador
version.json                   Qué versión y qué código se entregan
bin\                           Las etapas del instalador, el módulo común y el desinstalador
data\
  edgeguard-node-<versión>.zip La aplicación, con todo lo que necesita para correr
  checksums.sha256             Las huellas de lo anterior
manuales\                      Esta guía, el manual de operación y la tarjeta
log\                           Aquí escribe el instalador su registro
```

**Dos archivos con nombre parecido, y no son lo mismo.** No confundirlos ahorra
media hora de diagnóstico:

| Archivo | Qué es | Qué se hace con él |
|---|---|---|
| `edgeguard-node-<versión>-instalador.zip` | **El instalador** | Se descomprime en el servidor (Paso 2) |
| `edgeguard-node-<versión>.zip` | **La aplicación.** Viene dentro del anterior, en `data\` | Nada: la despliega el instalador |

**Las huellas se comprueban solas.** El instalador compara el paquete de `data\`
con `checksums.sha256` antes de tocar nada, también en el ensayo. Si quiere
comprobarlo usted:

```powershell
Get-FileHash C:\Instaladores\EdgeGuard\node\data\edgeguard-node-*.zip -Algorithm SHA256
Get-Content C:\Instaladores\EdgeGuard\node\data\checksums.sha256
```

Los dos códigos deben coincidir. Si no coinciden, no instale: un archivo a medio
copiar produce una instalación que parece correcta y falla al arrancar, con un
error que no señala la causa.

### Parámetros de install.ps1

| Parámetro | Para qué |
|---|---|
| `-DryRun` | Ensayo: recorre todo sin escribir nada |
| `-NonInteractive` | No pregunta nada. Si falta algo, se detiene y lo lista todo |
| `-Mode` | `Auto` (por defecto), `Install`, `Update` o `Repair` |
| `-ConfigFile` | Otro `.psd1` distinto del que está junto al instalador |
| `-PackagePath` | Un paquete concreto de `data\` |
| `-SkipHubCheck` | Seguir aunque el Hub no responda |
| `-InstallPath`, `-ServiceName`, `-AeTitle`, `-DicomPort`, `-NodeApiPort`, `-HubBaseUrl`, `-NodeName`, `-IpAddress` | Cambian un valor; ganan sobre el archivo |

Para instalar varias sedes sin preguntas, con un `.psd1` por sede:

```powershell
.\install.ps1 -NonInteractive -ConfigFile .\sedes\norte.psd1
```

**Al terminar devuelve:** `0` si todo salió bien, `1` si se detuvo por un error
(el registro dice en qué etapa y por qué), `2` si usted canceló en la
confirmación.

### De dónde sale cada valor

`parámetro de la línea de comandos` gana sobre `node-install.psd1`, que gana sobre
el `valor por defecto`.

El resumen del instalador dice de dónde salió cada valor. Saberlo es la mitad del
trabajo cuando una instalación no queda como se esperaba.

### Dónde manda cada clave

Lo menos evidente del nodo, y la causa de casi todas las confusiones al
actualizar.

| Capa | Claves | Quién manda |
|---|---|---|
| **A** | `ConnectionStrings`, `Diagnostics:*`, `HubConnection:Enabled` | El archivo de configuración, siempre |
| **B** | El resto de `HubConnection`, incluida la dirección del Hub | El archivo en el primer arranque; después, la base del nodo |
| **C** | AE title, puerto DICOM, puerto de la API y carpeta de estudios | El archivo mientras el nodo no esté registrado; después, la base del nodo |

En las capas B y C, «después» quiere decir «desde que el nodo tiene credencial
del Hub». Vea [Lo que una actualización no cambia](#lo-que-una-actualización-no-cambia).

### Los dos puertos

| Puerto | Por defecto | Quién lo usa | Regla de firewall |
|---|---|---|---|
| DICOM | 11112 | Las modalidades, para enviar estudios | `EdgeGuard Node - DICOM SCP` |
| API | 5120 | El Hub, para enviar la configuración. También responde `/health/ready` | `EdgeGuard Node - API` |

Las dos reglas se vuelven a crear en cada ejecución del instalador. Si se cambia
un puerto y se deja la regla vieja, el puerto nuevo queda cerrado y el viejo
abierto sin nada detrás: los dos errores a la vez.

### El token de arranque

Para registrarse, el nodo necesita un permiso de un solo uso del Hub: el *token
de arranque*.

- **Con `BootstrapToken` vacío** (lo normal): el nodo lo pide solo al Hub al arrancar (`POST /api/edge/token`). Ese token vale 5 minutos y se usa una vez.
- **Con `BootstrapToken` relleno:** el nodo usa el que usted le dé. Lo emite un administrador desde el Hub (`POST /api/nodes/bootstrap-tokens`).

Si usa un token emitido a mano, quien ejecuta el instalador lo ve en claro en
`node-install.psd1`. Como se usa una sola vez, el riesgo es acotado; si aun así
no es aceptable, déjelo vacío.

El instalador solo revisa que el token tenga el formato correcto. No lo prueba
contra el Hub, porque probarlo lo gastaría.

### Comprobaciones rápidas

```powershell
Get-Service -Name EdgeGuardNode                                   # ¿corre?
Invoke-RestMethod http://localhost:5120/health/ready              # ¿está sano?
Get-NetTCPConnection -LocalPort 11112 -State Listen               # ¿recibe DICOM?
Get-Content C:\EdgeGuard\Node\installed.json | ConvertFrom-Json   # ¿qué versión?
Get-NetFirewallRule -DisplayName 'EdgeGuard Node*'                # ¿puertos abiertos?
```

---

## Control del documento

| Campo | Valor |
|---|---|
| Procedimiento | Instalación de un nodo EdgeGuard en el servidor de una sede |
| Aplica a | `install.ps1` del paquete del nodo |
| Requiere | Un Hub instalado y accesible; consola elevada en el servidor de la sede |
| Documentos del mismo paquete | *Nodo 2. Operación y soporte* y *Nodo 3. Tarjeta de diagnóstico* |
| Revisión | 2.0 — 2026-12-16 |
