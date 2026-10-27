using System.IO;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public class FilaTarifa
{
    public int Fila { get; init; }
    public string Origen { get; init; } = "";
    public string Destino { get; init; } = "";
    public long PrecioCent { get; init; }
    public long? AnteriorCent { get; set; }
    public double? VariacionPct { get; set; }
    public bool FueraDeLoHabitual { get; set; }
    public bool LugarNuevo { get; set; }
    public bool RutaNueva => AnteriorCent is null;
}

public class FilaConcepto
{
    public int Fila { get; init; }
    public string Etiqueta { get; init; } = "";
    public string Tipo { get; init; } = "";
    public int? KmDesde { get; init; }
    public int? KmHasta { get; set; }
    public long PrecioCent { get; set; }
    public long? AnteriorCent { get; set; }
    public bool Completado { get; set; }   // no venía en el archivo: se toma de la vigencia anterior + %
}

public class ResultadoImportTarifa
{
    public required string Archivo { get; init; }
    public required string ListaCodigo { get; init; }
    public required DateOnly Desde { get; init; }
    public string NombreVigencia => Dinero.NombreMes(Desde);
    public bool VigenciaExiste { get; set; }
    public string? AnteriorNombre { get; set; }
    public double? Mediana { get; set; }
    public List<FilaTarifa> Rutas { get; } = [];
    public List<FilaConcepto> Conceptos { get; } = [];
    public List<string> Errores { get; } = [];
    public List<string> ConceptosFaltantes { get; } = [];
    public List<string> RutasQueNoVienen { get; } = [];
    public IEnumerable<string> LugaresNuevos => Rutas.Where(r => r.LugarNuevo)
        .SelectMany(r => new[] { r.Origen, r.Destino }).Distinct();
    public int FueraDeLoHabitual => Rutas.Count(r => r.FueraDeLoHabitual);
}

