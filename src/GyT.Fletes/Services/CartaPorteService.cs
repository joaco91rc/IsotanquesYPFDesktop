using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Una carta a imprimir: el ciclo y si es la de retiro o la de devolución.</summary>
/// <summary>Una carta: la de retiro o devolución de un ciclo, o una carta suelta (SueltaId &gt; 0, sin ciclo).</summary>
public readonly record struct CartaRef(int CicloId, bool Retiro, int SueltaId = 0)
{
    public static CartaRef Suelta(int id) => new(0, false, id);
    public bool EsSuelta => SueltaId > 0;
}

/// <summary>Lo que devuelve el diálogo de cartas en lote: qué cartas se generaron y si hay que imprimirlas.</summary>
public record ResultadoLoteCartas(List<CartaRef> Cartas, ModoCarta Modo);

/// <summary>Resultado del diálogo de carta suelta: la carta y qué hacer con ella (imprimir ya, cola o ya impresa).</summary>
public record ResultadoCartaSuelta(int Id, ModoCarta Modo);

/// <summary>Qué hacer con una carta recién generada.</summary>
public enum ModoCarta
{
    /// <summary>Abrir la impresión ya.</summary>
    Imprimir,
    /// <summary>Dejarla en la cola de impresión (Cartas de porte › Imprimir cola) para imprimir varias juntas después.</summary>
    Cola,
    /// <summary>Se imprimió por otro lado (a mano, otra PC): solo se registra.</summary>
    YaImpresa
}

/// <summary>Lo que se mandó a imprimir desde Isotanques o desde Cartas de porte (lo lee la pantalla de impresión).</summary>
public class ColaImpresionCartas
{
    public List<CartaRef> Cartas { get; private set; } = [];
    public void Poner(IEnumerable<CartaRef> cartas) => Cartas = cartas.ToList();
}

public record CartaEmitida(
    int CicloId, bool Retiro, string Numero, DateOnly Fecha, string Isotanque, string Aditivo,
    string Destino, string EstadoCiclo, DateTime? Impresa, int Impresiones, string? Interno = null,
    int AditivoId = 0, int? DestinoId = null, bool Lleno = false, bool Reingreso = false,
    int SueltaId = 0, string? TipoSuelta = null, string? Origen = null)
{
    public bool EsSuelta => SueltaId > 0;
    public string Tipo => EsSuelta ? TipoSuelta ?? "Extraordinaria"
        : Retiro ? (Reingreso ? "Retiro del lavadero" : "Retiro") : Lleno ? "Devolución lleno" : "Devolución";
    public CartaRef Ref => new(CicloId, Retiro, SueltaId);
}

/// <summary>Bloque "Señor/es" del remito: sale del destino del lugar donde se entrega el isotanque.</summary>
public record DestinatarioCarta(
    string Senores, string? Nombre, string? Domicilio, string? Localidad, string? Cuit,
    string? Telefono, string? CodigoPostal, string? Provincia, string? CondicionIva)
{
    public static DestinatarioCarta De(DestinoIsotanque d) =>
        new(d.Senores, d.Nombre, d.Domicilio, d.Localidad, d.Cuit, d.Telefono, d.CodigoPostal, d.Provincia, d.CondicionIva);

    /// <summary>Respaldo si no hay ningún destino cargado: los datos que estaban en Configuración.</summary>
    public static DestinatarioCarta De(ConfigCartaPorte c) =>
        new(c.Senores, c.Nombre, c.Domicilio, c.Localidad, c.Cuit, c.Telefono, c.CodigoPostal, c.Provincia, c.CondicionIva);
}

