using ClosedXML.Excel;
using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;
using System.IO;

namespace GyT.Fletes.Services;

public enum EstadoFila { Nuevo, Actualiza, Omitida, Error }

public class FilaImportViaje
{
    public int Fila { get; init; }
    public string CartaPorte { get; set; } = "";
    public string SemiTexto { get; set; } = "";
    public string OrigenTexto { get; set; } = "";
    public string DestinoTexto { get; set; } = "";
    public EstadoFila Estado { get; set; } = EstadoFila.Nuevo;
    public bool Advertencia { get; set; }
    public bool Corregido { get; set; }
    /// <summary>Carta de retiro sin fecha de salida: el isotanque está lleno en la playa y todavía no entró a YPF.</summary>
    public bool SinFechaCarga { get; set; }
    /// <summary>Retiro / Devolucion / Abastecimiento según origen y destino (null = no mueve Isotanques).</summary>
    public string? RolCircuito { get; set; }
    public string? IsotanqueNormalizado { get; set; }
    public List<string> Mensajes { get; } = [];
    public string? SemiFaltante { get; set; }
    public string? ChoferFaltante { get; set; }
    public List<string> LugaresFaltantes { get; } = [];
    public long TotalCent { get; set; }
    public Viaje? Datos { get; set; }

    public string Ruta => $"{OrigenTexto} → {DestinoTexto}";
    public string Detalle => string.Join(" · ", Mensajes);
    public bool SeImporta => Estado is EstadoFila.Nuevo or EstadoFila.Actualiza;
}

public class ResultadoImportViajes
{
    public required string Archivo { get; init; }
    public required string Hoja { get; init; }
    public List<FilaImportViaje> Filas { get; } = [];
    public int Nuevos => Filas.Count(f => f.Estado == EstadoFila.Nuevo);
    public int Actualiza => Filas.Count(f => f.Estado == EstadoFila.Actualiza);
    public int Omitidas => Filas.Count(f => f.Estado == EstadoFila.Omitida);
    public int Errores => Filas.Count(f => f.Estado == EstadoFila.Error);
    public int Advertencias => Filas.Count(f => f.Advertencia && f.SeImporta);
    public long TotalCent => Filas.Where(f => f.SeImporta).Sum(f => f.TotalCent);
    public IEnumerable<string> SemisFaltantes => Filas.Where(f => f.SemiFaltante != null).Select(f => f.SemiFaltante!).Distinct();
    public IEnumerable<string> LugaresFaltantes => Filas.SelectMany(f => f.LugaresFaltantes).Distinct();
    public IEnumerable<string> ChoferesFaltantes => Filas.Where(f => f.ChoferFaltante != null).Select(f => f.ChoferFaltante!).Distinct();
}

