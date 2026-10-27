using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Una carta a imprimir: el ciclo y si es la de retiro o la de devolución.</summary>
public readonly record struct CartaRef(int CicloId, bool Retiro);

/// <summary>Lo que devuelve el diálogo de cartas en lote: qué cartas se generaron y si hay que imprimirlas.</summary>
public record ResultadoLoteCartas(List<CartaRef> Cartas, ModoCarta Modo);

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
    int AditivoId = 0, int? DestinoId = null)
{
    public string Tipo => Retiro ? "Retiro" : "Devolución";
    public CartaRef Ref => new(CicloId, Retiro);
}

public record DatosCarta(
    string Numero, bool EsRetiro, DateOnly Fecha, string LugarCarga, string LugarEntrega,
    string Isotanque, string Aditivo, bool Peligrosa, bool Calienta, ConfigCartaPorte Config,
    string? Codigo = null, string? Interno = null)
{
    public string Titulo => EsRetiro ? "Retiro de isotanque lleno" : "Devolución de isotanque vacío";
}

/// <summary>Arma lo que se imprime sobre el remito preimpreso y controla el talonario (CAI y numeración).</summary>
public class CartaPorteService(IDbContextFactory<FletesDbContext> dbf, AppSettings settings, AppEvents eventos, TalonariosService talonarios)
{
    /// <summary>Cola de impresión: cartas generadas que todavía nadie imprimió (ni se marcaron como impresas aparte).</summary>
    public async Task<List<CartaRef>> ColaAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var retiros = await db.Ciclos.AsNoTracking().Where(c => c.CartaPorteRetiro != null && c.ImpresaRetiro == null)
            .Select(c => new CartaRef(c.Id, true)).ToListAsync();
        var devoluciones = await db.Ciclos.AsNoTracking().Where(c => c.CartaPorteDevolucion != null && c.ImpresaDevolucion == null)
            .Select(c => new CartaRef(c.Id, false)).ToListAsync();
        return retiros.Concat(devoluciones).ToList();
    }

    public async Task<int> ContarColaAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.CountAsync(c => c.CartaPorteRetiro != null && c.ImpresaRetiro == null)
             + await db.Ciclos.CountAsync(c => c.CartaPorteDevolucion != null && c.ImpresaDevolucion == null);
    }

    public ConfigCartaPorte Config => settings.CartaPorte;

    public async Task<DatosCarta> ArmarAsync(int cicloId, bool retiro)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.Ciclos.AsNoTracking().Include(x => x.Aditivo).FirstAsync(x => x.Id == cicloId);
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id);
        string Lugar(int? id) => id is { } i && lugares.TryGetValue(i, out var l)
            ? (string.IsNullOrWhiteSpace(l.Domicilio) ? l.Nombre : $"{l.Nombre} - {l.Domicilio}") : "";

        if (retiro)
        {
            if (c.CartaPorteRetiro is null) throw new InvalidOperationException("Este isotanque todavía no tiene carta de porte de retiro.");
            return new DatosCarta(c.CartaPorteRetiro, true, c.FechaRetiro ?? DateOnly.FromDateTime(DateTime.Today),
                Lugar(c.LugarRetiroId), Lugar(c.PlantaId), c.Isotanque, c.Aditivo?.Nombre ?? "",
                c.Aditivo?.CargaPeligrosa == true, c.Aditivo?.RequiereCalentamiento == true, Config, c.CodigoYpf, c.Interno);
        }
        if (c.CartaPorteDevolucion is null) throw new InvalidOperationException("Este isotanque todavía no tiene carta de porte de devolución.");
        return new DatosCarta(c.CartaPorteDevolucion, false, c.FechaDevolucionProgramada ?? DateOnly.FromDateTime(DateTime.Today),
            Config.LugarCargaDevolucion ?? Lugar(c.PlantaId), Lugar(c.LugarDevolucionId), c.Isotanque, c.Aditivo?.Nombre ?? "",
            c.Aditivo?.CargaPeligrosa == true, c.Aditivo?.RequiereCalentamiento == true, Config, c.CodigoYpf, c.Interno);
    }

    /// <summary>Datos de varias cartas, ordenadas por número (el mismo orden que el talonario).</summary>
    public async Task<List<DatosCarta>> ArmarVariasAsync(IEnumerable<CartaRef> cartas)
    {
        var lista = new List<DatosCarta>();
        foreach (var c in cartas.Distinct()) lista.Add(await ArmarAsync(c.CicloId, c.Retiro));
        return lista.OrderBy(d => Numero(d.Numero) ?? int.MaxValue).ThenBy(d => d.Numero).ToList();
    }

    /// <summary>Registra que se mandaron a imprimir (fecha y cantidad de veces).</summary>
    public async Task MarcarImpresasAsync(IEnumerable<CartaRef> cartas)
    {
        await using var db = await dbf.CreateDbContextAsync();
        foreach (var c in cartas.Distinct())
        {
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
                    c.Planta?.Nombre ?? "", c.Estado, c.ImpresaRetiro, c.ImpresionesRetiro, c.Interno, c.AditivoId, c.PlantaId));
            if (c.CartaPorteDevolucion is not null)
                lista.Add(new(c.Id, false, c.CartaPorteDevolucion, c.FechaDevolucionProgramada ?? c.FechaPedido, c.Isotanque, c.Aditivo?.Nombre ?? "",
                    c.LugarDevolucion?.Nombre ?? "", c.Estado, c.ImpresaDevolucion, c.ImpresionesDevolucion, c.Interno, c.AditivoId, c.LugarDevolucionId));
        }
        return lista.OrderByDescending(x => Numero(x.Numero) ?? 0).ThenByDescending(x => x.Numero).ToList();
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
