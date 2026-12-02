using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Datos operativos de uno de los dos tramos de un viaje dividido.</summary>
public record DatosTramoViaje(int Orden, int OrigenId, int DestinoId, string? Tractor, int SemiId, int? ChoferId, int? Km = null);

public class ViajesService(IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos)
{
    public async Task<List<Viaje>> PendientesAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Viajes.AsNoTracking()
            .Include(v => v.Semi).Include(v => v.Origen).Include(v => v.Destino).Include(v => v.Vigencia)
            .Include(v => v.Tramos)
            .Where(v => v.LiquidacionId == null)
            .OrderByDescending(v => v.FechaSalidaYPF).ThenBy(v => v.CartaPorte)
            .ToListAsync();
    }

    public async Task<int> ContarPendientesAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Viajes.CountAsync(v => v.LiquidacionId == null);
    }

    public async Task<Viaje?> ObtenerAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Viajes.AsNoTracking()
            .Include(v => v.Semi).Include(v => v.Origen).Include(v => v.Destino)
            .Include(v => v.Tramos).ThenInclude(t => t.Origen)
            .Include(v => v.Tramos).ThenInclude(t => t.Destino)
            .Include(v => v.Tramos).ThenInclude(t => t.Semi)
            .FirstOrDefaultAsync(v => v.Id == id);
    }

    /// <summary>Guarda los datos editados de un viaje pendiente y lo recalcula.</summary>
    public async Task GuardarAsync(Viaje datos, IReadOnlyList<DatosTramoViaje>? tramos = null)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var v = await db.Viajes.FirstAsync(x => x.Id == datos.Id);
        if (v.LiquidacionId is not null) throw new InvalidOperationException("El viaje ya está liquidado: no se puede modificar.");
        if (datos.FechaSalidaYPF < datos.FechaPedido) throw new InvalidOperationException("La salida no puede ser anterior al pedido.");

        var cp = datos.CartaPorte.Trim();
        if (await db.Viajes.AnyAsync(x => x.CartaPorte == cp && x.Id != v.Id))
            throw new InvalidOperationException($"Ya existe otro viaje con la carta de porte {cp}.");

        v.CartaPorte = cp;
        v.FechaPedido = datos.FechaPedido;
        v.FechaSalidaYPF = datos.FechaSalidaYPF;
        v.HoraSalida = datos.HoraSalida;
        v.Tractor = Texto.Limpio(datos.Tractor)?.ToUpperInvariant();
        v.SemiId = datos.SemiId;
        v.ChoferId = datos.ChoferId;
        v.Chofer = datos.ChoferId is { } cid ? (await db.Choferes.FirstAsync(c => c.Id == cid)).Nombre : null;
        v.OrigenId = datos.OrigenId;
        v.DestinoId = datos.DestinoId;
        v.Km = datos.Km is > 0 ? datos.Km : null;
        v.Isotanque = Texto.Limpio(datos.Isotanque);
        v.Denominacion = Texto.Limpio(datos.Denominacion);
        v.CileNro = Texto.Limpio(datos.CileNro);
        v.ReporteLavadero = Texto.Limpio(datos.ReporteLavadero);
        v.Observaciones = Texto.Limpio(datos.Observaciones);
        v.FechaModificacion = DateTime.Now;

        await ReemplazarTramosAsync(db, v, tramos);

        var t = await TarifaSnapshot.CargarAsync(db);
        var semi = await db.Semis.FirstAsync(s => s.Id == v.SemiId);
        var origen = await db.Lugares.FirstAsync(l => l.Id == v.OrigenId);
        var ciclo = v.CicloId is { } cicloId ? await db.Ciclos.FirstOrDefaultAsync(c => c.Id == cicloId) : null;
        if (ciclo is not null) CorregirCiclo(ciclo, v);
        bool? salioEnArana = ciclo is not null && (await CalculoViajeService.SalioEnAranaAsync(db, [ciclo])).TryGetValue(ciclo.Id, out var enArana)
            ? enArana : null;
        calculo.Calcular(v, semi, origen, t, ciclo, salioEnArana);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>
    /// Si el viaje viene de Isotanques, la corrección se copia al ciclo del isotanque para que las dos pantallas digan lo mismo
    /// (y el próximo paso del ciclo no vuelva a poner el dato viejo).
    /// </summary>
    private static void CorregirCiclo(IsotanqueCiclo c, Viaje v)
    {
        if (v.Rol == RolesViaje.Retiro)
        {
            c.CartaPorteRetiro = v.CartaPorte;
            var pedidoRecortado = c.FechaPedido > v.FechaSalidaYPF ? v.FechaSalidaYPF : c.FechaPedido;
            if (v.FechaPedido != pedidoRecortado) c.FechaPedido = v.FechaPedido;
            c.PlantaId = v.DestinoId;
            if (c.FechaIngresoPlanta is not null) c.FechaIngresoPlanta = v.FechaSalidaYPF;
            else c.FechaRetiro = v.FechaSalidaYPF;
            if (c.FechaSalidaVacio is not null) c.HoraSalidaVacio = v.HoraSalida;
            else v.HoraSalida = null;
        }
        else if (v.Rol == RolesViaje.Devolucion)
        {
            c.CartaPorteDevolucion = v.CartaPorte;
            c.LugarDevolucionId = v.DestinoId;
            c.FechaSalidaVacio = v.FechaPedido;
            c.FechaDevuelto = v.FechaSalidaYPF;
            c.ReporteLavadero = Texto.Limpio(v.ReporteLavadero)?.ToUpperInvariant();
            v.HoraSalida = null;
        }
    }

    /// <summary>
    /// Alta manual de un viaje de abastecimiento puerto → Exologística. Si recibe dos tramos, el viaje YPF sigue siendo uno
    /// (y se calcula por la ruta completa), mientras que los tramos quedan como control interno de choferes/equipos.
    /// </summary>
    public async Task<int> CrearAsync(Viaje datos, IReadOnlyList<DatosTramoViaje>? tramos = null)
    {
        var cp = Texto.Limpio(datos.CartaPorte) ?? throw new InvalidOperationException("Escribí el número de carta de porte.");
        if (datos.FechaSalidaYPF < datos.FechaPedido) throw new InvalidOperationException("El ingreso no puede ser anterior al pedido.");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Viajes.AnyAsync(v => v.CartaPorte == cp)
            || await db.Ciclos.AnyAsync(c => c.CartaPorteRetiro == cp || c.CartaPorteDevolucion == cp)
            || await db.CartasSueltas.AnyAsync(s => s.Numero == cp && s.ViajeId != null))
            throw new InvalidOperationException($"La carta de porte {cp} ya está usada.");

        var v = new Viaje
        {
            CartaPorte = cp, FechaPedido = datos.FechaPedido, FechaSalidaYPF = datos.FechaSalidaYPF, HoraSalida = datos.HoraSalida,
            Tractor = Texto.Limpio(datos.Tractor)?.ToUpperInvariant(), SemiId = datos.SemiId, ChoferId = datos.ChoferId,
            Chofer = datos.ChoferId is { } cid ? (await db.Choferes.FirstAsync(c => c.Id == cid)).Nombre : null,
            OrigenId = datos.OrigenId, DestinoId = datos.DestinoId, Km = datos.Km is > 0 ? datos.Km : null,
            Isotanque = Texto.Limpio(datos.Isotanque)?.ToUpperInvariant(), Denominacion = Texto.Limpio(datos.Denominacion),
            CileNro = Texto.Limpio(datos.CileNro)?.ToUpperInvariant(),
            Observaciones = Texto.Limpio(datos.Observaciones)
        };

        await AgregarTramosAsync(db, v, tramos);
        var t = await TarifaSnapshot.CargarAsync(db);
        calculo.Calcular(v, await db.Semis.FirstAsync(s => s.Id == v.SemiId), await db.Lugares.FirstAsync(l => l.Id == v.OrigenId), t);
        db.Viajes.Add(v);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
        return v.Id;
    }

    public async Task EliminarAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var v = await db.Viajes.FirstAsync(x => x.Id == id);
        if (v.LiquidacionId is not null) throw new InvalidOperationException("El viaje ya está liquidado: no se puede eliminar.");
        if (v.CicloId is not null)
            throw new InvalidOperationException("Este viaje lo generó el ciclo de un isotanque: para eliminarlo, deshacé el paso desde Isotanques.");
        // Si salió de una carta suelta, la carta queda de nuevo "a completar".
        foreach (var suelta in await db.CartasSueltas.Where(s => s.ViajeId == id).ToListAsync()) suelta.ViajeId = null;
        db.Viajes.Remove(v);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    private static async Task ReemplazarTramosAsync(FletesDbContext db, Viaje v, IReadOnlyList<DatosTramoViaje>? tramos)
    {
        if (tramos is null) return; // edición vieja/no relacionada: conserva lo ya guardado
        var existentes = await db.ViajeTramos.Where(t => t.ViajeId == v.Id).ToListAsync();
        if (existentes.Count > 0) db.ViajeTramos.RemoveRange(existentes);
        await AgregarTramosAsync(db, v, tramos);
    }

    private static async Task AgregarTramosAsync(FletesDbContext db, Viaje v, IReadOnlyList<DatosTramoViaje>? tramos)
    {
        if (tramos is null || tramos.Count == 0) return;
        if (tramos.Count != 2) throw new InvalidOperationException("Un viaje dividido tiene que tener exactamente dos tramos.");

        var ordenados = tramos.OrderBy(t => t.Orden).ToList();
        if (ordenados[0].Orden != 1 || ordenados[1].Orden != 2)
            throw new InvalidOperationException("Los tramos del viaje tienen que ser 1 y 2.");
        if (ordenados[0].OrigenId != v.OrigenId || ordenados[1].DestinoId != v.DestinoId || ordenados[0].DestinoId != ordenados[1].OrigenId)
            throw new InvalidOperationException("Los dos tramos tienen que formar la ruta completa del viaje.");
        if (ordenados.Any(t => t.OrigenId == 0 || t.DestinoId == 0 || t.OrigenId == t.DestinoId || t.SemiId == 0))
            throw new InvalidOperationException("Completá origen, destino y semi de los dos tramos.");
        if (ordenados.Any(t => t.Km.HasValue && t.Km.Value <= 0))
            throw new InvalidOperationException("Los km de cada tramo tienen que ser mayores a cero o quedar vacíos.");

        // Para el Excel/liquidación YPF el equipo que queda en el viaje comercial es el del segundo tramo,
        // es decir, el que completa la entrega en Exologística.
        var segundo = ordenados[1];
        v.Tractor = Texto.Limpio(segundo.Tractor)?.ToUpperInvariant();
        v.SemiId = segundo.SemiId;
        v.ChoferId = segundo.ChoferId;
        v.Chofer = segundo.ChoferId is { } cid2 ? (await db.Choferes.FirstAsync(c => c.Id == cid2)).Nombre : null;

        foreach (var d in ordenados)
        {
            var chofer = d.ChoferId is { } cid ? (await db.Choferes.FirstAsync(c => c.Id == cid)).Nombre : null;
            v.Tramos.Add(new ViajeTramo
            {
                Orden = d.Orden,
                OrigenId = d.OrigenId,
                DestinoId = d.DestinoId,
                Tractor = Texto.Limpio(d.Tractor)?.ToUpperInvariant(),
                SemiId = d.SemiId,
                ChoferId = d.ChoferId,
                Chofer = chofer,
                Km = d.Km is > 0 ? d.Km : null
            });
        }
    }
}
