using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public record VigenciaResumen(int Id, DateOnly FechaDesde, string Nombre, string? Origen, bool Vigente, double? VariacionPct, int Rutas);
public record RutaComparada(string Origen, string Destino, long PrecioCent, long? AnteriorCent, double? VariacionPct, bool FueraDeLoHabitual,
    int OrigenId = 0, int DestinoId = 0);
public record ConceptoComparado(string Etiqueta, string Tipo, int? KmDesde, long PrecioCent, long? AnteriorCent, int Id = 0);
public record DetalleVigencia(VigenciaResumen Vigencia, string? AnteriorNombre, double? Mediana,
    List<RutaComparada> Rutas, List<ConceptoComparado> Conceptos, List<ConceptoComparado> Tramos);

public class TarifaService(IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos)
{
    /// <summary>Una variación se marca si se aleja más de 1 punto de la mediana de la vigencia.</summary>
    public const double ToleranciaPuntos = 1.0;

    public async Task<List<VigenciaResumen>> VigenciasAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var vigs = await db.TarifaVigencias.AsNoTracking().OrderByDescending(v => v.FechaDesde).ToListAsync();
        var rutas = await db.TarifaRutas.AsNoTracking().ToListAsync();
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        var vigente = vigs.FirstOrDefault(v => v.FechaDesde <= hoy);

