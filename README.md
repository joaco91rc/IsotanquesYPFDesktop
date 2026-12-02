# Liquidación de Fletes · G&T Logística S.A.

App de escritorio que reemplaza `CUADRO_TARIFARIO_YPF.xlsx` y `CARTAS_DE_PORTE_CHOFERES_*.xlsx`.
WPF + Blazor Hybrid (BlazorWebView) + MudBlazor 8 + EF Core SQLite, .NET 10. Un solo puesto, un usuario.

Desarrollado por Royal Tech.

## Requisitos

| Qué | Versión |
|---|---|
| Visual Studio | **2026** (v18) con la carga ".NET desktop development". VS 2022 no compila .NET 10 (ver *Plan B* abajo). |
| SDK | .NET 10 (viene con VS 2026). Target: `net10.0-windows10.0.19041.0`, corre desde Windows 10 1809 |
| WebView2 Runtime | Ya viene en Windows 10/11 actualizados. Si falta: instalar el *Evergreen Runtime* de Microsoft. |

## Primer arranque

1. Abrir `GyT.Fletes.sln` en Visual Studio 2026.
2. Esperar la restauración de paquetes NuGet (o clic derecho en la solución › *Restaurar paquetes NuGet*).
3. F5.
4. Ingresar con **usuario `ricardo` / contraseña `fran1909`** (el usuario no distingue mayúsculas: `Ricardo` también entra).
   Conviene que Ricardo la cambie desde *Configuración › Cambiar contraseña*.

La app funciona 100 % sin internet: la base es un archivo local (SQLite). Lo único que usa internet, si hay,
es la tipografía de Google Fonts; sin conexión se ve con Segoe UI y anda igual.

La primera vez la app copia la base inicial (`Seed\TarifarioViajes.db`) a:

```
%LOCALAPPDATA%\GyTFletes\TarifarioViajes.db
%LOCALAPPDATA%\GyTFletes\configuracion.json
```

Esa base ya trae: 19 lugares, 28 semis (10 arañas YPF), las 5 vigencias del cuadro tarifario (Abr 2025 a Sep 2026)
con las listas YPF y GYT, los conceptos (Interno, estadías, tramos por km) y el usuario.

> Para empezar de cero: cerrar la app y borrar `%LOCALAPPDATA%\GyTFletes\TarifarioViajes.db`. Se vuelve a copiar la inicial.

## Generar el instalador

