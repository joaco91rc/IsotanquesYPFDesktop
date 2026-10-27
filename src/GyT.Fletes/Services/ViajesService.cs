using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public class ViajesService(IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos)
{
    public async Task<List<Viaje>> PendientesAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Viajes.AsNoTracking()
            .Include(v => v.Semi).Include(v => v.Origen).Include(v => v.Destino).Include(v => v.Vigencia)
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
        return await db.Viajes.AsNoTracking().Include(v => v.Semi).Include(v => v.Origen).Include(v => v.Destino)
            .FirstOrDefaultAsync(v => v.Id == id);
    }

    /// <summary>Guarda los datos editados de un viaje pendiente y lo recalcula.</summary>
    public async Task GuardarAsync(Viaje datos)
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
        v.SemiId = datos.SemiId;
        v.OrigenId = datos.OrigenId;
        v.DestinoId = datos.DestinoId;
        v.Km = datos.Km is > 0 ? datos.Km : null;
        v.Tractor = Texto.Limpio(datos.Tractor)?.ToUpperInvariant();
        v.ChoferId = datos.ChoferId;
        v.Chofer = datos.ChoferId is { } cid ? (await db.Choferes.FirstAsync(c => c.Id == cid)).Nombre : null;
        v.Isotanque = Texto.Limpio(datos.Isotanque);
        v.Denominacion = Texto.Limpio(datos.Denominacion);
        v.CileNro = Texto.Limpio(datos.CileNro);
        v.ReporteLavadero = Texto.Limpio(datos.ReporteLavadero);
        v.Observaciones = Texto.Limpio(datos.Observaciones);
        v.FechaModificacion = DateTime.Now;

        var t = await TarifaSnapshot.CargarAsync(db);
        var semi = await db.Semis.FirstAsync(s => s.Id == v.SemiId);
        var origen = await db.Lugares.FirstAsync(l => l.Id == v.OrigenId);
        var ciclo = v.CicloId is { } cicloId ? await db.Ciclos.FirstOrDefaultAsync(c => c.Id == cicloId) : null;
        if (ciclo is not null) CorregirCiclo(ciclo, v);
        calculo.Calcular(v, semi, origen, t, ciclo);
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
            // El viaje puede tener el pedido "recortado" a la fecha de carga (se movió antes de su fecha de pedido):
            // solo se copia al isotanque si el usuario lo cambió de verdad.
            var pedidoRecortado = c.FechaPedido > v.FechaSalidaYPF ? v.FechaSalidaYPF : c.FechaPedido;
            if (v.FechaPedido != pedidoRecortado) c.FechaPedido = v.FechaPedido;
            c.PlantaId = v.DestinoId;
            // La fecha de carga del viaje es la entrada a YPF; si todavía no entró, es la fecha de retiro.
            if (c.FechaIngresoPlanta is not null) c.FechaIngresoPlanta = v.FechaSalidaYPF;
            else c.FechaRetiro = v.FechaSalidaYPF;
            // La hora es la de salida vacío: solo se corrige si ya salió (si no, la pone el paso "Salió vacío").
            if (c.FechaSalidaVacio is not null) c.HoraSalidaVacio = v.HoraSalida;
            else v.HoraSalida = null;
        }
        else if (v.Rol == RolesViaje.Devolucion)
        {
            c.CartaPorteDevolucion = v.CartaPorte;
            c.LugarDevolucionId = v.DestinoId;
            c.FechaSalidaVacio = v.FechaPedido;      // pedido de la carta de devolución = salida vacío de YPF
            c.FechaDevuelto = v.FechaSalidaYPF;      // fecha de carga = devolución
            c.ReporteLavadero = Texto.Limpio(v.ReporteLavadero)?.ToUpperInvariant();
            v.HoraSalida = null;                     // la de 14 hs nunca va en la devolución
        }
    }

    /// <summary>Alta manual de un viaje (se usa para el abastecimiento puerto → Exologística).</summary>
    public async Task<int> CrearAsync(Viaje datos)
    {
        var cp = Texto.Limpio(datos.CartaPorte) ?? throw new InvalidOperationException("Escribí el número de carta de porte.");
        if (datos.FechaSalidaYPF < datos.FechaPedido) throw new InvalidOperationException("El ingreso no puede ser anterior al pedido.");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Viajes.AnyAsync(v => v.CartaPorte == cp)
            || await db.Ciclos.AnyAsync(c => c.CartaPorteRetiro == cp || c.CartaPorteDevolucion == cp))
            throw new InvalidOperationException($"La carta de porte {cp} ya está usada.");

        var v = new Viaje
        {
            CartaPorte = cp, FechaPedido = datos.FechaPedido, FechaSalidaYPF = datos.FechaSalidaYPF, HoraSalida = datos.HoraSalida,
            SemiId = datos.SemiId, OrigenId = datos.OrigenId, DestinoId = datos.DestinoId, Km = datos.Km is > 0 ? datos.Km : null,
            Tractor = Texto.Limpio(datos.Tractor)?.ToUpperInvariant(), ChoferId = datos.ChoferId,
            Chofer = datos.ChoferId is { } cid ? (await db.Choferes.FirstAsync(c => c.Id == cid)).Nombre : null,
            Isotanque = Texto.Limpio(datos.Isotanque)?.ToUpperInvariant(), Denominacion = Texto.Limpio(datos.Denominacion),
            CileNro = Texto.Limpio(datos.CileNro)?.ToUpperInvariant(),
            Observaciones = Texto.Limpio(datos.Observaciones)
        };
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
        db.Viajes.Remove(v);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }
}