/// <summary>
/// Importa el Excel de tarifas que llega por mail: Origen | Destino | Precio.
/// Las filas de conceptos usan las mismas etiquetas que el cuadro tarifario
/// ("Interno", "Estadia 14 Hs", "Estadia CILE", "Estadia Devolucion", "Viaje Eventual 0-50"...), con el destino vacío.
/// </summary>
public partial class ImportadorTarifasService(
    IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos)
{
    private static readonly string[] Requeridos =
        [TiposConcepto.Interno, TiposConcepto.EstadiaCile, TiposConcepto.EstadiaDevolucion, TiposConcepto.Estadia14, TiposConcepto.TramoKm];

    public async Task<ResultadoImportTarifa> AnalizarAsync(string ruta, string listaCodigo, DateOnly desde)
    {
        using var wb = ExcelLectura.Abrir(ruta);
        var hoja = wb.Worksheets.First();
        var (filaInicio, cO, cD, cP) = Columnas(hoja);

        var res = new ResultadoImportTarifa { Archivo = Path.GetFileName(ruta), ListaCodigo = listaCodigo, Desde = desde };
        var ultima = hoja.LastRowUsed()?.RowNumber() ?? 0;
        var vistas = new HashSet<(string, string)>();

        for (var r = filaInicio; r <= ultima; r++)
        {
            var o = ExcelLectura.Texto(hoja.Cell(r, cO));
            var d = ExcelLectura.Texto(hoja.Cell(r, cD));
            var p = ExcelLectura.Importe(hoja.Cell(r, cP));
            if (o is null && d is null && p is null) continue;
            if (o is null || p is null) { res.Errores.Add($"Fila {r}: falta el origen o el precio."); continue; }

            var concepto = DetectarConcepto(o);
            if (concepto is not null && d is null)
            {
                if (res.Conceptos.Any(c => c.Tipo == concepto.Value.Tipo && c.KmDesde == concepto.Value.KmDesde))
                    res.Errores.Add($"Fila {r}: el concepto \"{o}\" está repetido.");
                else
                    res.Conceptos.Add(new FilaConcepto
                    {
                        Fila = r, Etiqueta = o, Tipo = concepto.Value.Tipo, KmDesde = concepto.Value.KmDesde,
                        KmHasta = concepto.Value.KmHasta, PrecioCent = p.Value
                    });
                continue;
            }
            if (d is null) { res.Errores.Add($"Fila {r}: \"{o}\" no tiene destino y no es un concepto conocido."); continue; }

            var key = (Texto.NombreLugar(o), Texto.NombreLugar(d));
            if (!vistas.Add(key)) { res.Errores.Add($"Fila {r}: la ruta {key.Item1} → {key.Item2} está repetida."); continue; }
            res.Rutas.Add(new FilaTarifa { Fila = r, Origen = key.Item1, Destino = key.Item2, PrecioCent = p.Value });
        }

        if (res.Rutas.Count == 0 && res.Conceptos.Count == 0)
            res.Errores.Add("No encontré tarifas en la primera hoja. El formato esperado es Origen | Destino | Precio.");

        await CompararAsync(res);
        return res;
    }

    private async Task CompararAsync(ResultadoImportTarifa res)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var lista = await db.TarifaListas.FirstAsync(l => l.Codigo == res.ListaCodigo);
        var lugares = (await db.Lugares.AsNoTracking().ToListAsync()).ToDictionary(l => Texto.Clave(l.Nombre), l => l);
        var existente = await db.TarifaVigencias.FirstOrDefaultAsync(v => v.FechaDesde == res.Desde);
        res.VigenciaExiste = existente is not null;

        var ant = await db.TarifaVigencias.Where(v => v.FechaDesde < res.Desde).OrderByDescending(v => v.FechaDesde).FirstOrDefaultAsync();
        res.AnteriorNombre = ant?.Nombre;
        var rutasAnt = ant is null ? new List<TarifaRuta>() : await db.TarifaRutas.AsNoTracking()
            .Where(r => r.VigenciaId == ant.Id && r.ListaId == lista.Id).ToListAsync();
        var concAnt = ant is null ? new List<TarifaConcepto>() : await db.TarifaConceptos.AsNoTracking().Where(c => c.VigenciaId == ant.Id).ToListAsync();
        var concExistentes = existente is null ? new List<TarifaConcepto>() : await db.TarifaConceptos.AsNoTracking().Where(c => c.VigenciaId == existente.Id).ToListAsync();

        foreach (var r in res.Rutas)
        {
            var hayO = lugares.TryGetValue(Texto.Clave(r.Origen), out var lo);
            var hayD = lugares.TryGetValue(Texto.Clave(r.Destino), out var ld);
            r.LugarNuevo = !hayO || !hayD;
            if (hayO && hayD && rutasAnt.FirstOrDefault(x => x.OrigenId == lo!.Id && x.DestinoId == ld!.Id) is { } prev)
            {
                r.AnteriorCent = prev.PrecioCent;
                r.VariacionPct = prev.PrecioCent > 0 ? (r.PrecioCent / (double)prev.PrecioCent - 1) * 100 : null;
            }
        }
        res.Mediana = TarifaService.Mediana(res.Rutas.Where(r => r.VariacionPct.HasValue).Select(r => r.VariacionPct!.Value));
        foreach (var r in res.Rutas.Where(r => r.VariacionPct.HasValue && res.Mediana.HasValue))
            r.FueraDeLoHabitual = Math.Abs(r.VariacionPct!.Value - res.Mediana!.Value) > TarifaService.ToleranciaPuntos;

        var nombres = lugares.Values.ToDictionary(l => l.Id, l => l.Nombre);
        var enArchivo = res.Rutas.Select(r => (Texto.Clave(r.Origen), Texto.Clave(r.Destino))).ToHashSet();
        if (res.Rutas.Count > 0)
            res.RutasQueNoVienen.AddRange(rutasAnt
                .Where(x => !enArchivo.Contains((Texto.Clave(nombres[x.OrigenId]), Texto.Clave(nombres[x.DestinoId]))))
                .Select(x => $"{nombres[x.OrigenId]} → {nombres[x.DestinoId]}"));

        foreach (var c in res.Conceptos)
            c.AnteriorCent = concAnt.FirstOrDefault(x => x.Tipo == c.Tipo && x.KmDesde == c.KmDesde)?.PrecioCent;

        foreach (var tipo in Requeridos)
        {
            var viene = res.Conceptos.Any(c => c.Tipo == tipo);
            var yaCargado = concExistentes.Any(c => c.Tipo == tipo);
            if (!viene && !yaCargado) res.ConceptosFaltantes.Add(tipo);
        }
    }

    /// <summary>Graba la vigencia. Si ya existe (por ejemplo, primero se cargó YPF y ahora GYT) reemplaza solo la lista elegida.</summary>
    public async Task ConfirmarAsync(ResultadoImportTarifa res, bool completarFaltantes, decimal porcentajeFaltantes)
    {
        if (res.Errores.Count > 0) throw new InvalidOperationException("El archivo tiene errores: corregilos antes de confirmar.");
        if (res.ConceptosFaltantes.Count > 0 && !completarFaltantes)
            throw new InvalidOperationException("Faltan conceptos. Tildá \"Completar con la vigencia anterior\" o agregalos al archivo.");

        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        var imp = new Importacion { Tipo = "Tarifa", Archivo = res.Archivo, FilasNuevas = res.Rutas.Count + res.Conceptos.Count };
        db.Importaciones.Add(imp);
        await db.SaveChangesAsync();

        var vig = await db.TarifaVigencias.FirstOrDefaultAsync(v => v.FechaDesde == res.Desde);
        if (vig is null)
        {
            vig = new TarifaVigencia { FechaDesde = res.Desde, Nombre = res.NombreVigencia, Origen = $"Excel: {res.Archivo}", ImportacionId = imp.Id };
            db.TarifaVigencias.Add(vig);
        }
        else vig.Origen = $"{vig.Origen} · Excel: {res.Archivo}";
        await db.SaveChangesAsync();

        // Lugares nuevos
        var lugares = (await db.Lugares.ToListAsync()).ToDictionary(l => Texto.Clave(l.Nombre));
        foreach (var nombre in res.LugaresNuevos.Where(n => !lugares.ContainsKey(Texto.Clave(n))))
        {
            var l = new Lugar { Nombre = nombre, TipoMovimientoComoOrigen = MaestrosService.TipoPorDefecto(nombre) };
            db.Lugares.Add(l);
            lugares[Texto.Clave(nombre)] = l;
        }
        await db.SaveChangesAsync();

        // Rutas de la lista elegida
        var lista = await db.TarifaListas.FirstAsync(l => l.Codigo == res.ListaCodigo);
        await db.TarifaRutas.Where(r => r.VigenciaId == vig.Id && r.ListaId == lista.Id).ExecuteDeleteAsync();
        foreach (var r in res.Rutas)
            db.TarifaRutas.Add(new TarifaRuta
            {
                VigenciaId = vig.Id, ListaId = lista.Id, PrecioCent = r.PrecioCent,
                OrigenId = lugares[Texto.Clave(r.Origen)].Id, DestinoId = lugares[Texto.Clave(r.Destino)].Id
            });

        // Conceptos que vienen en el archivo (reemplazan los que hubiera)
        var conceptos = res.Conceptos.ToList();
        if (completarFaltantes && res.ConceptosFaltantes.Count > 0)
        {
            var ant = await db.TarifaVigencias.Where(v => v.FechaDesde < res.Desde).OrderByDescending(v => v.FechaDesde).FirstOrDefaultAsync()
                ?? throw new InvalidOperationException("No hay vigencia anterior para completar los conceptos faltantes.");
            foreach (var c in await db.TarifaConceptos.AsNoTracking()
                         .Where(c => c.VigenciaId == ant.Id && res.ConceptosFaltantes.Contains(c.Tipo)).ToListAsync())
                conceptos.Add(new FilaConcepto
                {
                    Tipo = c.Tipo, KmDesde = c.KmDesde, KmHasta = c.KmHasta, Completado = true,
                    PrecioCent = Dinero.AplicarPorcentaje(c.PrecioCent, porcentajeFaltantes)
                });
        }

        // El tramo de km más alto queda sin tope (igual que en el Excel: todo lo que pasa de 300 km cobra el último tramo).
        var tramos = conceptos.Where(c => c.Tipo == TiposConcepto.TramoKm && !c.Completado).OrderBy(c => c.KmDesde).ToList();
        if (tramos.Count > 0) tramos[^1].KmHasta = null;

        foreach (var tipo in conceptos.Select(c => c.Tipo).Distinct().ToList())
            await db.TarifaConceptos.Where(c => c.VigenciaId == vig.Id && c.Tipo == tipo).ExecuteDeleteAsync();
        foreach (var c in conceptos)
            db.TarifaConceptos.Add(new TarifaConcepto
            {
                VigenciaId = vig.Id, Tipo = c.Tipo, KmDesde = c.KmDesde, KmHasta = c.KmHasta, PrecioCent = c.PrecioCent
            });

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    private static (int FilaInicio, int Origen, int Destino, int Precio) Columnas(IXLWorksheet hoja)
    {
        for (var r = 1; r <= 10; r++)
        {
            var celdas = hoja.Row(r).CellsUsed().ToList();
            int Col(params string[] nombres) =>
                celdas.FirstOrDefault(c => nombres.Any(n => Texto.Clave(c.GetString()).StartsWith(n)))?.Address.ColumnNumber ?? 0;
            int o = Col("ORIGEN"), d = Col("DESTINO"), p = Col("PRECIO", "TARIFA", "IMPORTE", "VALOR");
            if (o > 0 && d > 0 && p > 0) return (r + 1, o, d, p);
        }
        return (1, 1, 2, 3);   // sin encabezados: A = origen, B = destino, C = precio
    }

    private static (string Tipo, int? KmDesde, int? KmHasta)? DetectarConcepto(string etiqueta)
    {
        var k = Texto.Clave(etiqueta);
        if (k == "INTERNO") return (TiposConcepto.Interno, null, null);
        if (k.StartsWith("ESTADIA 14")) return (TiposConcepto.Estadia14, null, null);
        if (k.StartsWith("ESTADIA DEVOL")) return (TiposConcepto.EstadiaDevolucion, null, null);
        if (k.StartsWith("ESTADIA CILE") || k == "ESTADIA") return (TiposConcepto.EstadiaCile, null, null);
        var m = Tramo().Match(k);
        if (m.Success && (k.Contains("EVENTUAL") || k.Contains("KM")))
            return (TiposConcepto.TramoKm, Math.Max(1, int.Parse(m.Groups[1].Value)), int.Parse(m.Groups[2].Value));
        return null;
    }

    [GeneratedRegex(@"(\d+)\s*-\s*(\d+)")] private static partial Regex Tramo();
}