        var res = new List<VigenciaResumen>();
        for (var i = 0; i < vigs.Count; i++)
        {
            var v = vigs[i];
            var ant = i + 1 < vigs.Count ? vigs[i + 1] : null;
            double? mediana = ant is null ? null : Mediana(Variaciones(rutas, v.Id, ant.Id).Select(x => x.Pct));
            res.Add(new(v.Id, v.FechaDesde, v.Nombre, v.Origen, v.Id == vigente?.Id, mediana, rutas.Count(r => r.VigenciaId == v.Id)));
        }
        return res;
    }

    public async Task<DetalleVigencia> DetalleAsync(int vigenciaId, string listaCodigo)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var vigs = await VigenciasAsync();
        var vig = vigs.First(v => v.Id == vigenciaId);
        var ant = vigs.Where(v => v.FechaDesde < vig.FechaDesde).MaxBy(v => v.FechaDesde);
        var lista = await db.TarifaListas.FirstAsync(l => l.Codigo == listaCodigo);
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Nombre);

        var actuales = await db.TarifaRutas.AsNoTracking().Where(r => r.VigenciaId == vig.Id && r.ListaId == lista.Id).ToListAsync();
        var previas = ant is null ? new List<TarifaRuta>() : await db.TarifaRutas.AsNoTracking()
            .Where(r => r.VigenciaId == ant.Id && r.ListaId == lista.Id).ToListAsync();
        var prev = previas.ToDictionary(r => (r.OrigenId, r.DestinoId), r => r.PrecioCent);

        var conVar = actuales.Select(r =>
        {
            long? a = prev.TryGetValue((r.OrigenId, r.DestinoId), out var p) ? p : null;
            double? pct = a is > 0 ? (r.PrecioCent / (double)a.Value - 1) * 100 : null;
            return (r, a, pct);
        }).ToList();
        var mediana = Mediana(conVar.Where(x => x.pct.HasValue).Select(x => x.pct!.Value));

        var rutas = conVar
            .Select(x => new RutaComparada(lugares[x.r.OrigenId], lugares[x.r.DestinoId], x.r.PrecioCent, x.a, x.pct,
                x.pct.HasValue && mediana.HasValue && Math.Abs(x.pct.Value - mediana.Value) > ToleranciaPuntos,
                x.r.OrigenId, x.r.DestinoId))
            .OrderBy(x => x.Origen).ThenBy(x => x.Destino).ToList();

        var conceptos = await db.TarifaConceptos.AsNoTracking().Where(c => c.VigenciaId == vig.Id).ToListAsync();
        var conceptosAnt = ant is null ? new List<TarifaConcepto>() : await db.TarifaConceptos.AsNoTracking().Where(c => c.VigenciaId == ant.Id).ToListAsync();
        long? Anterior(TarifaConcepto c) => conceptosAnt.FirstOrDefault(x => x.Tipo == c.Tipo && x.KmDesde == c.KmDesde)?.PrecioCent;

        var generales = conceptos.Where(c => c.Tipo != TiposConcepto.TramoKm)
            .OrderBy(c => OrdenConcepto(c.Tipo))
            .Select(c => new ConceptoComparado(EtiquetaConcepto(c), c.Tipo, null, c.PrecioCent, Anterior(c), c.Id)).ToList();
        var tramos = conceptos.Where(c => c.Tipo == TiposConcepto.TramoKm).OrderBy(c => c.KmDesde)
            .Select(c => new ConceptoComparado(EtiquetaConcepto(c), c.Tipo, c.KmDesde, c.PrecioCent, Anterior(c), c.Id)).ToList();

        return new(vig, ant?.Nombre, mediana, rutas, generales, tramos);
    }

    /// <summary>Crea una vigencia copiando la anterior y aplicando un porcentaje a todas las rutas y conceptos.</summary>
    public async Task<TarifaVigencia> CrearPorPorcentajeAsync(DateOnly desde, decimal porcentaje)
    {
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.TarifaVigencias.AnyAsync(v => v.FechaDesde == desde))
            throw new InvalidOperationException($"Ya existe una vigencia desde el {desde:dd/MM/yyyy}.");
        var baseVig = await db.TarifaVigencias.Where(v => v.FechaDesde < desde).OrderByDescending(v => v.FechaDesde).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("No hay una vigencia anterior para copiar.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var nueva = new TarifaVigencia
        {
            FechaDesde = desde, Nombre = Dinero.NombreMes(desde),
            Origen = $"Copia de {baseVig.Nombre} {(porcentaje >= 0 ? "+" : "")}{porcentaje.ToString("N2", Dinero.Ar)} %"
        };
        db.TarifaVigencias.Add(nueva);
        await db.SaveChangesAsync();

        foreach (var r in await db.TarifaRutas.AsNoTracking().Where(r => r.VigenciaId == baseVig.Id).ToListAsync())
            db.TarifaRutas.Add(new TarifaRuta
            {
                VigenciaId = nueva.Id, ListaId = r.ListaId, OrigenId = r.OrigenId, DestinoId = r.DestinoId,
                PrecioCent = Dinero.AplicarPorcentaje(r.PrecioCent, porcentaje)
            });
        foreach (var c in await db.TarifaConceptos.AsNoTracking().Where(c => c.VigenciaId == baseVig.Id).ToListAsync())
            db.TarifaConceptos.Add(new TarifaConcepto
            {
                VigenciaId = nueva.Id, Tipo = c.Tipo, KmDesde = c.KmDesde, KmHasta = c.KmHasta,
                PrecioCent = Dinero.AplicarPorcentaje(c.PrecioCent, porcentaje)
            });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
        return nueva;
    }

    /// <summary>
    /// Corrige el precio de una ruta de la vigencia (error de tipeo o del archivo). Los viajes pendientes se recalculan;
    /// los ya liquidados no cambian porque sus importes quedaron congelados al liquidar.
    /// </summary>
    public async Task ActualizarRutaAsync(int vigenciaId, string listaCodigo, int origenId, int destinoId, long precioCent)
    {
        if (precioCent <= 0) throw new InvalidOperationException("El importe tiene que ser mayor a cero.");
        await using var db = await dbf.CreateDbContextAsync();
        var lista = await db.TarifaListas.FirstAsync(l => l.Codigo == listaCodigo);
        var n = await db.TarifaRutas
            .Where(r => r.VigenciaId == vigenciaId && r.ListaId == lista.Id && r.OrigenId == origenId && r.DestinoId == destinoId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.PrecioCent, precioCent));
        if (n == 0) throw new InvalidOperationException("La ruta ya no existe en esta vigencia. Actualizá la pantalla.");
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Corrige un concepto (Interno, estadías, tramo por km) de la vigencia. Mismo criterio que las rutas.</summary>
    public async Task ActualizarConceptoAsync(int conceptoId, long precioCent)
    {
        if (precioCent <= 0) throw new InvalidOperationException("El importe tiene que ser mayor a cero.");
        await using var db = await dbf.CreateDbContextAsync();
        var n = await db.TarifaConceptos.Where(c => c.Id == conceptoId).ExecuteUpdateAsync(s => s.SetProperty(c => c.PrecioCent, precioCent));
        if (n == 0) throw new InvalidOperationException("El concepto ya no existe. Actualizá la pantalla.");
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Solo se puede borrar una vigencia que no usa ningún viaje liquidado (para corregir una carga mal hecha).</summary>
    public async Task EliminarAsync(int vigenciaId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Viajes.AnyAsync(v => v.VigenciaId == vigenciaId && v.LiquidacionId != null))
            throw new InvalidOperationException("Hay viajes liquidados con esta vigencia: no se puede eliminar.");

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Viajes.Where(v => v.VigenciaId == vigenciaId).ExecuteUpdateAsync(s => s.SetProperty(v => v.VigenciaId, (int?)null));
        await db.TarifaRutas.Where(r => r.VigenciaId == vigenciaId).ExecuteDeleteAsync();
        await db.TarifaConceptos.Where(c => c.VigenciaId == vigenciaId).ExecuteDeleteAsync();
        await db.TarifaVigencias.Where(v => v.Id == vigenciaId).ExecuteDeleteAsync();
        await tx.CommitAsync();

        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    public static string EtiquetaConcepto(TarifaConcepto c) => c.Tipo switch
    {
        TiposConcepto.Interno => "Interno",
        TiposConcepto.EstadiaCile => "Estadía CILE",
        TiposConcepto.EstadiaDevolucion => "Estadía devolución",
        TiposConcepto.Estadia14 => "Estadía 14 hs",
        TiposConcepto.TramoKm => c.KmHasta is null ? $"Más de {c.KmDesde - 1} km" : $"{c.KmDesde}–{c.KmHasta} km",
        _ => c.Tipo
    };

    private static int OrdenConcepto(string tipo) => tipo switch
    {
        TiposConcepto.Interno => 0, TiposConcepto.EstadiaCile => 1, TiposConcepto.EstadiaDevolucion => 2, TiposConcepto.Estadia14 => 3, _ => 9
    };

    internal static IEnumerable<(TarifaRuta R, double Pct)> Variaciones(List<TarifaRuta> rutas, int vigId, int antId)
    {
        var prev = rutas.Where(r => r.VigenciaId == antId).ToDictionary(r => (r.ListaId, r.OrigenId, r.DestinoId), r => r.PrecioCent);
        foreach (var r in rutas.Where(r => r.VigenciaId == vigId))
            if (prev.TryGetValue((r.ListaId, r.OrigenId, r.DestinoId), out var p) && p > 0)
                yield return (r, (r.PrecioCent / (double)p - 1) * 100);
    }

    internal static double? Mediana(IEnumerable<double> valores)
    {
        var v = valores.OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
