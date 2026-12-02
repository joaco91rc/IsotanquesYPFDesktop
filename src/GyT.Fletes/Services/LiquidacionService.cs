using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public record FilaResumen(string Categoria, string Ruta, bool Normal, int Cantidad, long FletesCent, long EstadiasCent,
    long Estadia14Cent, long FletesKmCent, long TotalCent)
{
    public string Descripcion => $"{Ruta.Replace(" → ", " ")} - {(Normal ? "Normal" : "Eventual")}";
}

public record VigenciaAplicada(string Nombre, int Viajes, bool Antigua);

public record LiquidacionListado(int Id, int Numero, DateTime Fecha, string? OC, string Estado, int Viajes, long TotalConIvaCent);

/// <summary>Todo lo que hace falta para mostrar o exportar una liquidación (generada o en vista previa).</summary>
public class DatosLiquidacion
{
    public Liquidacion? Liquidacion { get; init; }
    public required List<Viaje> Viajes { get; init; }
    public required bool IncluyeInterno { get; init; }
    public required long InternoCent { get; init; }
    public string? InternoVigencia { get; init; }
    public required double PorcentajeIva { get; init; }
    public string? OC { get; init; }
    /// <summary>Viajes de isotanques que todavía no terminaron (no entran en esta liquidación).</summary>
    public int ViajesEnCurso { get; init; }
    /// <summary>Importe estimado a hoy de los viajes en curso (flete + estadía hasta ahora). No suma al total a liquidar.</summary>
    public long EnCursoCent { get; init; }
    /// <summary>Estadías reclamadas sobre viajes ya liquidados: van como líneas aparte ("Estadía reclamada · isotanque…").</summary>
    public List<ReclamoEstadia> Reclamos { get; init; } = [];

    public List<FilaResumen> Resumen => Viajes
        .GroupBy(v => (v.Categoria, v.Ruta, Normal: v.EsNormal == true))
        .Select(g => new FilaResumen(g.Key.Categoria, g.Key.Ruta, g.Key.Normal, g.Count(),
            g.Sum(v => v.FleteCent), g.Sum(v => v.EstadiaCent), g.Sum(v => v.Estadia14Cent),
            g.Sum(v => v.FleteKmCent), g.Sum(v => v.TotalCalculadoCent)))
        .OrderBy(f => Array.IndexOf(Categorias.Todas, f.Categoria)).ThenByDescending(f => f.Cantidad).ThenBy(f => f.Ruta).ToList();

    public IEnumerable<Viaje> ViajesDe(string categoria) => Viajes.Where(v => v.Categoria == categoria);
    public long SubtotalDe(string categoria) => ViajesDe(categoria).Sum(v => v.TotalCalculadoCent);

    public long FletesCent => Viajes.Sum(v => v.FleteCent);
    public long EstadiasCent => Viajes.Sum(v => v.EstadiaCent);
    public long Estadia14Cent => Viajes.Sum(v => v.Estadia14Cent);
    public long FletesKmCent => Viajes.Sum(v => v.FleteKmCent);
    public long ViajesCent => Viajes.Sum(v => v.TotalCalculadoCent);
    public long ReclamosCent => Reclamos.Sum(r => r.ImporteCent);
    public long InternoAplicadoCent => IncluyeInterno ? InternoCent : 0;
    public long SubtotalCent => ViajesCent + ReclamosCent + InternoAplicadoCent;
    /// <summary>Hay algo para liquidar: viajes terminados o estadías reclamadas.</summary>
    public bool HayParaLiquidar => Viajes.Count > 0 || Reclamos.Count > 0;
    public long IvaCent => (long)Math.Round(SubtotalCent * PorcentajeIva / 100, MidpointRounding.AwayFromZero);
    public long TotalCent => SubtotalCent + IvaCent;
    public int ConErrores => Viajes.Count(v => v.ErrorCalculo is not null);

    /// <summary>Vigencias usadas, de la más nueva a la más vieja. Desde la tercera se marcan para revisar.</summary>
    public List<VigenciaAplicada> Vigencias() => Viajes
        .Where(v => v.Vigencia is not null)
        .GroupBy(v => (v.Vigencia!.FechaDesde, v.Vigencia.Nombre))
        .OrderByDescending(g => g.Key.FechaDesde)
        .Select((g, i) => new VigenciaAplicada(g.Key.Nombre, g.Count(), i > 1))
        .ToList();
}