public record DatosCarta(
    string Numero, bool EsRetiro, DateOnly Fecha, string LugarCarga, string LugarEntrega,
    string Isotanque, string Aditivo, bool Peligrosa, bool Calienta, ConfigCartaPorte Config,
    DestinatarioCarta Destinatario, string? Codigo = null, string? Interno = null, bool DevolucionLleno = false, string? TituloSuelta = null)
{
    /// <summary>Viaja lleno: el retiro, la devolución al lavadero de un isotanque que YPF rechazó o una carta suelta "lleno".</summary>
    public bool Lleno => EsRetiro || DevolucionLleno;
    public string Titulo => TituloSuelta
        ?? (EsRetiro ? "Retiro de isotanque lleno" : DevolucionLleno ? "Devolución de isotanque lleno (al lavadero)" : "Devolución de isotanque vacío");

    /// <summary>
    /// Aviso para el chofer en la carta de retiro (lleno): si el aditivo calienta no descarga en el día y hay que dejarlo
    /// calentando; si no, en principio descarga en el día y pasa primero por la balanza. Las devoluciones (vacío) no llevan.
    /// </summary>
    public string? Leyenda => !EsRetiro ? null
        : Calienta ? Config.LeyendaCalienta
        : Config.LeyendaDescargaEnElDia;
}

