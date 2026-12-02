using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public class MaestrosService(IDbContextFactory<FletesDbContext> dbf)
{
    public async Task<List<Semi>> SemisAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Semis.AsNoTracking().Where(s => !soloActivos || s.Activo).OrderBy(s => s.Patente).ToListAsync();
    }

    public async Task<List<Lugar>> LugaresAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Lugares.AsNoTracking().Where(l => !soloActivos || l.Activo).OrderBy(l => l.Nombre).ToListAsync();
    }

    public async Task<List<Chofer>> ChoferesAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Choferes.AsNoTracking().Where(c => !soloActivos || c.Activo).OrderBy(c => c.Nombre).ToListAsync();
    }

    public async Task GuardarChoferAsync(Chofer c)
    {
        c.Nombre = Texto.NombreLugar(c.Nombre);
        if (c.Nombre.Length == 0) throw new InvalidOperationException("El nombre es obligatorio.");
        c.Dni = string.IsNullOrWhiteSpace(c.Dni) ? null : new string(c.Dni.Where(char.IsDigit).ToArray());
        if (c.Dni is { } dni && dni.Length is < 7 or > 8)
            throw new InvalidOperationException($"El DNI de {c.Nombre} no es válido: tiene que tener 7 u 8 números.");
        await using var db = await dbf.CreateDbContextAsync();
        c.Tipo = await TransportistaValidoAsync(db, c.Tipo, $"el chofer {c.Nombre}");
        if (await db.Choferes.AnyAsync(x => x.Nombre == c.Nombre && x.Id != c.Id))
            throw new InvalidOperationException($"Ya existe el chofer {c.Nombre}.");
        if (c.Dni is not null && await db.Choferes.FirstOrDefaultAsync(x => x.Dni == c.Dni && x.Id != c.Id) is { } otro)
            throw new InvalidOperationException($"El DNI {c.Dni} ya está cargado en el chofer {otro.Nombre}.");
        if (c.Id == 0) db.Choferes.Add(c); else db.Choferes.Update(c);
        await db.SaveChangesAsync();

        // Si cambió el nombre, los viajes pendientes muestran el nuevo (los liquidados quedan como estaban).
        await db.Viajes.Where(v => v.ChoferId == c.Id && v.LiquidacionId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Chofer, c.Nombre));
    }

    public Task<Chofer> CrearChoferAsync(string nombre, string tipo) =>
        CrearAsync(new Chofer { Nombre = nombre, Tipo = tipo }, GuardarChoferAsync);

    public async Task<List<Tractor>> TractoresAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Tractores.AsNoTracking().Where(t => !soloActivos || t.Activo).OrderBy(t => t.Patente).ToListAsync();
    }

    public async Task GuardarTractorAsync(Tractor t)
    {
        t.Patente = Patentes.Normalizar(t.Patente);
        t.Descripcion = Texto.Limpio(t.Descripcion);
        if (t.Patente.Length == 0) throw new InvalidOperationException("La patente es obligatoria.");
        await using var db = await dbf.CreateDbContextAsync();
        t.Tipo = await TransportistaValidoAsync(db, t.Tipo, $"el tractor {t.Patente}");
        if (await db.Tractores.AnyAsync(x => x.Patente == t.Patente && x.Id != t.Id))
            throw new InvalidOperationException($"Ya existe el tractor {t.Patente}.");
        if (t.Id == 0) db.Tractores.Add(t); else db.Tractores.Update(t);
        await db.SaveChangesAsync();
    }

    public async Task<List<Transportista>> TransportistasAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Transportistas.AsNoTracking().Where(t => !soloActivos || t.Activo).OrderBy(t => t.Nombre).ToListAsync();
    }

    /// <summary>
    /// Tractores, semis y choferes guardan el nombre del transportista: si se renombra, se actualiza en todos
    /// (y en los viajes no hace falta, porque el viaje guarda el chofer y la patente, no el transportista).
    /// </summary>
    public async Task GuardarTransportistaAsync(Transportista t)
    {
        t.Nombre = Texto.NombreLugar(t.Nombre);
        t.Cuit = Texto.Limpio(t.Cuit);
        t.Telefono = Texto.Limpio(t.Telefono);
        if (t.Nombre.Length == 0) throw new InvalidOperationException("El nombre es obligatorio.");
        if (Texto.Clave(t.Nombre) is var k && (k == Texto.Clave(TiposChofer.Propio) || k == Texto.Clave(TiposSemi.AranaYpf) || k is "G&T" or "GYT"))
            throw new InvalidOperationException($"\"{t.Nombre}\" está reservado: los equipos de G&T se marcan como Propio.");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Transportistas.AnyAsync(x => x.Nombre == t.Nombre && x.Id != t.Id))
            throw new InvalidOperationException($"Ya existe el transportista {t.Nombre}.");
        await using var tx = await db.Database.BeginTransactionAsync();
        var anterior = t.Id == 0 ? null : await db.Transportistas.AsNoTracking().Where(x => x.Id == t.Id).Select(x => x.Nombre).FirstOrDefaultAsync();
        if (t.Id == 0) db.Transportistas.Add(t); else db.Transportistas.Update(t);
        await db.SaveChangesAsync();
        if (anterior is not null && anterior != t.Nombre)
        {
            await db.Choferes.Where(c => c.Tipo == anterior).ExecuteUpdateAsync(s => s.SetProperty(c => c.Tipo, t.Nombre));
            await db.Tractores.Where(c => c.Tipo == anterior).ExecuteUpdateAsync(s => s.SetProperty(c => c.Tipo, t.Nombre));
            await db.Semis.Where(c => c.Transportista == anterior).ExecuteUpdateAsync(s => s.SetProperty(c => c.Transportista, t.Nombre));
        }
        await tx.CommitAsync();
    }

    /// <summary>"Propio" o el nombre exacto de un transportista cargado (acepta mayúsculas/minúsculas distintas).</summary>
    private static async Task<string> TransportistaValidoAsync(FletesDbContext db, string? valor, string que)
    {
        var k = Texto.Clave(valor);
        if (k.Length == 0 || k == Texto.Clave(TiposChofer.Propio) || k is "G&T" or "GYT") return TiposChofer.Propio;
        var nombres = await db.Transportistas.AsNoTracking().Select(x => x.Nombre).ToListAsync();
        return nombres.FirstOrDefault(n => Texto.Clave(n) == k)
            ?? throw new InvalidOperationException($"El transportista \"{valor}\" de {que} no existe: cargalo primero en Transportistas.");
    }

    public async Task<List<Aditivo>> AditivosAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Aditivos.AsNoTracking().OrderBy(a => a.Nombre).ToListAsync();
    }

    public async Task GuardarAditivoAsync(Aditivo a)
    {
        a.Nombre = Texto.NombreLugar(a.Nombre);
        if (a.Nombre.Length == 0) throw new InvalidOperationException("El nombre es obligatorio.");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Aditivos.AnyAsync(x => x.Nombre == a.Nombre && x.Id != a.Id))
            throw new InvalidOperationException($"Ya existe el aditivo {a.Nombre}.");
        if (a.Id == 0) db.Aditivos.Add(a); else db.Aditivos.Update(a);
        await db.SaveChangesAsync();
    }

    public async Task<List<DestinoIsotanque>> DestinosAsync(bool soloActivos = false)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.DestinosIsotanque.AsNoTracking().Where(d => !soloActivos || d.Activo)
            .OrderByDescending(d => d.PorDefecto).ThenBy(d => d.Lugar).ThenBy(d => d.Senores).ToListAsync();
    }

    /// <summary>
    /// Un destino por lugar de entrega. Siempre queda uno solo "por defecto" (sin lugar), que es el que usan
    /// los lugares sin datos propios: si se marca otro, el anterior deja de serlo; si se desmarca el único, se mantiene.
    /// </summary>
    public async Task GuardarDestinoAsync(DestinoIsotanque d)
    {
        d.Senores = Texto.Limpio(d.Senores) ?? "";
        if (d.Senores.Length == 0) throw new InvalidOperationException("Señor/es es obligatorio.");
        d.Nombre = Texto.Limpio(d.Nombre);
        d.Domicilio = Texto.Limpio(d.Domicilio);
        d.Localidad = Texto.Limpio(d.Localidad);
        d.CodigoPostal = Texto.Limpio(d.CodigoPostal);
        d.Provincia = Texto.Limpio(d.Provincia);
        d.Telefono = Texto.Limpio(d.Telefono);
        d.CondicionIva = Texto.Limpio(d.CondicionIva);
        d.Cuit = Texto.Limpio(d.Cuit);
        if (d.Cuit is { } cuit)
        {
            var digitos = new string(cuit.Where(char.IsDigit).ToArray());
            if (digitos.Length != 11) throw new InvalidOperationException($"El CUIT de {d.Senores} tiene que tener 11 números.");
            d.Cuit = $"{digitos[..2]}-{digitos[2..10]}-{digitos[10..]}";
        }

        await using var db = await dbf.CreateDbContextAsync();
        d.Lugar = Texto.Limpio(d.Lugar);
        if (d.Lugar is { } lugar)
        {
            var nombres = await db.Lugares.AsNoTracking().Select(l => l.Nombre).ToListAsync();
            d.Lugar = nombres.FirstOrDefault(n => Texto.Clave(n) == Texto.Clave(lugar))
                ?? throw new InvalidOperationException($"El lugar \"{lugar}\" no existe: cargalo primero en Lugares.");
            if (await db.DestinosIsotanque.AnyAsync(x => x.Lugar == d.Lugar && x.Id != d.Id))
                throw new InvalidOperationException($"{d.Lugar} ya tiene sus datos cargados: editá ese destino.");
        }
        // "Por defecto" es solo el destino sin lugar (el que usan los lugares sin datos propios). Un destino con lugar
        // ya es el de ese lugar: si viene marcado (planilla con SI en toda la columna), se ignora en vez de rechazarlo.
        if (d.Lugar is not null) d.PorDefecto = false;
        if (d.PorDefecto && !d.Activo)
            throw new InvalidOperationException("El destino por defecto no puede estar inactivo: marcá otro como por defecto primero.");
        var hayOtroPorDefecto = await db.DestinosIsotanque.AnyAsync(x => x.PorDefecto && x.Id != d.Id);
        if (!d.PorDefecto && d.Lugar is null && !hayOtroPorDefecto)
            d.PorDefecto = true;   // el primero sin lugar queda como por defecto

        await using var tx = await db.Database.BeginTransactionAsync();
        if (d.PorDefecto)
            await db.DestinosIsotanque.Where(x => x.PorDefecto && x.Id != d.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.PorDefecto, false));
        if (d.Id == 0) db.DestinosIsotanque.Add(d); else db.DestinosIsotanque.Update(d);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task GuardarSemiAsync(Semi s)
    {
        s.Patente = Patentes.Normalizar(s.Patente);
        if (s.Patente.Length == 0) throw new InvalidOperationException("La patente es obligatoria.");
        await using var db = await dbf.CreateDbContextAsync();
        if (s.Transportista is not null)
        {
            s.Transportista = await TransportistaValidoAsync(db, s.Transportista, $"el semi {s.Patente}");
            if (s.Transportista == TiposChofer.Propio) s.Transportista = null;
        }
        s.EsSubcontratado = s.Transportista is not null;
        if (await db.Semis.AnyAsync(x => x.Patente == s.Patente && x.Id != s.Id))
            throw new InvalidOperationException($"Ya existe el semi {s.Patente}.");
        if (s.Id == 0) db.Semis.Add(s); else db.Semis.Update(s);
        await db.SaveChangesAsync();
    }

    public async Task GuardarLugarAsync(Lugar l)
    {
        l.Nombre = Texto.NombreLugar(l.Nombre);
        if (l.Nombre.Length == 0) throw new InvalidOperationException("El nombre es obligatorio.");
        if (!TiposMovimiento.Todos.Contains(l.TipoMovimientoComoOrigen))
            throw new InvalidOperationException("Elegí un tipo de movimiento válido.");
        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Lugares.AnyAsync(x => x.Nombre == l.Nombre && x.Id != l.Id))
            throw new InvalidOperationException($"Ya existe el lugar {l.Nombre}.");
        var anterior = l.Id == 0 ? null : await db.Lugares.AsNoTracking().Where(x => x.Id == l.Id).Select(x => x.Nombre).FirstOrDefaultAsync();
        if (l.Id == 0) db.Lugares.Add(l); else db.Lugares.Update(l);
        await db.SaveChangesAsync();
        // El destino de la carta de porte guarda el nombre del lugar: si se renombra, lo sigue.
        if (anterior is not null && anterior != l.Nombre)
            await db.DestinosIsotanque.Where(d => d.Lugar == anterior).ExecuteUpdateAsync(u => u.SetProperty(d => d.Lugar, l.Nombre));
    }

    public Task<Semi> CrearSemiAsync(string patente, bool esAranaYpf) =>
        CrearAsync(new Semi { Patente = patente, EsAranaYPF = esAranaYpf }, GuardarSemiAsync);

    public Task<Lugar> CrearLugarAsync(string nombre) =>
        CrearAsync(new Lugar { Nombre = nombre, TipoMovimientoComoOrigen = TipoPorDefecto(nombre) }, GuardarLugarAsync);

    /// <summary>Misma regla que tenía el Excel para clasificar el movimiento según el origen.</summary>
    public static string TipoPorDefecto(string nombre) => Texto.NombreLugar(nombre) switch
    {
        "CILE" => TiposMovimiento.Devolucion,
        "EXOLGAN" or "PUERTO BS AS" => TiposMovimiento.Puerto,
        _ => TiposMovimiento.Cile
    };

    private static async Task<T> CrearAsync<T>(T entidad, Func<T, Task> guardar)
    {
        await guardar(entidad);
        return entidad;
    }
}