public class LiquidacionService(
    IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, BackupService backup,
    AppSettings settings, AppEvents eventos)
{
    /// <param name="incluirEnCurso">true solo para listar en Pendientes; la liquidación nunca los incluye.</param>
    public async Task<DatosLiquidacion> VistaPreviaAsync(bool incluyeInterno, double? iva = null, bool incluirEnCurso = false)
    {
        await calculo.RecalcularPendientesAsync();
        await using var db = await dbf.CreateDbContextAsync();
        var t = await TarifaSnapshot.CargarAsync(db);
        var vigHoy = t.VigenciaPara(DateOnly.FromDateTime(DateTime.Today));
        return new DatosLiquidacion
        {
            Viajes = await ConsultaViajes(db).Where(v => v.LiquidacionId == null && (incluirEnCurso || !v.EnCurso)).ToListAsync(),
            ViajesEnCurso = incluirEnCurso ? 0 : await db.Viajes.CountAsync(v => v.LiquidacionId == null && v.EnCurso),
            EnCursoCent = incluirEnCurso ? 0 : await db.Viajes.Where(v => v.LiquidacionId == null && v.EnCurso).SumAsync(v => (long?)v.TotalCent) ?? 0,
            IncluyeInterno = incluyeInterno,
            InternoCent = vigHoy is null ? 0 : t.Concepto(vigHoy.Id, TiposConcepto.Interno) ?? 0,
            InternoVigencia = vigHoy?.Nombre,
            PorcentajeIva = iva ?? settings.PorcentajeIva,
            Reclamos = await ReclamosEstadiaService.Consulta(db).Where(r => r.LiquidacionId == null).OrderBy(r => r.FechaAlta).ToListAsync()
        };
    }

    public async Task<int> GenerarAsync(string? oc, bool incluyeInterno, double iva, string? observacion)
    {
        var previa = await VistaPreviaAsync(incluyeInterno, iva);
        if (!previa.HayParaLiquidar) throw new InvalidOperationException("No hay viajes ni estadías reclamadas pendientes para liquidar.");
        if (previa.ConErrores > 0)
            throw new InvalidOperationException($"Hay {previa.ConErrores} viaje(s) con datos incompletos. Completalos antes de liquidar.");

        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var numero = (await db.Liquidaciones.MaxAsync(l => (int?)l.Numero) ?? 0) + 1;
        var liq = new Liquidacion
        {
            Numero = numero, OC = Texto.Limpio(oc), IncluyeInterno = incluyeInterno,
            ImporteInternoCent = incluyeInterno ? previa.InternoCent : 0, PorcentajeIVA = iva,
            Observacion = Texto.Limpio(observacion)
        };
        db.Liquidaciones.Add(liq);
        await db.SaveChangesAsync();

        var ids = previa.Viajes.Select(v => v.Id).ToList();
        await db.Viajes.Where(v => ids.Contains(v.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.LiquidacionId, (int?)liq.Id));
        var reclamos = previa.Reclamos.Select(r => r.Id).ToList();
        if (reclamos.Count > 0)
            await db.ReclamosEstadia.Where(r => reclamos.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.LiquidacionId, (int?)liq.Id));
        await tx.CommitAsync();

        backup.Ejecutar($"liquidacion{numero}");
        eventos.NotificarCambios();
        return liq.Id;
    }

    public async Task<List<LiquidacionListado>> ListarAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var liqs = await db.Liquidaciones.AsNoTracking().OrderByDescending(l => l.Numero).ToListAsync();
        var tot = await db.Viajes.Where(v => v.LiquidacionId != null)
            .GroupBy(v => v.LiquidacionId!.Value)
            .Select(g => new { Id = g.Key, N = g.Count(), Total = g.Sum(v => v.TotalCent) })
            .ToDictionaryAsync(x => x.Id);
        var rec = await db.ReclamosEstadia.Where(r => r.LiquidacionId != null)
            .GroupBy(r => r.LiquidacionId!.Value)
            .Select(g => new { Id = g.Key, Total = g.Sum(r => r.ImporteCent) })
            .ToDictionaryAsync(x => x.Id, x => x.Total);

        return liqs.Select(l =>
        {
            var (n, total) = tot.TryGetValue(l.Id, out var x) ? (x.N, x.Total) : (0, 0L);
            var sub = total + rec.GetValueOrDefault(l.Id) + l.ImporteInternoCent;
            var conIva = sub + (long)Math.Round(sub * l.PorcentajeIVA / 100, MidpointRounding.AwayFromZero);
            return new LiquidacionListado(l.Id, l.Numero, l.FechaGeneracion, l.OC, l.Estado, n, l.Estado == EstadosLiquidacion.Anulada ? 0 : conIva);
        }).ToList();
    }

    public async Task<DatosLiquidacion> DatosAsync(int liquidacionId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var liq = await db.Liquidaciones.AsNoTracking().FirstAsync(l => l.Id == liquidacionId);
        return new DatosLiquidacion
        {
            Liquidacion = liq,
            Viajes = await ConsultaViajes(db).Where(v => v.LiquidacionId == liquidacionId).ToListAsync(),
            IncluyeInterno = liq.IncluyeInterno,
            InternoCent = liq.ImporteInternoCent,
            PorcentajeIva = liq.PorcentajeIVA,
            OC = liq.OC,
            Reclamos = await ReclamosEstadiaService.Consulta(db).Where(r => r.LiquidacionId == liquidacionId).OrderBy(r => r.FechaAlta).ToListAsync()
        };
    }

    public async Task MarcarEnviadaAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var l = await db.Liquidaciones.FirstAsync(x => x.Id == id);
        if (l.Estado != EstadosLiquidacion.Generada) throw new InvalidOperationException("Solo se puede marcar como enviada una liquidación generada.");
        l.Estado = EstadosLiquidacion.Enviada;
        l.FechaEnvio = DateTime.Now;
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Anular devuelve los viajes a pendientes (con la tarifa de su fecha). Una vez enviada a YPF ya no se puede.</summary>
    public async Task AnularAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var l = await db.Liquidaciones.FirstAsync(x => x.Id == id);
        if (l.Estado != EstadosLiquidacion.Generada)
            throw new InvalidOperationException("Solo se puede anular una liquidación que todavía no se envió a YPF.");
        l.Estado = EstadosLiquidacion.Anulada;
        await db.SaveChangesAsync();
        await db.Viajes.Where(v => v.LiquidacionId == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.LiquidacionId, (int?)null));
        await db.ReclamosEstadia.Where(r => r.LiquidacionId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.LiquidacionId, (int?)null));
        await tx.CommitAsync();

        await calculo.RecalcularPendientesAsync();
        backup.Ejecutar($"anulacion{l.Numero}");
        eventos.NotificarCambios();
    }

    /// <summary>
    /// Saca un viaje de una liquidación que todavía no se envió: vuelve a pendientes y entra en la próxima.
    /// Si es el último viaje, hay que anular la liquidación entera.
    /// </summary>
    public async Task QuitarViajeAsync(int liquidacionId, int viajeId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var l = await db.Liquidaciones.FirstAsync(x => x.Id == liquidacionId);
        if (l.Estado != EstadosLiquidacion.Generada)
            throw new InvalidOperationException("Solo se pueden sacar viajes de una liquidación que todavía no se envió a YPF.");
        var v = await db.Viajes.FirstOrDefaultAsync(x => x.Id == viajeId && x.LiquidacionId == liquidacionId)
            ?? throw new InvalidOperationException("El viaje no pertenece a esta liquidación.");
        if (await db.Viajes.CountAsync(x => x.LiquidacionId == liquidacionId) == 1
            && !await db.ReclamosEstadia.AnyAsync(r => r.LiquidacionId == liquidacionId))
            throw new InvalidOperationException("Es el único viaje de la liquidación: si no va, anulá la liquidación entera.");

        v.LiquidacionId = null;
        v.FechaModificacion = DateTime.Now;
        await db.SaveChangesAsync();

        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>
    /// Viajes de una liquidación que hizo un transportista (Carvet, etc.): el chofer, el tractor o el semi son suyos.
    /// Es para mandarle el Excel de control de lo que se le va a pagar.
    /// </summary>
    public async Task<List<Viaje>> ViajesDeTransportistaAsync(int liquidacionId, string transportista)
    {
        var k = Texto.Clave(transportista);
        await using var db = await dbf.CreateDbContextAsync();
        var viajes = await ConsultaViajes(db).Where(v => v.LiquidacionId == liquidacionId).ToListAsync();
        var choferes = await db.Choferes.AsNoTracking().ToDictionaryAsync(c => c.Id, c => Texto.Clave(c.Tipo));
        var tractores = (await db.Tractores.AsNoTracking().ToListAsync())
            .GroupBy(t => Patentes.Normalizar(t.Patente)).ToDictionary(g => g.Key, g => Texto.Clave(g.First().Tipo));
        return viajes.Where(v =>
                (v.ChoferId is { } c && choferes.GetValueOrDefault(c) == k)
                || (v.Tractor is { Length: > 0 } tr && tractores.GetValueOrDefault(Patentes.Normalizar(tr)) == k)
                || Texto.Clave(v.Semi?.Transportista) == k)
            .ToList();
    }

    private static IQueryable<Viaje> ConsultaViajes(FletesDbContext db) => db.Viajes.AsNoTracking()
        .Include(v => v.Semi).Include(v => v.Origen).Include(v => v.Destino).Include(v => v.Vigencia)
        .OrderBy(v => v.FechaSalidaYPF).ThenBy(v => v.CartaPorte);
}