/// <summary>Arma lo que se imprime sobre el remito preimpreso y controla el talonario (CAI y numeración).</summary>
public class CartaPorteService(IDbContextFactory<FletesDbContext> dbf, AppSettings settings, AppEvents eventos, TalonariosService talonarios, CalculoViajeService calculo)
{
    /// <summary>Cola de impresión: cartas generadas que todavía nadie imprimió (ni se marcaron como impresas aparte).</summary>
    public async Task<List<CartaRef>> ColaAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var retiros = await db.Ciclos.AsNoTracking().Where(c => c.CartaPorteRetiro != null && c.ImpresaRetiro == null)
            .Select(c => new CartaRef(c.Id, true)).ToListAsync();
        var devoluciones = await db.Ciclos.AsNoTracking().Where(c => c.CartaPorteDevolucion != null && c.ImpresaDevolucion == null)
            .Select(c => new CartaRef(c.Id, false)).ToListAsync();
        var sueltas = await db.CartasSueltas.AsNoTracking().Where(c => c.Impresa == null).Select(c => CartaRef.Suelta(c.Id)).ToListAsync();
        return retiros.Concat(devoluciones).Concat(sueltas).ToList();
    }

    public async Task<int> ContarColaAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.CountAsync(c => c.CartaPorteRetiro != null && c.ImpresaRetiro == null)
             + await db.Ciclos.CountAsync(c => c.CartaPorteDevolucion != null && c.ImpresaDevolucion == null)
             + await db.CartasSueltas.CountAsync(c => c.Impresa == null);
    }

    public ConfigCartaPorte Config => settings.CartaPorte;

    public async Task<DatosCarta> ArmarAsync(int cicloId, bool retiro)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.Ciclos.AsNoTracking().Include(x => x.Aditivo).FirstAsync(x => x.Id == cicloId);
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id);
        var destinos = await db.DestinosIsotanque.AsNoTracking().Where(d => d.Activo).ToListAsync();

        // Señor/es = a quién se le entrega: la planta en el retiro, el lugar de devolución en la devolución.
        // Si ese lugar no tiene datos propios, va el destino por defecto (YPF S.A.).
        var entrega = retiro ? c.PlantaId : c.LugarDevolucionId;
        var nombreEntrega = entrega is { } ie && lugares.TryGetValue(ie, out var le) ? Texto.Clave(le.Nombre) : null;
        var destino = destinos.FirstOrDefault(d => nombreEntrega is not null && d.Lugar is not null && Texto.Clave(d.Lugar) == nombreEntrega)
                      ?? destinos.FirstOrDefault(d => d.PorDefecto);
        var destinatario = destino is null ? DestinatarioCarta.De(Config) : DestinatarioCarta.De(destino);
        string Lugar(int? id) => id is { } i && lugares.TryGetValue(i, out var l)
            ? (string.IsNullOrWhiteSpace(l.Domicilio) ? l.Nombre : $"{l.Nombre} - {l.Domicilio}") : "";

        if (retiro)
        {
            if (c.CartaPorteRetiro is null) throw new InvalidOperationException("Este isotanque todavía no tiene carta de porte de retiro.");
            return new DatosCarta(c.CartaPorteRetiro, true, c.FechaRetiro ?? DateOnly.FromDateTime(DateTime.Today),
                Lugar(c.LugarRetiroId), Lugar(c.PlantaId), c.Isotanque, c.Aditivo?.Nombre ?? "",
                c.Aditivo?.CargaPeligrosa == true, c.Aditivo?.RequiereCalentamiento == true, Config, destinatario, c.CodigoYpf, c.Interno);
        }
        if (c.CartaPorteDevolucion is null) throw new InvalidOperationException("Este isotanque todavía no tiene carta de porte de devolución.");
        return new DatosCarta(c.CartaPorteDevolucion, false, c.FechaDevolucionProgramada ?? DateOnly.FromDateTime(DateTime.Today),
            Config.LugarCargaDevolucion ?? Lugar(c.PlantaId), Lugar(c.LugarDevolucionId), c.Isotanque, c.Aditivo?.Nombre ?? "",
            c.Aditivo?.CargaPeligrosa == true, c.Aditivo?.RequiereCalentamiento == true, Config, destinatario, c.CodigoYpf, c.Interno, c.DevolucionLleno);
    }

    /// <summary>Datos de varias cartas, ordenadas por número (el mismo orden que el talonario).</summary>
    public async Task<List<DatosCarta>> ArmarVariasAsync(IEnumerable<CartaRef> cartas)
    {
        var lista = new List<DatosCarta>();
        foreach (var c in cartas.Distinct()) lista.Add(c.EsSuelta ? await ArmarSueltaAsync(c.SueltaId) : await ArmarAsync(c.CicloId, c.Retiro));
        return lista.OrderBy(d => Numero(d.Numero) ?? int.MaxValue).ThenBy(d => d.Numero).ToList();
    }

    /// <summary>Registra que se mandaron a imprimir (fecha y cantidad de veces).</summary>
    public async Task MarcarImpresasAsync(IEnumerable<CartaRef> cartas)
    {
        await using var db = await dbf.CreateDbContextAsync();
        foreach (var c in cartas.Distinct())
        {
            if (c.EsSuelta)
            {
                if (await db.CartasSueltas.FirstOrDefaultAsync(x => x.Id == c.SueltaId) is { } cs) { cs.Impresa = DateTime.Now; cs.Impresiones++; }
                continue;
            }
            var ciclo = await db.Ciclos.FirstOrDefaultAsync(x => x.Id == c.CicloId);
            if (ciclo is null) continue;
            if (c.Retiro) { ciclo.ImpresaRetiro = DateTime.Now; ciclo.ImpresionesRetiro++; }
            else { ciclo.ImpresaDevolucion = DateTime.Now; ciclo.ImpresionesDevolucion++; }
        }
        await db.SaveChangesAsync();
        eventos.NotificarCambios();   // actualiza el contador de la cola en el menú
    }

    /// <summary>
    /// Cartas que se imprimieron por fuera de la app (a mano, otra PC): salen de la cola sin pasar por la impresión.
    /// Quedan como "Impresa aparte" (fecha de hoy, 0 impresiones desde la app). Las ya impresas no se tocan.
    /// </summary>
    public async Task<int> MarcarImpresasAparteAsync(IEnumerable<CartaRef> cartas)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var n = 0;
        foreach (var c in cartas.Distinct())
        {
            if (c.EsSuelta)
            {
                if (await db.CartasSueltas.FirstOrDefaultAsync(x => x.Id == c.SueltaId) is { Impresa: null } cs) { cs.Impresa = DateTime.Now; cs.Impresiones = 0; n++; }
                continue;
            }
            var ciclo = await db.Ciclos.FirstOrDefaultAsync(x => x.Id == c.CicloId);
            if (ciclo is null) continue;
            if (c.Retiro && ciclo.CartaPorteRetiro is not null && ciclo.ImpresaRetiro is null) { ciclo.ImpresaRetiro = DateTime.Now; ciclo.ImpresionesRetiro = 0; n++; }
            if (!c.Retiro && ciclo.CartaPorteDevolucion is not null && ciclo.ImpresaDevolucion is null) { ciclo.ImpresaDevolucion = DateTime.Now; ciclo.ImpresionesDevolucion = 0; n++; }
        }
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
        return n;
    }

    /// <summary>Vuelve a poner cartas en la cola de impresión (por si se marcaron como impresas por error).</summary>
    public async Task VolverAColaAsync(IEnumerable<CartaRef> cartas)
    {
        await using var db = await dbf.CreateDbContextAsync();
        foreach (var c in cartas.Distinct())
        {
            if (c.EsSuelta)
            {
                if (await db.CartasSueltas.FirstOrDefaultAsync(x => x.Id == c.SueltaId) is { } cs) { cs.Impresa = null; cs.Impresiones = 0; }
                continue;
            }
            var ciclo = await db.Ciclos.FirstOrDefaultAsync(x => x.Id == c.CicloId);
            if (ciclo is null) continue;
            if (c.Retiro) { ciclo.ImpresaRetiro = null; ciclo.ImpresionesRetiro = 0; }
            else { ciclo.ImpresaDevolucion = null; ciclo.ImpresionesDevolucion = 0; }
        }
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Todas las cartas de porte emitidas (retiro y devolución), las más nuevas primero.</summary>
    public async Task<List<CartaEmitida>> ListarAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var ciclos = await db.Ciclos.AsNoTracking().Include(c => c.Aditivo).Include(c => c.Planta).Include(c => c.LugarDevolucion)
            .Where(c => c.CartaPorteRetiro != null || c.CartaPorteDevolucion != null).ToListAsync();
        var lista = new List<CartaEmitida>();
        foreach (var c in ciclos)
        {
            if (c.CartaPorteRetiro is not null)
                lista.Add(new(c.Id, true, c.CartaPorteRetiro, c.FechaRetiro ?? c.FechaPedido, c.Isotanque, c.Aditivo?.Nombre ?? "",
                    c.Planta?.Nombre ?? "", c.Estado, c.ImpresaRetiro, c.ImpresionesRetiro, c.Interno, c.AditivoId, c.PlantaId, Reingreso: c.CicloOrigenId != null));
            if (c.CartaPorteDevolucion is not null)
                lista.Add(new(c.Id, false, c.CartaPorteDevolucion, c.FechaDevolucionProgramada ?? c.FechaPedido, c.Isotanque, c.Aditivo?.Nombre ?? "",
                    c.LugarDevolucion?.Nombre ?? "", c.Estado, c.ImpresaDevolucion, c.ImpresionesDevolucion, c.Interno, c.AditivoId, c.LugarDevolucionId, Lleno: c.DevolucionLleno));
        }
        foreach (var c in await db.CartasSueltas.AsNoTracking().Include(x => x.Origen).Include(x => x.Destino).ToListAsync())
            lista.Add(new(0, false, c.Numero, c.Fecha, c.Isotanque, c.Producto ?? "", c.Destino?.Nombre ?? "",
                c.ViajeId is null ? "Falta completar el viaje" : "Viaje cargado", c.Impresa, c.Impresiones, c.Interno,
                DestinoId: c.DestinoId, Lleno: c.Lleno, SueltaId: c.Id, TipoSuelta: c.Tipo, Origen: c.Origen?.Nombre));
        return lista.OrderByDescending(x => Numero(x.Numero) ?? 0).ThenByDescending(x => x.Numero).ToList();
    }

    // ================= Cartas sueltas: viajes extraordinarios y cargas de puerto que hace G&T =================

    public async Task<CartaSuelta?> ObtenerSueltaAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.CartasSueltas.AsNoTracking().Include(x => x.Origen).Include(x => x.Destino).FirstOrDefaultAsync(x => x.Id == id);
    }

    /// <summary>Carta de porte ya emitida para una carga de puerto (null = todavía no se hizo).</summary>
    public async Task<CartaSuelta?> SueltaDeCargaAsync(int cargaPuertoId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.CartasSueltas.AsNoTracking().FirstOrDefaultAsync(x => x.CargaPuertoId == cargaPuertoId);
    }

    /// <summary>Cargas de puerto que ya tienen carta (cargaId → número).</summary>
    public async Task<Dictionary<int, string>> CartasDeCargasAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.CartasSueltas.AsNoTracking().Where(x => x.CargaPuertoId != null)
            .ToDictionaryAsync(x => x.CargaPuertoId!.Value, x => x.Numero);
    }

    /// <summary>
    /// Alta o corrección de una carta suelta. El número no puede estar usado en otra carta, en un ciclo ni en un viaje
    /// (salvo el viaje de esta misma carta). Si la carta ya tiene viaje, los cambios se pasan al viaje (si no está liquidado).
    /// </summary>
    public async Task<int> GuardarSueltaAsync(CartaSuelta datos, bool yaImpresa = false)
    {
        var numero = Texto.Limpio(datos.Numero) ?? throw new InvalidOperationException("Escribí el número de carta de porte.");
        var isotanque = Texto.Limpio(datos.Isotanque)?.ToUpperInvariant() ?? throw new InvalidOperationException("Escribí el isotanque.");
        if (datos.OrigenId == 0 || datos.DestinoId == 0) throw new InvalidOperationException("Elegí el origen y el destino.");
        if (datos.OrigenId == datos.DestinoId) throw new InvalidOperationException("El origen y el destino tienen que ser distintos.");
        await using var db = await dbf.CreateDbContextAsync();
        var c = datos.Id == 0 ? new CartaSuelta() : await db.CartasSueltas.FirstAsync(x => x.Id == datos.Id);
        if (await db.CartasSueltas.AnyAsync(x => x.Numero == numero && x.Id != c.Id))
            throw new InvalidOperationException($"La carta de porte {numero} ya está usada en otra carta suelta.");
        var otro = await db.Ciclos.Where(x => x.CartaPorteRetiro == numero || x.CartaPorteDevolucion == numero).Select(x => x.Isotanque).FirstOrDefaultAsync();
        if (otro is not null) throw new InvalidOperationException($"La carta de porte {numero} ya está asignada al isotanque {otro}.");
        if (await db.Viajes.AnyAsync(v => v.CartaPorte == numero && v.Id != c.ViajeId))
            throw new InvalidOperationException($"La carta de porte {numero} ya está usada en otro viaje.");

        Viaje? viaje = c.ViajeId is { } vid ? await db.Viajes.FirstOrDefaultAsync(v => v.Id == vid) : null;
        if (viaje?.LiquidacionId is not null) throw new InvalidOperationException("El viaje de esta carta ya está liquidado: no se puede corregir.");

        c.Numero = numero;
        c.Tipo = datos.Tipo;
        c.Fecha = datos.Fecha;
        c.OrigenId = datos.OrigenId;
        c.DestinoId = datos.DestinoId;
        c.Isotanque = isotanque;
        c.Producto = Texto.Limpio(datos.Producto);
        c.Lleno = datos.Lleno;
        c.Codigo = Texto.Limpio(datos.Codigo);
        c.Interno = Texto.Limpio(datos.Interno)?.ToUpperInvariant();
        c.Motivo = Texto.Limpio(datos.Motivo);
        c.CargaPuertoId = datos.CargaPuertoId ?? c.CargaPuertoId;
        if (c.Id == 0)
        {
            if (yaImpresa) { c.Impresa = DateTime.Now; c.Impresiones = 0; }   // impresa aparte
            db.CartasSueltas.Add(c);
        }
        if (viaje is not null)
        {
            // El viaje ya existe: los datos de la carta mandan (número, ruta, isotanque). Se recalcula al guardarlo desde Pendientes.
            viaje.CartaPorte = c.Numero;
            viaje.OrigenId = c.OrigenId;
            viaje.DestinoId = c.DestinoId;
            viaje.Isotanque = c.Isotanque;
            viaje.Denominacion = c.Producto;
            viaje.CileNro = c.Interno;
        }
        await db.SaveChangesAsync();
        if (viaje is not null) await calculo.RecalcularPendientesAsync();   // cambió la ruta o el isotanque del viaje
        eventos.NotificarCambios();
        return c.Id;
    }

    /// <summary>Vuelve la carta: se vincula el viaje que se cargó con sus datos.</summary>
    public async Task VincularViajeAsync(int sueltaId, int viajeId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.CartasSueltas.FirstAsync(x => x.Id == sueltaId);
        c.ViajeId = viajeId;
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Borra una carta suelta que todavía no tiene viaje (por ejemplo, se anuló el viaje). El número queda libre.</summary>
    public async Task EliminarSueltaAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.CartasSueltas.FirstAsync(x => x.Id == id);
        if (c.ViajeId is not null)
            throw new InvalidOperationException("La carta ya tiene el viaje cargado: primero eliminá el viaje desde Pendientes.");
        db.CartasSueltas.Remove(c);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Lo que se imprime de una carta suelta: mismo formato que las del ciclo, con el título del tipo de viaje.</summary>
    public async Task<DatosCarta> ArmarSueltaAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.CartasSueltas.AsNoTracking().FirstAsync(x => x.Id == id);
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id);
        var destinos = await db.DestinosIsotanque.AsNoTracking().Where(d => d.Activo).ToListAsync();
        var clave = Texto.Clave(c.Producto);
        var aditivo = clave.Length == 0 ? null : (await db.Aditivos.AsNoTracking().ToListAsync()).FirstOrDefault(a => Texto.Clave(a.Nombre) == clave);
        var nombreEntrega = lugares.TryGetValue(c.DestinoId, out var le) ? Texto.Clave(le.Nombre) : null;
        var destino = destinos.FirstOrDefault(d => nombreEntrega is not null && d.Lugar is not null && Texto.Clave(d.Lugar) == nombreEntrega)
                      ?? destinos.FirstOrDefault(d => d.PorDefecto);
        var destinatario = destino is null ? DestinatarioCarta.De(Config) : DestinatarioCarta.De(destino);
        string Lugar(int id) => lugares.TryGetValue(id, out var l)
            ? (string.IsNullOrWhiteSpace(l.Domicilio) ? l.Nombre : $"{l.Nombre} - {l.Domicilio}") : "";
        var titulo = c.Tipo == TiposCartaSuelta.Abastecimiento
            ? "Carga de puerto · isotanque lleno"
            : $"Viaje extraordinario · isotanque {(c.Lleno ? "lleno" : "vacío")}";
        return new DatosCarta(c.Numero, false, c.Fecha, Lugar(c.OrigenId), Lugar(c.DestinoId), c.Isotanque, c.Producto ?? "",
            aditivo?.CargaPeligrosa == true, aditivo?.RequiereCalentamiento == true, Config, destinatario, c.Codigo, c.Interno,
            DevolucionLleno: c.Lleno, TituloSuelta: titulo);
    }

    /// <summary>Próximo número del talonario en uso (pasa solo al próximo talonario cuando se termina o vence).</summary>
    public Task<string?> SiguienteNumeroAsync() => talonarios.SiguienteNumeroAsync();

    /// <summary>Números para un lote de cartas (si el talonario se termina en el medio, sigue en el próximo).</summary>
    public List<int> Numeros(int desde, int cantidad) => talonarios.Numeros(desde, cantidad);

    /// <summary>Avisos del talonario: CAI vencido o por vencer, número fuera de los talonarios, pocos remitos.</summary>
    public List<(bool Bloquea, string Texto)> Avisos(string? numero = null) => talonarios.Avisos(numero);

    public TalonarioResumen? TalonarioVigente => talonarios.Vigente;

    /// <summary>"0001-00025196" o "25196" → 25196.</summary>
    public static int? Numero(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var ultimo = texto.Split('-', StringSplitOptions.TrimEntries).Last();
        return int.TryParse(ultimo, out var n) ? n : null;
    }
}
