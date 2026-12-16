#Requires -Version 5.1
<#
.SYNOPSIS
    Genera los manuales del cliente en PDF a partir del Markdown del repositorio.

.DESCRIPTION
    Markdown → HTML de impresión → PDF. El Markdown es la fuente única; los PDF
    de `setup\manuales\` son producto generado y se pueden borrar y rehacer.

    Sin dependencias externas: la conversión a HTML la hace
    `Convert-Markdown.ps1` y la impresión el motor de Edge, que ya está en
    cualquier Windows actual. Lo único que hace falta es Node (para hablar el
    protocolo DevTools) y el propio Edge.

.PARAMETER Only
    Genera un solo manual, por su identificador. Sin este parámetro se generan
    todos los del manifiesto.

.PARAMETER KeepHtml
    Conserva el HTML intermedio junto al PDF. Útil para revisar el maquetado en
    el navegador sin volver a imprimir.

.EXAMPLE
    .\Build-Manuales.ps1
    Regenera el paquete completo.

.EXAMPLE
    .\Build-Manuales.ps1 -Only instalacion -KeepHtml
#>
[CmdletBinding()]
param(
    [string]$Only,
    [switch]$KeepHtml
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$BuildPath   = $PSScriptRoot
$ManualesPath = Split-Path -Parent $BuildPath
$SetupPath   = Split-Path -Parent $ManualesPath
$RepoPath    = Split-Path -Parent $SetupPath
$DocsPath    = Join-Path $RepoPath 'docs\07-operations'

# Los manuales del nodo se entregan junto a SU instalador, no junto al del Hub:
# son dos paquetes distintos que van a manos distintas.
$ManualesNodoPath = Join-Path $SetupPath 'node\manuales'

. (Join-Path $BuildPath 'Convert-Markdown.ps1')

# ─────────────────────────────────────────────────────────────────────────────
# Manifiesto
#
# Un renglón por manual entregable. La versión y la fecha se escriben aquí y
# aparecen en la portada: son lo que el cliente cita cuando reporta algo.
# ─────────────────────────────────────────────────────────────────────────────
$Manuales = @(
    @{
        Id        = 'instalacion'
        Source    = Join-Path $DocsPath 'runbook-instalacion-hub.md'
        # El número al frente del nombre es el orden de lectura: el cliente
        # abre la carpeta y ve por dónde empezar sin leer nada más.
        Output    = '1-Instalacion.pdf'
        Title     = 'Hub EdgeGuard · 1. Instalación'
        Subtitle  = 'Instalación del Hub EdgeGuard sobre Windows Server e IIS, paso a paso y en el orden en que se ejecuta: antes de empezar, instalación, verificación y después de instalar. Al final, problemas, actualización y referencia.'
        # El pie es lo único que se repite en cada hoja. Chromium no sabe
        # excluir la portada del encabezado y el pie, así que se usa uno solo y
        # se carga en él la orientación: qué manual es y en qué página va.
        Footer    = 'EdgeGuard Platform &middot; Hub &middot; 1. Instalación'
        Version   = '2.0'
        IssueDate = '16 de diciembre de 2026'
        # El índice escrito a mano en el Markdown se retira: el PDF arma el suyo
        # con los encabezados reales, y así no puede quedarse desfasado.
        SkipSections = @('Índice')
        CoverNote = 'Empiece aquí. El orden de instalación de la plataforma es: primero la base de datos PostgreSQL, que entrega el DBA; después el Hub, con esta guía; y al final los nodos de cada sede, con su propia guía. Siga los pasos en orden. Para la operación diaria, los respaldos y el diagnóstico, consulte <strong>2. Operación y soporte</strong>, que se entrega en este mismo paquete.'
    }

    @{
        Id     = 'operacion'
        # Un manual, varias fuentes: se escriben por capítulos y se arman en el
        # orden de esta lista.
        Source = @(
            Join-Path $DocsPath 'manual-operacion\01-operacion-y-monitoreo.md'
            Join-Path $DocsPath 'manual-operacion\02-respaldo-y-recuperacion.md'
            Join-Path $DocsPath 'manual-operacion\03-diagnostico-y-soporte.md'
            Join-Path $DocsPath 'manual-operacion\04-diccionario.md'
            Join-Path $DocsPath 'manual-operacion\05-apendices.md'
        )
        Output    = '2-Operacion-y-soporte.pdf'
        Title     = 'Hub EdgeGuard · 2. Operación y soporte'
        Subtitle  = 'Revisión diaria, mantenimiento y respaldos, diagnóstico por síntoma y referencia del Hub EdgeGuard. El manual de consulta permanente.'
        Footer    = 'EdgeGuard Platform &middot; Hub &middot; 2. Operación y soporte'
        Version   = '1.1'
        IssueDate = '16 de diciembre de 2026'
        SkipSections = @()
        CoverNote = 'Este es el manual que se consulta una vez instalado el Hub. Va en el orden en que se usa: revisión diaria, mantenimiento y respaldos, problemas y referencia. Los problemas están ordenados por síntoma: busque lo que le reportaron, no lo que cree que falló. Para instalar, actualizar o desinstalar el Hub, consulte <strong>1. Instalación</strong>.'
    }

    @{
        Id       = 'tarjeta'
        Source   = @( Join-Path $DocsPath 'manual-operacion\tarjeta.md' )
        Output   = '3-Tarjeta-de-diagnostico.pdf'
        Title    = 'Hub · 3. Tarjeta de diagnóstico y escalamiento'
        Subtitle = ''
        Footer   = 'EdgeGuard Platform &middot; Hub &middot; extracto de <em>2. Operación y soporte</em>'
        Version  = '1.1'
        IssueDate = '16 de diciembre de 2026'
        SkipSections = @()
        CoverNote = ''
        # Dos hojas para imprimir y pegar junto al servidor: plantilla propia,
        # sin portada ni índice, y márgenes estrechos.
        Template = 'plantilla-tarjeta.html'
        Margen   = '0.55'
    }

    # ── Nodo ─────────────────────────────────────────────────────────────────
    # Van a setup\node\manuales\ porque acompañan al instalador del nodo, que es
    # otro paquete y otro destinatario: en el Hub opera un administrador de
    # sistemas; en la sede, quien esté a cargo del equipo de imagen.
    #
    @{
        Id        = 'instalacion-nodo'
        Source    = Join-Path $DocsPath 'runbook-instalacion-nodo.md'
        Output    = 'Nodo-1-Instalacion.pdf'
        OutputDir = $ManualesNodoPath
        Title     = 'Nodo EdgeGuard · 1. Instalación'
        Subtitle  = 'Instalación de un nodo EdgeGuard como servicio de Windows en el servidor de una sede, paso a paso y en el orden en que se ejecuta: antes de empezar, instalación, verificación y después de instalar. Al final, problemas, actualización y referencia.'
        Footer    = 'EdgeGuard Platform &middot; Nodo &middot; 1. Instalación'
        Version   = '2.0'
        IssueDate = '16 de diciembre de 2026'
        # El índice escrito a mano en el Markdown se retira: el PDF arma el suyo
        # con los encabezados reales, y así no puede quedarse desfasado.
        SkipSections = @('Índice')
        CoverNote = 'Empiece aquí. El nodo se instala al final: primero la base de datos del Hub, después el Hub, y solo entonces los nodos. Necesita un Hub ya instalado y accesible desde la sede. Esta guía la ejecuta personal técnico con consola elevada en el servidor de la sede. Para la revisión diaria y el diagnóstico, consulte <strong>Nodo 2. Operación y soporte</strong>, que se entrega en este mismo paquete.'
    }

    @{
        Id     = 'operacion-nodo'
        Source = @(
            Join-Path $DocsPath 'manual-nodo\01-operacion-y-revision-diaria.md'
            Join-Path $DocsPath 'manual-nodo\02-diagnostico-y-soporte.md'
            Join-Path $DocsPath 'manual-nodo\03-diccionario-y-apendices.md'
        )
        Output    = 'Nodo-2-Operacion-y-soporte.pdf'
        OutputDir = $ManualesNodoPath
        Title     = 'Nodo EdgeGuard · 2. Operación y soporte'
        Subtitle  = 'Revisión diaria, mantenimiento y respaldos, diagnóstico por síntoma, escalamiento y referencia del nodo EdgeGuard instalado en la sede. El manual de consulta permanente.'
        Footer    = 'EdgeGuard Platform &middot; Nodo &middot; 2. Operación y soporte'
        Version   = '1.1'
        IssueDate = '16 de diciembre de 2026'
        SkipSections = @()
        CoverNote = 'Este manual es para quien está a cargo del equipo de imagen en la sede. No hace falta saber de sistemas: cada apartado empieza por lo que se ve y termina en qué hacer o a quién llamar. Está ordenado por síntoma — busque lo que le reportaron, no lo que cree que falló.'
    }

    @{
        Id       = 'tarjeta-nodo'
        Source   = @( Join-Path $DocsPath 'manual-nodo\tarjeta.md' )
        Output   = 'Nodo-3-Tarjeta-de-diagnostico.pdf'
        OutputDir = $ManualesNodoPath
        Title    = 'Nodo · 3. Tarjeta de diagnóstico y escalamiento'
        Subtitle = ''
        Footer   = 'EdgeGuard Platform &middot; Nodo &middot; extracto de <em>Nodo 2. Operación y soporte</em>'
        Version  = '1.1'
        IssueDate = '16 de diciembre de 2026'
        SkipSections = @()
        CoverNote = ''
        Template = 'plantilla-tarjeta.html'
        Margen   = '0.55'
    }
)

# ─────────────────────────────────────────────────────────────────────────────

function Assert-Herramientas {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) {
        throw "No se encontró Node.js. Es lo único que hace falta instalar para generar los PDF (https://nodejs.org, versión 22 o superior)."
    }

    $version = (& node --version).TrimStart('v')
    $mayor = [int]($version -split '\.')[0]
    if ($mayor -lt 22) {
        throw "Node $version es demasiado antiguo. El impresor usa el WebSocket incorporado, que existe a partir de Node 22."
    }

    $rutas = @(
        'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
        'C:\Program Files\Microsoft\Edge\Application\msedge.exe'
        'C:\Program Files\Google\Chrome\Application\chrome.exe'
        'C:\Program Files (x86)\Google\Chrome\Application\chrome.exe'
    )
    if (-not ($rutas | Where-Object { Test-Path -LiteralPath $_ })) {
        throw "No se encontró Microsoft Edge ni Google Chrome. El PDF se imprime con su motor."
    }
}

function New-Manual {
    param([hashtable]$Manual)

    $htmlPath = Join-Path $BuildPath ("{0}.html" -f $Manual.Id)

    # OutputDir es opcional: sin él, el manual va junto a los del Hub.
    $destino = if ($Manual.ContainsKey('OutputDir')) { $Manual.OutputDir } else { $ManualesPath }
    if (-not (Test-Path -LiteralPath $destino)) {
        New-Item -ItemType Directory -Path $destino -Force | Out-Null
    }
    $pdfPath = Join-Path $destino $Manual.Output

    $plantilla = if ($Manual.ContainsKey('Template')) { $Manual.Template } else { 'plantilla.html' }

    Write-Host "  → HTML" -ForegroundColor DarkGray
    $resultado = ConvertTo-ManualHtml `
        -MarkdownPath $Manual.Source `
        -TemplatePath (Join-Path $BuildPath $plantilla) `
        -OutputPath   $htmlPath `
        -Title        $Manual.Title `
        -Subtitle     $Manual.Subtitle `
        -Version      $Manual.Version `
        -IssueDate    $Manual.IssueDate `
        -CoverNote    $Manual.CoverNote `
        -SkipSections $Manual.SkipSections

    Write-Host "    $($resultado.Sections) apartados, $($resultado.Headings) encabezados" -ForegroundColor DarkGray

    Write-Host "  → PDF" -ForegroundColor DarkGray
    $argumentos = @(
        (Join-Path $BuildPath 'print-pdf.mjs')
        "--html=$htmlPath"
        "--pdf=$pdfPath"
        "--footer=$($Manual.Footer)"
    )
    if ($Manual.ContainsKey('Margen')) { $argumentos += "--margen=$($Manual.Margen)" }

    $salida = & node @argumentos

    if ($LASTEXITCODE -ne 0) {
        throw "Falló la impresión de '$($Manual.Id)': $salida"
    }

    if (-not $KeepHtml) { Remove-Item -LiteralPath $htmlPath -Force }

    $tamano = [math]::Round((Get-Item -LiteralPath $pdfPath).Length / 1KB)
    Write-Host "  $($Manual.Output) — $tamano KB" -ForegroundColor Green
}

# ─────────────────────────────────────────────────────────────────────────────

Assert-Herramientas

$seleccion = if ($Only) {
    $encontrado = @($Manuales | Where-Object { $_.Id -eq $Only })
    if ($encontrado.Count -eq 0) {
        throw "No hay ningún manual con el identificador '$Only'. Disponibles: $(($Manuales | ForEach-Object { $_.Id }) -join ', ')"
    }
    $encontrado
} else { $Manuales }

foreach ($manual in $seleccion) {
    Write-Host ""
    Write-Host $manual.Title -ForegroundColor Cyan
    New-Manual -Manual $manual
}

Write-Host ""
# Los destinos reales, no uno supuesto: desde que hay manuales del nodo son dos
# carpetas, y anunciar solo la del Hub mandaba a buscar donde no estaban.
$destinos = @($seleccion | ForEach-Object {
    if ($_.ContainsKey('OutputDir')) { $_.OutputDir } else { $ManualesPath }
} | Sort-Object -Unique)

foreach ($destino in $destinos) {
    Write-Host "Manuales en $destino" -ForegroundColor Green
}