/// <summary>
/// Importa el Excel de viajes. Reconoce el template nuevo y también el Excel histórico ("Fletes"):
/// busca la fila de encabezados por nombre de columna, así que el orden de las columnas no importa.
/// La carta de porte es la clave: si ya existe pendiente se actualiza; si ya está liquidada no se toca.
/// </summary>
public class ImportadorViajesService(
    IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos)
{
    private static readonly Dictionary<string, string[]> Alias = new()
    {
        ["FechaPedido"] = ["FECHA PEDIDO"],
        ["FechaSalida"] = ["FECHA SALIDA YPF", "FECHA SALIDA", "FECHA CARGADO / FECHA DEVOLUCION", "FECHA CARGADO", "FECHA DE SALIDA"],
        ["Hora"] = ["HORA SALIDA", "HORA DE SALIDA"],
        ["CartaPorte"] = ["CARTA DE PORTE", "CARTA PORTE", "C. DE PORTE"],
        ["Semi"] = ["SEMI", "PATENTE SEMI"],
        ["Tractor"] = ["TRACTOR"],
        ["Chofer"] = ["CHOFER"],
        ["Origen"] = ["ORIGEN"],
        ["Destino"] = ["DESTINO"],
        ["Km"] = ["KM", "KM TARIFA EVENTUAL", "KILOMETROS"],
        ["Isotanque"] = ["ISOTANQUE"],
        ["Denominacion"] = ["DENOMINACION"],
        ["Cile"] = ["CILE N", "CILE NRO", "CILE"],
        ["Lavadero"] = ["REPORTE LAVADERO", "IDENTIFICACION REPORTES LAVADERO"],
        ["Observaciones"] = ["OBSERVACIONES"],
    };

    public async Task<ResultadoImportViajes> AnalizarAsync(string ruta)
    {
        using var wb = ExcelLectura.Abrir(ruta);
        var (hoja, filaEnc, col) = BuscarEncabezados(wb)
            ?? throw new InvalidOperationException("No encontré la fila de encabezados. Tiene que haber una columna \"CARTA DE PORTE\".");

        foreach (var obligatoria in new[] { "FechaPedido", "FechaSalida", "CartaPorte", "Semi", "Origen", "Destino" })
            if (!col.ContainsKey(obligatoria))
                throw new InvalidOperationException($"Falta la columna obligatoria \"{Alias[obligatoria][0]}\" en la hoja {hoja.Name}.");

        await using var db = await dbf.CreateDbContextAsync();
        var t = await TarifaSnapshot.CargarAsync(db);
        var semis = await db.Semis.AsNoTracking().ToDictionaryAsync(s => s.Patente);
        var lugares = (await db.Lugares.AsNoTracking().ToListAsync()).ToDictionary(l => Texto.Clave(l.Nombre));
        var choferes = (await db.Choferes.AsNoTracking().ToListAsync()).ToDictionary(c => Texto.Clave(c.Nombre));
        var tractores = (await db.Tractores.AsNoTracking().Select(t => t.Patente).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existentes = await db.Viajes.AsNoTracking().Include(v => v.Liquidacion)
            .ToDictionaryAsync(v => v.CartaPorte.ToUpperInvariant());

        var res = new ResultadoImportViajes { Archivo = Path.GetFileName(ruta), Hoja = hoja.Name };
        var vistas = new Dictionary<string, int>();
        var ultima = hoja.LastRowUsed()?.RowNumber() ?? filaEnc;

        for (var r = filaEnc + 1; r <= ultima; r++)
        {
            IXLCell C(string k) => hoja.Cell(r, col[k]);
            string? T(string k) => col.ContainsKey(k) ? ExcelLectura.Texto(C(k)) : null;

            var cp = T("CartaPorte");
            var semiTxt = T("Semi");
            var origenTxt = T("Origen");
            var destinoTxt = T("Destino");
            if (cp is null && semiTxt is null && origenTxt is null && destinoTxt is null) continue;

            var f = new FilaImportViaje
            {
                Fila = r, CartaPorte = cp ?? "", SemiTexto = semiTxt ?? "",
                OrigenTexto = Texto.NombreLugar(origenTxt), DestinoTexto = Texto.NombreLugar(destinoTxt)
            };
            res.Filas.Add(f);

            void Error(string m) { f.Estado = EstadoFila.Error; f.Mensajes.Add(m); }

            // Carta de porte
            if (cp is null) { Error("Falta la carta de porte."); continue; }
            var clave = cp.ToUpperInvariant();
            if (vistas.TryGetValue(clave, out var filaPrevia))
            {
                f.Estado = EstadoFila.Omitida;
                f.Mensajes.Add($"Carta de porte repetida en el archivo (igual a fila {filaPrevia}).");
                continue;
            }
            vistas[clave] = r;

            if (existentes.TryGetValue(clave, out var existente))
            {
                if (existente.LiquidacionId is not null)
                {
                    f.Estado = EstadoFila.Omitida;
                    f.Mensajes.Add($"Ya liquidada en la liquidación Nº {existente.Liquidacion?.Numero}.");
                    continue;
                }
                if (existente.CicloId is not null) f.Mensajes.Add("Ya estaba en Isotanques: se actualiza el viaje y el isotanque.");
                f.Estado = EstadoFila.Actualiza;
            }

            // Fechas
            var pedido = ExcelLectura.Fecha(C("FechaPedido"));
            var salida = ExcelLectura.Fecha(C("FechaSalida"));
            if (pedido is null) Error("Falta o no se entiende la fecha de pedido.");
            if (pedido is not null && salida is not null && salida < pedido) Error("La salida es anterior al pedido.");

            // Semi
            var semiNorm = Patentes.Normalizar(semiTxt);
            Semi? semi = null;
            if (semiNorm.Length == 0) Error("Falta el semi.");
            else if (!semis.TryGetValue(semiNorm, out semi))
            {
                Error($"El semi {semiNorm} no existe.");
                f.SemiFaltante = semiNorm;
            }
            else if (!string.Equals(Texto.Limpio(semiTxt)?.ToUpperInvariant(), semiNorm, StringComparison.Ordinal))
            {
                f.Corregido = true;
                f.Mensajes.Add($"Patente normalizada: \"{semiTxt}\" → {semiNorm}.");
            }
            f.SemiTexto = semiNorm.Length > 0 ? semiNorm : f.SemiTexto;

            // Lugares
            Lugar? Buscar(string? txt, string rol)
            {
                if (string.IsNullOrWhiteSpace(txt)) { Error($"Falta el {rol}."); return null; }
                if (lugares.TryGetValue(Texto.Clave(txt), out var l)) return l;
                Error($"El lugar {Texto.NombreLugar(txt)} no existe.");
                f.LugaresFaltantes.Add(Texto.NombreLugar(txt));
                return null;
            }
            var origen = Buscar(origenTxt, "origen");
            var destino = Buscar(destinoTxt, "destino");

            // Chofer: control interno. Si viene, tiene que existir en el maestro (para saber si es propio o subcontratado).
            var choferTxt = T("Chofer");
            Chofer? chofer = null;
            if (choferTxt is not null && !choferes.TryGetValue(Texto.Clave(choferTxt), out chofer))
            {
                Error($"El chofer {Texto.NombreLugar(choferTxt)} no existe.");
                f.ChoferFaltante = Texto.NombreLugar(choferTxt);
            }

            // Sin fecha de salida: si es una carta de retiro (depósito → CILE/DAPSA), el isotanque quedó lleno en la playa
            // y todavía no entró a YPF. En cualquier otro viaje la fecha es obligatoria.
            if (salida is null && pedido is not null && origen is not null && destino is not null)
            {
                if (IsotanquesService.RolSegunLugares(origen, destino) == RolesViaje.Retiro)
                {
                    f.SinFechaCarga = true;
                    salida = pedido;   // provisoria: se reemplaza por la entrada a YPF (paso "Entró a planta" o un nuevo import con la fecha)
                }
                else Error("Falta o no se entiende la fecha de salida de YPF (solo puede quedar vacía en una carta de retiro).");
            }
            else if (salida is null && pedido is not null) Error("Falta o no se entiende la fecha de salida de YPF.");

            if (f.Estado == EstadoFila.Error) continue;

            var v = new Viaje
            {
                CartaPorte = cp,
                FechaPedido = pedido!.Value,
                FechaSalidaYPF = salida!.Value,
                HoraSalida = col.ContainsKey("Hora") ? ExcelLectura.Hora(C("Hora")) : null,
                SemiId = semi!.Id,
                OrigenId = origen!.Id,
                DestinoId = destino!.Id,
                Km = col.ContainsKey("Km") && ExcelLectura.Entero(C("Km")) is int km && km > 0 ? km : null,
                Tractor = T("Tractor") is { } tr ? Patentes.Normalizar(tr) : null,
                ChoferId = chofer?.Id,
                Chofer = chofer?.Nombre,
                Isotanque = T("Isotanque"),
                Denominacion = T("Denominacion"),
                CileNro = T("Cile"),
                ReporteLavadero = T("Lavadero"),
                Observaciones = T("Observaciones"),
            };
            calculo.Calcular(v, semi, origen, t);
            f.Datos = v;
            f.IsotanqueNormalizado = string.IsNullOrWhiteSpace(v.Isotanque) ? null : IsotanquesService.Normalizar(v.Isotanque);
            f.RolCircuito = f.IsotanqueNormalizado is null ? null : IsotanquesService.RolSegunLugares(origen!, destino!);
            f.TotalCent = v.TotalCalculadoCent;

            if (v.ErrorCalculo is not null)
            {
                f.Advertencia = true;
                f.Mensajes.Add($"Se importa, pero queda para completar: {v.ErrorCalculo}");
            }
            else if (v.FleteKmCent > 0)
            {
                f.Advertencia = true;
                f.Mensajes.Add($"Ruta sin tarifa: se calcula por km ({v.Km} km).");
            }
            else if (v.Km is not null)
                f.Mensajes.Add("La ruta tiene tarifa: se ignoran los km cargados.");

            if (v.Isotanque is not null && IsotanquesService.RolSegunLugares(origen, destino) is { } rolCircuito)
                f.Mensajes.Add(rolCircuito switch
                {
                    RolesViaje.Retiro when f.SinFechaCarga =>
                        "Sin fecha de salida: carta de retiro, el isotanque queda Lleno en playa y el viaje en curso hasta que salga vacío de YPF.",
                    RolesViaje.Retiro => v.HoraSalida is null
                        ? "Isotanques: carta de retiro, queda En planta y el viaje en curso hasta que salga vacío (falta la hora)."
                        : "Isotanques: carta de retiro, queda Vacío en playa.",
                    RolesViaje.Devolucion => "Isotanques: carta de devolución, queda Devuelto.",
                    _ => "Abastecimiento: si estaba en cargas de puerto, se da por realizada."
                });

            var esRetiroIsotanque = v.Isotanque is not null && IsotanquesService.RolSegunLugares(origen, destino) == RolesViaje.Retiro;
            foreach (var a in calculo.Advertencias(v))
            {
                // En las cartas de retiro la hora la pone después el paso "Salió vacío": no es un dato faltante.
                if (esRetiroIsotanque && a.StartsWith("Sin hora de salida")) continue;
                f.Advertencia = true;
                f.Mensajes.Add(a);
            }

            if (v.Tractor is not null && tractores.Count > 0 && !tractores.Contains(v.Tractor))
                f.Mensajes.Add($"El tractor {v.Tractor} no está en Tractores (se importa igual).");

            if (chofer is null)
            {
                f.Advertencia = true;
                f.Mensajes.Add("Sin chofer.");
            }

            if (f.Mensajes.Count == 0)
            {
                var vig = t.Vigencias.First(x => x.Id == v.VigenciaId);
                f.Mensajes.Add(v.EsNormal == true
                    ? $"Vigencia {vig.Nombre} · araña YPF, sin estadía."
                    : $"Vigencia {vig.Nombre} · {v.DiasEstadia} día(s) de estadía.");
            }
        }
        await ValidarCircuitoAsync(db, res);
        return res;
    }

    /// <summary>
    /// Reglas del circuito por isotanque (además de la carta de porte, que ya no puede repetirse):
    /// · Retiro: el isotanque no puede tener otra carta de retiro en un ciclo abierto (primero se tiene que devolver).
    /// · Devolución: el ciclo abierto no puede tener otra carta de devolución, y el isotanque tiene que haber entrado a YPF
    ///   (en Isotanques, o en este mismo Excel con su carta de retiro con Fecha salida YPF). Si nunca se retiró, es error.
    /// · En el mismo Excel no pueden venir dos cartas de retiro (o dos de devolución) del mismo isotanque.
    /// </summary>
    private static async Task ValidarCircuitoAsync(FletesDbContext db, ResultadoImportViajes res)
    {
        var filas = res.Filas.Where(f => f.SeImporta && f.IsotanqueNormalizado is not null
                                         && f.RolCircuito is RolesViaje.Retiro or RolesViaje.Devolucion).ToList();
        if (filas.Count == 0) return;

        var isos = filas.Select(f => f.IsotanqueNormalizado!).Distinct().ToList();
        var abiertos = await db.Ciclos.AsNoTracking()
            .Where(c => isos.Contains(c.Isotanque) && c.Estado != EstadosIsotanque.Devuelto).ToListAsync();
        var cartasEnganchadas = (await db.Viajes.AsNoTracking().Where(v => v.CicloId != null).Select(v => v.CartaPorte).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        void Error(FilaImportViaje f, string m)
        {
            f.Estado = EstadoFila.Error;
            f.Mensajes.Clear();
            f.Mensajes.Add(m);
        }

        // Dos cartas del mismo tipo para el mismo isotanque en el archivo
        foreach (var g in filas.GroupBy(f => (f.IsotanqueNormalizado, f.RolCircuito)).Where(g => g.Count() > 1))
            foreach (var f in g.Skip(1))
                Error(f, $"El isotanque {f.IsotanqueNormalizado} ya tiene otra carta de {(f.RolCircuito == RolesViaje.Retiro ? "retiro" : "devolución")} " +
                         $"en este archivo (carta {g.First().CartaPorte}, fila {g.First().Fila}).");

        var retirosEnArchivo = filas.Where(f => f.RolCircuito == RolesViaje.Retiro && f.SeImporta).ToList();

        foreach (var f in filas.Where(f => f.SeImporta))
        {
            var iso = f.IsotanqueNormalizado!;
            // La carta ya estaba enganchada a un ciclo (es una actualización de la misma carta): no se revalida.
            if (cartasEnganchadas.Contains(f.CartaPorte)) continue;

            if (f.RolCircuito == RolesViaje.Retiro)
            {
                var otro = abiertos.FirstOrDefault(c => c.Isotanque == iso && c.CartaPorteRetiro is not null
                                                        && !string.Equals(c.CartaPorteRetiro, f.CartaPorte, StringComparison.OrdinalIgnoreCase));
                if (otro is not null)
                    Error(f, $"El isotanque {iso} ya tiene la carta de retiro {otro.CartaPorteRetiro} en curso ({otro.Estado}). " +
                             "No puede tener otra hasta que se devuelva. Si la carta está mal, corregí el número en Isotanques o en el Excel.");
                continue;
            }

            // Devolución
            var ciclo = abiertos.FirstOrDefault(c => c.Isotanque == iso && string.Equals(c.CartaPorteDevolucion, f.CartaPorte, StringComparison.OrdinalIgnoreCase))
                     ?? abiertos.Where(c => c.Isotanque == iso).OrderByDescending(c => c.FechaPedido).FirstOrDefault();
            if (ciclo?.CartaPorteDevolucion is { } otraDevolucion && !string.Equals(otraDevolucion, f.CartaPorte, StringComparison.OrdinalIgnoreCase))
            {
                Error(f, $"El isotanque {iso} ya tiene la carta de devolución {otraDevolucion} ({ciclo.Estado}).");
                continue;
            }

            var retiroArchivo = retirosEnArchivo.FirstOrDefault(r => r.IsotanqueNormalizado == iso);
            var entroAYpf = ciclo?.FechaIngresoPlanta is not null || retiroArchivo is { SinFechaCarga: false };
            if (entroAYpf) continue;

            var tieneRetiro = ciclo?.CartaPorteRetiro is not null || retiroArchivo is not null;
            Error(f, tieneRetiro
                ? $"El isotanque {iso} todavía no tiene registrada la entrada a YPF (está lleno en playa). " +
                  "Registrá primero \"Entró a planta\" y \"Salió vacío\" en Isotanques, o cargá la Fecha salida YPF en su carta de retiro."
                : $"El isotanque {iso} no tiene carta de retiro: no se puede devolver un isotanque que nunca se retiró. " +
                  "Cargá primero su retiro (en Isotanques o en este mismo Excel, con su Fecha salida YPF).");
        }
    }

    /// <summary>Graba las filas válidas. Las filas con error u omitidas no se tocan.</summary>
    public async Task<(int Nuevos, int Actualizados)> ConfirmarAsync(ResultadoImportViajes res)
    {
        if (res.Errores > 0) throw new InvalidOperationException("Hay filas con error. Corregilas antes de confirmar.");

        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        var imp = new Importacion { Tipo = "Viajes", Archivo = res.Archivo, FilasOmitidas = res.Omitidas };
        db.Importaciones.Add(imp);
        await db.SaveChangesAsync();

        var t = await TarifaSnapshot.CargarAsync(db);
        var semis = await db.Semis.ToDictionaryAsync(s => s.Id);
        var lugares = await db.Lugares.ToDictionaryAsync(l => l.Id);
        int nuevos = 0, actualizados = 0;
        var importados = new List<Viaje>();

        foreach (var f in res.Filas.Where(x => x.SeImporta && x.Datos is not null))
        {
            var d = f.Datos!;
            var v = await db.Viajes.FirstOrDefaultAsync(x => x.CartaPorte == d.CartaPorte);
            if (v is { LiquidacionId: not null }) continue;   // se liquidó mientras tanto
            if (v is null)
            {
                v = new Viaje { CartaPorte = d.CartaPorte, ImportacionId = imp.Id };
                db.Viajes.Add(v);
                nuevos++;
            }
            else
            {
                v.FechaModificacion = DateTime.Now;
                actualizados++;
            }

            v.FechaPedido = d.FechaPedido;
            v.FechaSalidaYPF = d.FechaSalidaYPF;
            v.HoraSalida = d.HoraSalida;
            v.SemiId = d.SemiId;
            v.OrigenId = d.OrigenId;
            v.DestinoId = d.DestinoId;
            v.Km = d.Km;
            v.Tractor = d.Tractor;
            v.ChoferId = d.ChoferId;
            v.Chofer = d.Chofer;
            v.Isotanque = d.Isotanque;
            v.Denominacion = d.Denominacion;
            v.CileNro = d.CileNro;
            v.ReporteLavadero = d.ReporteLavadero;
            v.Observaciones = d.Observaciones;
            calculo.Calcular(v, semis[v.SemiId], lugares[v.OrigenId], t);
            importados.Add(v);
        }

        imp.FilasNuevas = nuevos;
        imp.FilasActualizadas = actualizados;
        await db.SaveChangesAsync();

        // Mismo resultado que cargar desde la app: cada fila con isotanque mueve su ciclo (retiro, devolución, carga de puerto).
        var sinFecha = res.Filas.Where(x => x.SinFechaCarga && x.Datos is not null).Select(x => x.Datos!.CartaPorte)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        await IsotanquesService.VincularViajesAsync(db, importados, sinFecha);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await calculo.RecalcularPendientesAsync();   // ya enganchados al ciclo: estadías y "en curso" con los datos del isotanque
        eventos.NotificarCambios();
        return (nuevos, actualizados);
    }

    private static (IXLWorksheet Hoja, int Fila, Dictionary<string, int> Columnas)? BuscarEncabezados(XLWorkbook wb)
    {
        // Primero la hoja "Viajes" (template) o "Fletes" (Excel histórico); después el resto.
        var hojas = wb.Worksheets.OrderBy(h => Texto.Clave(h.Name) switch { "VIAJES" => 0, "FLETES" => 1, _ => 2 });
        foreach (var hoja in hojas)
        {
            for (var r = 1; r <= 10; r++)
            {
                var celdas = hoja.Row(r).CellsUsed().ToList();
                if (!celdas.Any(c => Texto.Clave(c.GetString()).StartsWith("CARTA DE PORTE") || Texto.Clave(c.GetString()) == "CARTA PORTE"))
                    continue;

                var mapa = new Dictionary<string, int>();
                foreach (var (campo, alias) in Alias)
                {
                    // Coincidencia exacta primero; después "empieza con" (ej. "CILE Nº" → "CILE N").
                    var celda = celdas.FirstOrDefault(c => alias.Contains(Texto.Clave(c.GetString())))
                             ?? celdas.FirstOrDefault(c => alias.Any(a => Texto.Clave(c.GetString()).StartsWith(a + " ")));
                    if (celda is not null && !mapa.ContainsValue(celda.Address.ColumnNumber))
                        mapa[campo] = celda.Address.ColumnNumber;
                }
                return (hoja, r, mapa);
            }
        }
        return null;
    }
}
