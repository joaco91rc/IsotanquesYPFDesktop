using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Un viaje liquidado encontrado para reclamarle estadía, con lo que ya se cobró y los reclamos que tiene.</summary>
public record ViajeParaReclamo(Viaje Viaje, int LiquidacionNumero, long ValorDiaSugeridoCent, string? Concepto, int DiasYaReclamados, bool TieneReclamoPendiente);

/// <summary>
/// Reclamo de estadías: sobre viajes ya liquidados se cargan los días que se reclaman, se valorizan con la estadía de la
/// tarifa del viaje (se puede cambiar el valor) y entran en la próxima liquidación como "Estadía reclamada".
/// </summary>
public class ReclamosEstadiaService(IDbContextFactory<FletesDbContext> dbf, AppEvents eventos)
{
    /// <summary>Viajes liquidados (no anulados) por carta de porte o isotanque. Sin importar espacios ni guiones.</summary>
    public async Task<List<ViajeParaReclamo>> BuscarViajesAsync(string? texto)
    {
        var k = Clave(texto);
        if (k.Length < 3) return [];
        await using var db = await dbf.CreateDbContextAsync();
        var candidatos = await db.Viajes.AsNoTracking()
            .Include(v => v.Origen).Include(v => v.Destino).Include(v => v.Semi).Include(v => v.Vigencia).Include(v => v.Liquidacion)
            .Where(v => v.LiquidacionId != null && v.Liquidacion!.Estado != EstadosLiquidacion.Anulada)
            .OrderByDescending(v => v.FechaSalidaYPF).Take(5000).ToListAsync();
        var encontrados = candidatos.Where(v => Clave(v.CartaPorte).Contains(k) || Clave(v.Isotanque).Contains(k)).Take(60).ToList();
        if (encontrados.Count == 0) return [];

        var ids = encontrados.Select(v => v.Id).ToList();
        var reclamos = await db.ReclamosEstadia.AsNoTracking().Where(r => ids.Contains(r.ViajeId)).ToListAsync();
        var t = await TarifaSnapshot.CargarAsync(db);
        return encontrados.Select(v =>
        {
            var (valor, concepto) = ValorDia(t, v);
            var suyos = reclamos.Where(r => r.ViajeId == v.Id).ToList();
            return new ViajeParaReclamo(v, v.Liquidacion?.Numero ?? 0, valor, concepto, suyos.Sum(r => r.Dias), suyos.Any(r => r.LiquidacionId == null));
        }).ToList();
    }

    /// <summary>Todos los reclamos: primero los que entran en la próxima liquidación.</summary>
    public async Task<List<ReclamoEstadia>> ListarAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await Consulta(db).OrderBy(r => r.LiquidacionId != null).ThenByDescending(r => r.FechaAlta).ToListAsync();
    }

    public async Task<int> ContarPendientesAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.ReclamosEstadia.CountAsync(r => r.LiquidacionId == null);
    }

    public async Task<int> GuardarAsync(ReclamoEstadia datos)
    {
        if (datos.Dias <= 0) throw new InvalidOperationException("Poné cuántos días se reclaman.");
        if (datos.ValorDiaCent <= 0) throw new InvalidOperationException("Poné el valor del día de estadía.");
        await using var db = await dbf.CreateDbContextAsync();
        var viaje = await db.Viajes.Include(v => v.Liquidacion).FirstOrDefaultAsync(v => v.Id == datos.ViajeId)
            ?? throw new InvalidOperationException("El viaje ya no existe.");
        if (viaje.LiquidacionId is null || viaje.Liquidacion?.Estado == EstadosLiquidacion.Anulada)
            throw new InvalidOperationException("Solo se reclama estadía sobre viajes ya liquidados.");
        var r = datos.Id == 0 ? new ReclamoEstadia { ViajeId = datos.ViajeId } : await db.ReclamosEstadia.FirstAsync(x => x.Id == datos.Id);
        if (r.LiquidacionId is not null) throw new InvalidOperationException("Este reclamo ya se liquidó: no se puede cambiar.");
        if (await db.ReclamosEstadia.AnyAsync(x => x.ViajeId == datos.ViajeId && x.LiquidacionId == null && x.Id != r.Id))
            throw new InvalidOperationException($"La carta {viaje.CartaPorte} ya tiene un reclamo para la próxima liquidación: corregí ese.");
        r.Dias = datos.Dias;
        r.ValorDiaCent = datos.ValorDiaCent;
        r.ImporteCent = datos.Dias * datos.ValorDiaCent;
        r.Concepto = datos.Concepto;
        r.Motivo = Texto.Limpio(datos.Motivo);
        if (r.Id == 0) db.ReclamosEstadia.Add(r);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
        return r.Id;
    }

    public async Task EliminarAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var r = await db.ReclamosEstadia.FirstAsync(x => x.Id == id);
        if (r.LiquidacionId is not null) throw new InvalidOperationException("Este reclamo ya se liquidó: no se puede eliminar.");
        db.ReclamosEstadia.Remove(r);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    internal static IQueryable<ReclamoEstadia> Consulta(FletesDbContext db) => db.ReclamosEstadia.AsNoTracking()
        .Include(r => r.Liquidacion)
        .Include(r => r.Viaje).ThenInclude(v => v!.Origen)
        .Include(r => r.Viaje).ThenInclude(v => v!.Destino)
        .Include(r => r.Viaje).ThenInclude(v => v!.Liquidacion);

    /// <summary>
    /// Valor de un día de estadía con la tarifa del viaje: "Estadía devolución" para las devoluciones y "Estadía CILE"
    /// para el resto (si la vigencia no tiene estadía de devolución, la de CILE, igual que el cálculo de los viajes).
    /// </summary>
    private static (long Valor, string? Concepto) ValorDia(TarifaSnapshot t, Viaje v)
    {
        var vig = v.VigenciaId ?? t.VigenciaPara(v.FechaSalidaYPF)?.Id;
        if (vig is null) return (0, null);
        if (v.TipoMovimiento == TiposMovimiento.Devolucion && t.Concepto(vig.Value, TiposConcepto.EstadiaDevolucion) is { } dev)
            return (dev, TiposConcepto.EstadiaDevolucion);
        return t.Concepto(vig.Value, TiposConcepto.EstadiaCile) is { } cile ? (cile, TiposConcepto.EstadiaCile) : (0, null);
    }

    private static string Clave(string? s) => Texto.Clave(s).Replace(" ", "").Replace("-", "").Replace(".", "");
}