Una sola vez en tu PC: instalar **Inno Setup 6** (https://jrsoftware.org/isdl.php). Opcional: bajar el instalador
"Evergreen Bootstrapper" de WebView2 (MicrosoftEdgeWebview2Setup.exe, desde el sitio de Microsoft) y guardarlo en `installer\`:
así el instalador lo instala solo si a la PC le falta.

Cada versión, desde la carpeta de la solución en PowerShell:

```
.\publicar.ps1 -Version 1.0.0
```

Genera `dist\GyTFletes_Setup_1.0.0.exe`. Ese único archivo es lo que se lleva a la PC del cliente.
También se puede publicar desde Visual Studio (clic derecho en el proyecto › Publicar › perfil *Instalable*) y después
abrir `installer\GyTFletes.iss` en Inno Setup y tocar *Compile*.

El instalador:
- Instala en `C:\Program Files\GyT Fletes` (self-contained: no hace falta instalar .NET).
- Crea acceso directo en el menú Inicio y, si se tilda, en el escritorio.
- Si la app está abierta, pide cerrarla antes de seguir.
- Para **actualizar**: generar una versión nueva (`-Version 1.0.1`) e instalarla encima. Los datos no se tocan.
- **Desinstalar no borra los datos** (`%LOCALAPPDATA%\GyTFletes` y los backups), a propósito.

La app abre una sola vez por PC: si ya está abierta, avisa en lugar de abrir otra (la base es de un solo puesto).

## Backup

Automático al cerrar la app, al generar y al anular una liquidación. Se guarda en
`OneDrive\Backups GyT Fletes` si la PC tiene OneDrive (si no, en `Documentos`). Conserva los últimos 30.
Se cambia en *Configuración*. Para restaurar: cerrar la app y copiar el backup elegido sobre
`%LOCALAPPDATA%\GyTFletes\TarifarioViajes.db` (renombrándolo).

## Cómo se usa (flujo mensual)

1. **Tarifa nueva** (cuando llega el mail): *Tarifas › Importar Excel del mail*. Elegir lista (YPF o GYT) y fecha desde.
   Se compara contra la vigencia anterior y se marcan las rutas que variaron más de 1 punto distinto a la mediana.
   Si es un aumento parejo, *Nueva vigencia (+%)* copia la anterior con el porcentaje.
2. **Viajes**: *Importar viajes*. Sirve el template de la app (*Descargar template*, trae desplegables de semis y lugares)
   o el Excel de siempre, hoja "Fletes". Si el archivo tiene contraseña de apertura, sacarla antes.
3. **Revisar** en *Pendientes* los avisos (fechas raras, rutas por km, datos incompletos). Clic en un viaje para editarlo.
4. **Generar liquidación**: liquida todo lo pendiente. Al confirmar, pide dónde guardar el Excel para YPF (hojas Resumen y Detalle).
5. En *Liquidaciones*: *Marcar como enviada* cuando se mande a YPF. Hasta ese momento se puede anular (los viajes vuelven a pendientes).

### Formato del Excel de tarifas

| Origen | Destino | Precio |
|---|---|---|
| CILE | EXOLGAN | 650000 |
| Interno | | 12052412,97 |
| Estadia 14 Hs | | 190973,44 |
| Estadia CILE | | 381946,88 |
| Estadia Devolucion | | 381946,88 |
| Viaje Eventual 0-50 | | 300000 |
| Viaje Eventual 301-350 | | 1200000 |

Los conceptos usan las mismas etiquetas del cuadro tarifario y van con el destino vacío.
El tramo de km más alto queda sin tope.

## Reglas de cálculo

Todas están en `Services/CalculoViajeService.cs`:

- **Normal / Eventual**: el semi es araña YPF → Normal → lista YPF. Si no → Eventual → lista GYT.
- **Vigencia**: la última cuya fecha desde sea menor o igual a la fecha de carga (retiro) o de devolución.
- **Flete**: precio de la ruta. Si la ruta no existe, se cobra el tramo por km (hay que cargar los km). Sin ruta y sin km → bloquea la liquidación.
- **Estadía**: cada carta de porte tiene la suya. Días = fecha de carga / devolución − fecha de pedido.
  - *Retiro* (Exologística → CILE/DAPSA): desde el pedido hasta que entra a YPF (lleno en la playa de G&T). Solo semis de G&T, × Estadía CILE.
  - *Devolución*: desde que sale vacío de YPF hasta la fecha de devolución. Solo semis de G&T, × Estadía devolución.
  - Las arañas de YPF no cobran estadía por días (son de uso exclusivo para YPF y no le quitan cupo a G&T).
- **Estadía 14 hs**: el isotanque sale vacío de YPF o DAPSA a las 14:01 o después. Se suma a la carta de retiro, cualquier semi. Nunca en la de devolución.
- **En curso**: la carta de retiro no se liquida hasta que el isotanque sale vacío de YPF (ahí se conocen la estadía y la de 14 hs). Mientras tanto se muestra aparte en "Cuánto llevamos", con su importe estimado.
- **Interno**: una vez por liquidación (se puede destildar), con el valor de la vigencia actual.
- Importes en centavos (`long`) en toda la app; solo se formatean al mostrar o exportar.

## Isotanques

Pantalla *Isotanques*. Ciclo: A retirar → lleno en playa → en planta (CILE o DAPSA) → vacío en playa → devolución solicitada →
devolución programada → devuelto. Cada fila muestra el botón del paso que sigue; "Deshacer el último paso" corrige un clic de más.

- *Cargar pedido semanal*: se copia la tabla del mail de YPF completa (con encabezados) y se pega. Se usan solo Fecha pedido, Código, Producto, Isotanque e Interno; el resto de las columnas se ignora. Cada fila tiene su fecha de pedido (arranca la estadía). Los productos nuevos se dan de alta solos como aditivos; después se marca en *Aditivos* si son carga peligrosa o requieren calentamiento. El Interno queda como CILE Nº del viaje.
- *Carta de porte de retiro* y *de devolución*: se generan con el número de remito, el lugar y la fecha (es lo que se imprime). Tractor, semi y chofer los completa tráfico a mano.
- *Llegó lleno (volvió la carta)* y *Devuelto (volvió la carta)*: el administrativo copia tractor, semi y chofer de la carta que volvió y ahí se crea el viaje en Pendientes. El de retiro toma como fecha de carga la entrada a YPF y queda en curso hasta que sale vacío; el de devolución ya está listo para liquidar.
- **Esperó vacío en araña de YPF** (devolución): arranca destildado y se marca solo si el isotanque salió de YPF en una araña
  de YPF y se devuelve en un semi de G&T (lo pasaron a otro semi solo para el viaje). Se puede corregir a mano. Si nunca se
  marcó, el cálculo usa la misma regla.
- **Devuelto (volvió la carta)**: el semi viene cargado con el que tiene asignado el isotanque (el del retiro); se cambia si
  lo devolvieron en otro.
- **Pedido de devolución anticipado**: se puede pedir antes de que salga vacío (solo no antes de que entre a YPF). La estadía
  de la devolución va de la salida vacío a la devolución real.
- **Historial** (menú de cada isotanque): cada vez que pasó por G&T, con todos los pasos en una línea de tiempo: pedido,
  retiro (carta, tractor, semi y chofer), llegada a la playa, entrada y salida de YPF (con días en YPF), devolución pedida,
  programada y hecha (lugar, equipo, lavadero, días vacío).
- Las plantas de descarga se marcan en *Lugares* (vienen CILE y DAPSA).
- *Control de playa*: para la recorrida de la mañana. Lista los llenos que deberían estar en la playa, los que están en planta y los vacíos esperando devolución. Se destildan los llenos que ya no están (entraron a planta) y se tildan los que volvieron vacíos con su hora de salida; se registra todo junto con una fecha. Con "Imprimir planilla de recorrida" se saca la misma lista en papel, con casilleros y lugar para la hora, para bajar a la playa.
- *Imprimir carta de porte*: al generar la carta de retiro o de devolución se abre la pantalla de impresión (también desde el menú de cada isotanque).
  Imprime sobre el remito preimpreso de la imprenta (número y CAI ya vienen impresos): fecha, destinatario, lugar de carga, isotanque y aditivo,
  transportista, lugar de entrega y tipo de viaje. Tractor, semi, chofer, fecha y hora quedan en blanco para tráfico. Sale una hoja por copia
  (4 por defecto, se cambia en Configuración). La primera vez se calibra con "Prueba (1 hoja)" en papel común: primero *Toda la hoja*
  (lo que corre la impresora, tomando la fecha de referencia) y después cada sección por separado si quedó corrida:
  *Fecha*, *Datos* (Señor/es y lugar de carga), *Cuerpo* (isotanque) y *Pie* (transportista). Pasos de 0,5, 1 o 2 mm.
- *Cartas del pedido* y *Cartas de devolución* (en Isotanques): generan e imprimen de una vez todas las cartas de un pedido semanal, o de las devoluciones que YPF confirmó con el mismo lugar y fecha. Los números son consecutivos desde el primer remito en blanco y se imprimen en ese orden (N copias por carta).
- *Cartas de porte* (menú): todas las cartas emitidas con su estado, cuándo se imprimieron y cuántas veces; filtros por tipo y "sin imprimir", y reimpresión de las seleccionadas.
- El talonario (CAI, vencimiento y rango de números) se carga en *Configuración*. La app sugiere el próximo número y avisa si el CAI vence en 15 días o menos,
  si ya venció (bloquea la impresión) o si el número está fuera de rango. El bloque *Señor/es* sale del lugar donde se entrega
  el isotanque (*Maestros › Destinos*): la planta en el retiro y el lugar de devolución en la devolución (por ejemplo CARMOCAL VARELA → Carmocal S.A.).
  Los lugares sin datos propios usan el destino "Por defecto" (YPF S.A.). El domicilio de cada lugar, en *Lugares*.
  El cuerpo va como en el remito hecho a mano: "Isotanque:", CILE Nº, "Producto:", carga peligrosa y un aviso para el chofer
  en la carta de retiro según el aditivo: si no calienta, "descarga en el día, pasar primero por la balanza"; si calienta, que lo deje
  calentando. Los dos textos se cambian en *Configuración*.

### Viajes extraordinarios y cargas de puerto con carta de porte

Para viajes fuera del pedido semanal (un isotanque con pérdida que va al lavadero y vuelve a YPF o a Exologística, un
traslado puntual) y para las cargas de puerto que hace G&T hay **cartas sueltas** (tabla `CartaSuelta`):

- Se generan desde *Isotanques › Viaje extraordinario* (o desde el menú ⋮ de un isotanque, que trae sus datos) y desde
  *Cartas de porte › Viaje extraordinario*. Llevan número del talonario, origen, destino, isotanque, producto, lleno/vacío
  y motivo. Se imprimen igual que las demás (también entran en la cola) y no se puede repetir el número.
- Cuando vuelve la carta: *Cartas de porte › ⋮ › Completar el viaje* (fechas, tractor, semi, chofer). El viaje pasa a
  Pendientes con la tarifa de la ruta. Si se borra el viaje, la carta vuelve a "Falta completar el viaje".
- **Cargas de puerto:** las de Carvet siguen sin carta. Las que hace G&T (terminales de la excepción en Configuración ›
  Cargas de puerto) muestran el botón *Carta de porte* en la lista de cargas a completar; al completar el viaje se usa
  ese número en lugar del identificador de la carga.

### Reclamo de estadías

*Reclamo de estadías* (menú): estadías que no se cobraron en viajes **ya liquidados**. Se busca el viaje por isotanque o
carta de porte, se cargan los días que se reclaman y el valor por día (se propone la estadía de la tarifa del viaje:
"Estadía devolución" en las devoluciones, "Estadía CILE" en el resto; se puede cambiar) y queda para la **próxima
liquidación** (tabla `ReclamoEstadia`). En la liquidación y en el Excel para YPF sale como una línea aparte:
*Estadía reclamada · isotanque X · ORIGEN → DESTINO · N días · carta Nº*. Un viaje tiene un solo reclamo pendiente a la vez;
los reclamos ya liquidados no se pueden cambiar. Si se anula la liquidación, el reclamo vuelve a pendiente.

### Directo de puerto a la planta

Una carga de puerto que en vez de ir a Exologística va directo a CILE (por ejemplo PUERTO BS AS → CILE): al completar el
viaje se elige **Destino: CILE (directo a planta)** (o viene solo si la carta de G&T se hizo a CILE). Se abre el ciclo
del isotanque con ese viaje como carta de retiro, ya hecho ("Lleno en playa"), y sigue igual que uno retirado de
Exologística: Entró a YPF → Salió vacío → devolución. La carta de G&T pasa a ser la carta de retiro del ciclo (deja de
figurar como carta suelta). Lo mismo con una carta extraordinaria que va **llena a una planta**: al completarla se ofrece
abrir el ciclo (por ejemplo, el isotanque que vuelve del lavadero a CILE).

### Excel para el transportista

En *Liquidaciones*, el botón del camión arma un Excel con los viajes de esa liquidación que hizo un transportista
(Carvet por defecto: su chofer, su tractor o su semi) para que los controle. **Precio y estadía van vacíos** (los completa
administración con el precio especial); el total se calcula solo cuando se cargan.

## Maestros desde Excel

Semis, Tractores, Choferes, Lugares, Destinos y Aditivos tienen *Exportar a Excel* e *Importar Excel*. Exportar baja lo cargado (con
desplegables en las columnas de opciones) y sirve de plantilla. Importar reconoce las columnas por nombre (por ejemplo
"Patente", "Semi" o "Dominio"), actualiza los que ya existen por patente o nombre, agrega los nuevos y deja como están las
columnas que no vienen en el archivo. Antes de guardar muestra nuevos, actualizados, sin cambios y errores.
Lo hace el componente genérico `AbmGenerico` a partir de los `[AbmCampo]` de cada clase (Clave, Alias, Equivalencias).

### Importar viajes también mueve Isotanques

El template de viajes (o el Excel de siempre) se puede usar para cargar en masa: cada fila con isotanque actualiza su ciclo,
igual que si se hubiera cargado desde la app.
- Depósito → CILE/DAPSA: carta de retiro; entrada a YPF = Fecha cargado. Con hora de salida queda "Vacío en playa"
  (la hora es la de salida vacío y define la de 14 hs); sin hora queda "En planta" y el viaje "en curso" hasta marcar la salida.
- Carta de retiro **sin** Fecha salida YPF: el isotanque quedó lleno en la playa (todavía no entró a YPF); el viaje queda en curso.
- CILE/DAPSA → lugar de devolución: carta de devolución (Fecha pedido = salida vacío de YPF, Fecha salida YPF = devolución,
  Hora salida = hora de salida vacío, que pasa a la carta de retiro para la de 14 hs). Si el isotanque está lleno en playa
  (sin entrada a YPF registrada) o nunca se retiró (no tiene carta de retiro), la fila da error.
- Validación por isotanque: no puede tener una segunda carta de retiro (ni de devolución) mientras su ciclo esté abierto,
  ni venir dos cartas del mismo tipo para el mismo isotanque en el mismo Excel.
- CILE/DAPSA → lugar de devolución: carta de devolución; salida vacío = Fecha pedido, devuelto = Fecha cargado.
- Puerto → Exologística: da por realizada la carga de puerto del mismo contenedor.
Si el isotanque no venía de un pedido cargado, se crea su ciclo. Las cartas que ya estaban en Isotanques se actualizan.

## Abastecimiento a Exologística

Viajes desde un puerto (PUERTO BS AS, EXOLGAN, TECPLATA; se marcan en *Lugares* con "Puerto") hacia Exologística.
Se cargan con *Pendientes › Importar cargas de puerto* (el Excel que manda YPF: contenedor, producto, interno CILE, remito DOXA,
terminal, fechas). Quedan "a completar" en la solapa Abastecimiento y, cuando se hace el viaje, *Completar viaje* pide tractor, semi y
chofer y lo pasa a Pendientes, sin carta de porte (se identifica como "DOXA &lt;remito&gt;"). Las terminales se asocian a un puerto
(TERMINAL 4 = PUERTO BS AS, TECPLATA = TECPLATA; las desconocidas se eligen al importar). También se pueden cargar a mano
(*Viaje sin Excel*) o venir en el Excel de viajes y se ven en una solapa aparte en Pendientes,
en la liquidación y en el Resumen del Excel para YPF (sección propia con su subtotal). Estadía: días entre el pedido y el ingreso a
Exologística, solo semis de G&T, × Estadía CILE; sin estadía de 14 hs.

- **Viaje dividido** (solo desde TECPLATA): al completar el viaje se puede tildar "Dividir el viaje en 2 tramos". A YPF se le
  liquida **un solo viaje TECPLATA → EXOLOGISTICA** (tarifa de la ruta completa, con el equipo del segundo tramo), pero quedan
  asentados los dos tramos con su tractor, semi, chofer y km (por ejemplo TECPLATA → G&T y G&T → EXOLOGISTICA). En el sistema
  integral cuentan como **dos viajes, uno de cada chofer**.


## Estructura

```
src/GyT.Fletes/
  App.xaml(.cs)            arranque WPF, inyección de dependencias, backup al cerrar
  MainWindow.xaml          BlazorWebView
  Data/                    entidades, DbContext (mapea el esquema SQLite existente), inicialización
  Services/                cálculo, importadores, tarifas, liquidación, export YPF, template, auth, backup
  Components/
    Layout/                tema G&T, layouts, menú lateral
    Shared/                AbmGenerico (lee [AbmCampo] de la clase y arma tabla + formulario), Kpi, Tile, chips, resumen
    Dialogs/               editar viaje, nueva vigencia, contraseña
    Pages/                 Login, Pendientes, Isotanques, Aditivos, Choferes, ImportarViajes, GenerarLiquidacion, Liquidaciones, Tarifas, ImportarTarifa, Semis, Lugares, Configuracion
  Seed/TarifarioViajes.db  base inicial
  wwwroot/                 index.html y estilos
```

Para sumar un maestro nuevo: crear la entidad con `[AbmCampo]` en sus propiedades y una página de 3 líneas
con `<AbmGenerico TItem="..." .../>` (ver `Pages/Semis.razor`).

## Plan B: Visual Studio 2022

VS 2022 llega hasta .NET 9. Si no se puede usar VS 2026:

1. En `GyT.Fletes.csproj` cambiar `net10.0-windows10.0.19041.0` por `net9.0-windows10.0.19041.0`.
2. Cambiar las versiones `10.*` de los paquetes `Microsoft.*` por `9.*`.

El código no usa nada exclusivo de C# 14 / .NET 10, así que compila igual.

## Problemas comunes

- **"No se pudo leer el archivo"**: el Excel tiene contraseña de apertura. Abrirlo, *Archivo › Información › Proteger libro › Cifrar con contraseña*, borrar la contraseña y guardar.
- **Pantalla en blanco al abrir**: falta el WebView2 Runtime.
- **Fuentes distintas a las del diseño**: Plus Jakarta Sans se carga de Google Fonts; sin internet se usa Segoe UI.

## Carga de datos (v1.2)

- Todos los desplegables se pueden escribir: filtran mientras se tipea (sin importar acentos, mayúsculas ni espacios) y Enter o Tab eligen.
  Componente `Components/Shared/Combo.razor` (MudAutocomplete con `ComboItem<TValue>`).
- Las horas se escriben: 10:30, 1030, 930, 10.30 o 10 (`Components/Shared/HoraInput.razor`). Las fechas también (dd/mm/aaaa) además del calendario.
- Choferes con DNI (7 u 8 números, sin repetir). Se importa desde Excel con la columna DNI o DOCUMENTO.
- Pedido semanal: funciona con o sin la columna CALIENTA (en cualquier posición). Si viene, actualiza "Requiere calentamiento" del aditivo.
- Antes de cada actualización de estructura de la base se guarda una copia en `%LOCALAPPDATA%\GyTFletes\antes-de-actualizar` (últimas 5).
- Al generar una carta (suelta o en lote) se elige: *Imprimir ahora*, *Agregar a la cola* o *Ya está impresa* (hecha a mano u otra PC).
  La cola se imprime toda junta, en orden de número, desde *Cartas de porte › Imprimir cola (N)*; el menú muestra cuántas hay esperando.
  Las ya impresas figuran como "Impresa aparte" (igual que las que entran por Importar viajes) y se pueden reimprimir.
- Corregir errores de tipeo de un isotanque: clic en el número de isotanque (o menú › Corregir datos) en Isotanques, o el lápiz en
  Cartas de porte. Se corrigen número, producto, fecha de pedido, código, CILE Nº, números de carta, lugares y las fechas/hora de
  cada paso; los viajes sin liquidar se actualizan y recalculan. Lo de una carta ya liquidada queda bloqueado.

- **Esquema v18:** si la base pasó por la versión de prueba que tenía la tabla `Fabrica`, la columna `IsotanqueCiclo.FabricaId` quedaba apuntando a una tabla borrada y no dejaba cargar isotanques ("no such table: main.Fabrica"). Al abrir la app se rehace `IsotanqueCiclo` sin esa columna (con copia previa en `antes-de-actualizar`).
