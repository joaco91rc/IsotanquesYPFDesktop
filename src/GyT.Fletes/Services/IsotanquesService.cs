using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Pasos del ciclo. RechazadoLleno es un desvío (desde En planta): YPF lo rechaza lleno y se devuelve lleno al lavadero.</summary>
public enum AccionCiclo { CartaRetiro, LlegoPlaya, EntroPlanta, SalioVacio, SolicitarDevolucion, ProgramarDevolucion, Devuelto, RechazadoLleno }

/// <summary>Datos que puede pedir un paso del ciclo. Cada paso usa solo los que necesita.</summary>
public class DatosPaso
{
    public DateOnly Fecha { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public TimeOnly? Hora { get; set; }
    public string? CartaPorte { get; set; }
    public int? LugarId { get; set; }        // lugar de retiro o de devolución
    public int? PlantaId { get; set; }
    /// <summary>Semi de la carta (retiro / devolución) o semi con el que salió vacío de YPF (salida).</summary>
    public int? SemiId { get; set; }
    public int? ChoferId { get; set; }
    public string? Tractor { get; set; }
    /// <summary>La carta ya se imprimió por otro lado (a mano, otra PC): se registra sin pasar por la impresión.</summary>
    public bool YaImpresa { get; set; }
    /// <summary>Fecha real en que lo retiraron (se confirma cuando vuelve la carta). Puede ser anterior a la fecha de pedido.</summary>
    public DateOnly? FechaRetiro { get; set; }
    /// <summary>Nº de reporte del lavadero (opcional al registrar la devolución; se puede completar después).</summary>
    public string? ReporteLavadero { get; set; }
}

/// <summary>Una fila del pedido semanal de YPF (solo las columnas que usa el sistema).</summary>
/// <param name="Calienta">Columna CALIENTA del mail (a veces viene y a veces no): null = no vino o vino vacía.</param>
/// <summary>Patente y si es araña de YPF (para mostrar el semi en la grilla de isotanques).</summary>
public record SemiCorto(string Patente, bool EsArana);

/// <summary>Semis del ciclo: con el que entró (retiro), con el que salió vacío de YPF y el de la devolución.</summary>
public record SemisCiclo(SemiCorto? Retiro, SemiCorto? Salida, SemiCorto? Devolucion);

/// <summary>
/// Un isotanque que va directo a la planta sin pasar por Exologística (por ejemplo, una carga de puerto PUERTO BS AS → CILE):
/// el viaje hace de carta de retiro y el isotanque sigue el ciclo normal (entra a YPF, sale vacío, devolución).
/// </summary>
public record DatosIngresoDirecto(
    string? CartaPorte, int OrigenId, int PlantaId, string Isotanque, string? Producto, string? Interno, string? Codigo,
    DateOnly FechaPedido, DateOnly FechaLlegada, int SemiId, string? Tractor, int? ChoferId,
    int? SueltaId = null, string? Observaciones = null);

public record LineaPedido(DateOnly? FechaPedido, string? Codigo, string Producto, string Isotanque, string? Interno, bool? Calienta = null);

public enum PasoHistorial { Pedido, Retiro, LlegoPlaya, EntroPlanta, SalioVacio, DevolucionPedida, DevolucionProgramada, Devuelto }

/// <summary>Un paso del ciclo para el historial: si ya pasó, con su fecha y el detalle (carta, lugar, equipo).</summary>
public record PasoIsotanque(PasoHistorial Paso, string Titulo, DateOnly? Fecha, string? Detalle, bool Hecho);

/// <summary>Una vez que el isotanque pasó por G&amp;T, con todos sus pasos en orden.</summary>
public record CicloHistorial(IsotanqueCiclo Ciclo, List<PasoIsotanque> Pasos);

public record ResultadoPedido(int Nuevos, List<string> AditivosNuevos, List<string> Omitidos);

/// <summary>
/// Ciclo de vida del isotanque:
/// A retirar (pedido semanal) → lleno en playa → en planta (CILE/DAPSA) → vacío en playa
/// → devolución solicitada → devolución programada → devuelto.
/// Cada carta de porte se imprime solo con lugar, fecha, isotanque y aditivo (sin semi ni chofer).
/// El viaje se crea cuando vuelve la carta completada por tráfico (tractor, semi, chofer):
/// el de retiro al llegar lleno a la playa y el de devolución al confirmar que se devolvió.
/// </summary>
public class IsotanquesService(IDbContextFactory<FletesDbContext> dbf, CalculoViajeService calculo, AppEvents eventos, AdjuntosService adjuntos)
{
    public static string Normalizar(string? isotanque) => Texto.Limpio(isotanque)?.ToUpperInvariant() ?? "";

    public async Task<List<IsotanqueCiclo>> ListarAsync(int diasDevueltos = 30)
    {
        var desde = DateOnly.FromDateTime(DateTime.Today.AddDays(-diasDevueltos));
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.AsNoTracking()
            .Include(c => c.Aditivo).Include(c => c.Planta).Include(c => c.LugarDevolucion)
            .Where(c => c.Estado != EstadosIsotanque.Devuelto || c.FechaDevuelto >= desde)
            .ToListAsync();
    }

    public async Task<IsotanqueCiclo?> ObtenerAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.AsNoTracking().Include(c => c.Aditivo).Include(c => c.Planta).Include(c => c.LugarDevolucion)
            .FirstOrDefaultAsync(c => c.Id == cicloId);
    }

    /// <summary>Isotanques devueltos entre dos fechas (fecha de devolución), para el reporte a YPF con el Nº de lavadero.</summary>
    public async Task<List<IsotanqueCiclo>> DevueltosAsync(DateOnly desde, DateOnly hasta)
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.AsNoTracking().Include(c => c.Aditivo).Include(c => c.Planta).Include(c => c.LugarDevolucion)
            .Where(c => c.Estado == EstadosIsotanque.Devuelto && !c.DevolucionLleno && c.FechaDevuelto >= desde && c.FechaDevuelto <= hasta)
            .OrderBy(c => c.FechaDevuelto).ThenBy(c => c.Isotanque)
            .ToListAsync();
    }

    /// <summary>El semi del viaje de retiro: con ese entró a YPF. Es el que se propone como semi de salida.</summary>
    public async Task<(int SemiId, bool EsArana)?> SemiDelRetiroAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var idRetiro = await db.Ciclos.Where(c => c.Id == cicloId).Select(c => c.ViajeRetiroId).FirstOrDefaultAsync();
        if (idRetiro is null) return null;
        var semi = await db.Viajes.Where(v => v.Id == idRetiro).Select(v => new { v.SemiId, v.Semi!.EsAranaYPF }).FirstOrDefaultAsync();
        return semi is null ? null : (semi.SemiId, semi.EsAranaYPF);
    }

    /// <summary>
    /// El semi con el que salió vacío de YPF: el que se indicó al registrar la salida o, si no, el del retiro.
    /// Define la estadía de la devolución y es el que se propone en la carta de devolución.
    /// </summary>
    public async Task<(int SemiId, bool EsArana)?> SemiDeSalidaAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.Ciclos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cicloId);
        if (c is null) return null;
        var semiId = (await CalculoViajeService.SemiDeSalidaAsync(db, [c])).GetValueOrDefault(c.Id);
        if (semiId is null) return null;
        var esArana = await db.Semis.Where(x => x.Id == semiId).Select(x => x.EsAranaYPF).FirstOrDefaultAsync();
        return (semiId.Value, esArana);
    }

    /// <summary>
    /// Semis de cada isotanque para la grilla: retiro (entró a YPF), salida (salió vacío; si no se indicó, el del retiro)
    /// y devolución.
    /// </summary>
    public async Task<Dictionary<int, SemisCiclo>> SemisAsync(IEnumerable<IsotanqueCiclo> ciclos)
    {
        var lista = ciclos.ToList();
        await using var db = await dbf.CreateDbContextAsync();
        var idsViajes = lista.SelectMany(c => new[] { c.ViajeRetiroId, c.ViajeDevolucionId }).OfType<int>().Distinct().ToList();
        var semiDeViaje = (await db.Viajes.AsNoTracking().Where(v => idsViajes.Contains(v.Id)).Select(v => new { v.Id, v.SemiId }).ToListAsync())
            .ToDictionary(v => v.Id, v => v.SemiId);
        var idsSemis = semiDeViaje.Values.Concat(lista.Select(c => c.SemiSalidaId).OfType<int>()).Distinct().ToList();
        var semis = (await db.Semis.AsNoTracking().Where(x => idsSemis.Contains(x.Id)).Select(x => new { x.Id, x.Patente, x.EsAranaYPF }).ToListAsync())
            .ToDictionary(x => x.Id, x => new SemiCorto(x.Patente, x.EsAranaYPF));
        SemiCorto? DeViaje(int? viajeId) => viajeId is { } i && semiDeViaje.TryGetValue(i, out var s) ? semis.GetValueOrDefault(s) : null;
        return lista.ToDictionary(c => c.Id, c =>
        {
            var retiro = DeViaje(c.ViajeRetiroId);
            var salida = c.SemiSalidaId is { } ss ? semis.GetValueOrDefault(ss) : c.FechaSalidaVacio is not null ? retiro : null;
            return new SemisCiclo(retiro, salida, DeViaje(c.ViajeDevolucionId));
        });
    }

    /// <summary>Guarda el Nº de reporte del lavadero. No toca importes, así que se puede cambiar aunque la carta esté liquidada.</summary>

    public async Task GuardarReporteLavaderoAsync(int cicloId, string? numero)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var valor = Texto.Limpio(numero)?.ToUpperInvariant();
        await db.Ciclos.Where(c => c.Id == cicloId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ReporteLavadero, valor));
        // El viaje de devolución tiene su propia columna "Reporte lavadero" (la del Excel de viajes): queda igual.
        await db.Viajes.Where(v => v.CicloId == cicloId && v.Rol == RolesViaje.Devolucion)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ReporteLavadero, valor));
        eventos.NotificarCambios();
    }

    /// <summary>Historial de un número de isotanque (todas las veces que pasó por G&T).</summary>
    public async Task<List<IsotanqueCiclo>> HistorialAsync(string isotanque)
    {
        var iso = Normalizar(isotanque);
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.AsNoTracking().Include(c => c.Aditivo).Include(c => c.Planta).Include(c => c.LugarDevolucion).Include(c => c.SemiSalida)
            .Where(c => c.Isotanque == iso).OrderByDescending(c => c.FechaPedido).ToListAsync();
    }

    /// <summary>
    /// Historial con el detalle de cada paso: pedido, retiro (carta y equipo), llegada a la playa, entrada y salida de YPF,
    /// pedido, programación y devolución. Lo más nuevo primero.
    /// </summary>
    public async Task<List<CicloHistorial>> HistorialDetalleAsync(string isotanque)
    {
        var ciclos = await HistorialAsync(isotanque);
        await using var db = await dbf.CreateDbContextAsync();
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Nombre);
        var idsViajes = ciclos.SelectMany(c => new[] { c.ViajeRetiroId, c.ViajeDevolucionId }).OfType<int>().ToList();
        var viajes = await db.Viajes.AsNoTracking().Include(v => v.Semi).Where(v => idsViajes.Contains(v.Id)).ToDictionaryAsync(v => v.Id);
        return ciclos.Select(c => new CicloHistorial(c, PasosDe(c, lugares, viajes))).ToList();
    }

    private static List<PasoIsotanque> PasosDe(IsotanqueCiclo c, Dictionary<int, string> lugares, Dictionary<int, Viaje> viajes)
    {
        string? Lugar(int? id) => id is { } i ? lugares.GetValueOrDefault(i) : null;
        static string? Unir(params string?[] partes) =>
            string.Join(" · ", partes.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } t ? t : null;
        string? Equipo(int? viajeId) => viajeId is { } i && viajes.TryGetValue(i, out var v)
            ? Unir(v.Tractor is { } t ? $"tractor {t}" : null, v.Semi is { } s ? $"semi {s.Patente}{(s.EsAranaYPF ? " (araña YPF)" : "")}" : null, v.Chofer)
            : null;

        var cartaRetiro = c.CartaPorteRetiro is { } cr ? $"carta Nº {cr}" : null;
        var cartaDevolucion = c.CartaPorteDevolucion is { } cd ? $"carta Nº {cd}" : null;
        var diasEnYpf = c.FechaIngresoPlanta is { } e && c.FechaSalidaVacio is { } s ? s.DayNumber - e.DayNumber : (int?)null;
        var diasVacio = c.FechaSalidaVacio is { } sv && c.FechaDevuelto is { } dv ? dv.DayNumber - sv.DayNumber : (int?)null;
        // Semi con el que salió vacío (si no se indicó, el del retiro): define la estadía de la devolución.
        var semiSalida = c.FechaSalidaVacio is null ? null
            : c.SemiSalida ?? (c.ViajeRetiroId is { } vrs && viajes.TryGetValue(vrs, out var viajeRetiro) ? viajeRetiro.Semi : null);
        string? EstadiaDevolucion() => diasVacio is not { } d2 ? null
            : semiSalida?.EsAranaYPF == true ? $"{d2} días desde que salió de YPF, sin estadía (salió en araña de YPF)"
            : semiSalida is not null ? $"{d2} días de estadía (salió en semi de G&T)"
            : $"{d2} días desde que salió de YPF";

        return
        [
            new(PasoHistorial.Pedido, c.CicloOrigenId is null ? "Pedido de YPF" : "Reingreso: vuelve lleno del lavadero", c.FechaPedido,
                Unir(c.Interno is { } i ? $"CILE {i}" : null, c.CodigoYpf is { } cod ? $"código {cod}" : null,
                     c.FechaEstimadaIngreso is { } fe ? $"ingreso estimado {fe:dd/MM}" : null), true),
            new(PasoHistorial.Retiro, $"Retirado de {Lugar(c.LugarRetiroId) ?? "Exologística"}", c.FechaRetiro,
                Unir(cartaRetiro, c.FechaLlegadaPlaya is null && cartaRetiro is not null ? "carta generada, falta que vuelva completa" : null, Equipo(c.ViajeRetiroId)),
                c.FechaLlegadaPlaya is not null),
            new(PasoHistorial.LlegoPlaya, "Llegó lleno a la playa", c.FechaLlegadaPlaya, null, c.FechaLlegadaPlaya is not null),
            new(PasoHistorial.EntroPlanta, $"Entró a {Lugar(c.PlantaId) ?? "YPF"}", c.FechaIngresoPlanta,
                c.FechaIngresoPlanta is { } ip ? Unir(ip > c.FechaPedido ? $"{ip.DayNumber - c.FechaPedido.DayNumber} días desde el pedido" : "sin demora desde el pedido") : null,
                c.FechaIngresoPlanta is not null),
            new(PasoHistorial.SalioVacio, c.DevolucionLleno ? "Rechazado por YPF: salió lleno" : "Salió vacío de YPF", c.FechaSalidaVacio,
                Unir(c.HoraSalidaVacio is { } h ? $"a las {h:HH\\:mm}" : null,
                     semiSalida is { } ss ? $"en semi {ss.Patente}{(ss.EsAranaYPF ? " (araña YPF)" : "")}" : null,
                     diasEnYpf is { } d1 ? $"{d1} días en YPF" : null),
                c.FechaSalidaVacio is not null),
            new(PasoHistorial.DevolucionPedida, c.DevolucionLleno ? "Va lleno al lavadero" : "Devolución pedida", c.FechaSolicitudDevolucion,
                c.FechaSolicitudDevolucion is { } sd && c.FechaSalidaVacio is { } sv2 && sd < sv2 ? "pedida antes de que salga vacío" : null,
                c.FechaSolicitudDevolucion is not null),
            new(PasoHistorial.DevolucionProgramada, "Devolución programada", c.FechaDevolucionProgramada,
                Unir(Lugar(c.LugarDevolucionId) is { } ld ? $"a {ld}" : null, cartaDevolucion), c.FechaDevolucionProgramada is not null),
            new(PasoHistorial.Devuelto, c.DevolucionLleno ? "Devuelto LLENO al lavadero" : "Devuelto", c.FechaDevuelto,
                Unir(Lugar(c.LugarDevolucionId), Equipo(c.ViajeDevolucionId), EstadiaDevolucion(), c.ReporteLavadero is { } lav ? $"lavadero {lav}" : null),
                c.FechaDevuelto is not null),
        ];
    }

    /// <summary>¿El isotanque ya tiene un ciclo abierto (no devuelto)?</summary>
    public async Task<bool> EnCursoAsync(string? isotanque)
    {
        var iso = Normalizar(isotanque);
        if (iso.Length == 0) return false;
        await using var db = await dbf.CreateDbContextAsync();
        return await db.Ciclos.AnyAsync(c => c.Isotanque == iso && c.Estado != EstadosIsotanque.Devuelto);
    }

    /// <summary>
    /// Ingreso directo a la planta (sin pasar por Exologística): abre el ciclo del isotanque con este viaje como carta de
    /// retiro, ya hecho (queda "Lleno en playa": lo próximo es "Entró a YPF"). Si venía de una carta suelta (la carta de porte
    /// que hizo G&amp;T, por ejemplo PUERTO BS AS → CILE), esa carta pasa a ser la de retiro del ciclo y deja de figurar suelta.
    /// </summary>
    public async Task<(int CicloId, int ViajeId)> IngresoDirectoAsync(DatosIngresoDirecto d)
    {
        var iso = Normalizar(d.Isotanque);
        if (iso.Length == 0) throw new InvalidOperationException("Falta el isotanque.");
        if (d.SemiId == 0) throw new InvalidOperationException("Elegí el semi.");
        if (d.FechaLlegada < d.FechaPedido) throw new InvalidOperationException("La llegada no puede ser anterior al pedido.");
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.Ciclos.AnyAsync(c => c.Isotanque == iso && c.Estado != EstadosIsotanque.Devuelto))
            throw new InvalidOperationException($"El isotanque {iso} ya tiene un ciclo abierto: registrá los pasos desde Isotanques.");

        var numero = d.CartaPorte;
        DateTime? impresa = DateTime.Now;
        var impresiones = 0;
        if (d.SueltaId is { } sid)
        {
            var suelta = await db.CartasSueltas.FirstAsync(x => x.Id == sid);
            if (suelta.ViajeId is not null) throw new InvalidOperationException($"La carta {suelta.Numero} ya tiene el viaje cargado.");
            numero = suelta.Numero;
            impresa = suelta.Impresa;
            impresiones = suelta.Impresiones;
            db.CartasSueltas.Remove(suelta);
            await db.SaveChangesAsync();
        }

        var nombre = Texto.NombreLugar(d.Producto) is { Length: > 0 } prod ? prod : "SIN INFORMAR";
        var aditivo = (await db.Aditivos.ToListAsync()).FirstOrDefault(a => Texto.Clave(a.Nombre) == Texto.Clave(nombre));
        if (aditivo is null)
        {
            aditivo = new Aditivo { Nombre = nombre };
            db.Aditivos.Add(aditivo);
            await db.SaveChangesAsync();
        }
        var origen = await db.Lugares.AsNoTracking().FirstAsync(l => l.Id == d.OrigenId);
        var c = new IsotanqueCiclo
        {
            Isotanque = iso, AditivoId = aditivo.Id, Aditivo = aditivo, FechaPedido = d.FechaPedido,
            CodigoYpf = Texto.Limpio(d.Codigo), Interno = Texto.Limpio(d.Interno)?.ToUpperInvariant(),
            Estado = EstadosIsotanque.ARetirar, Observaciones = d.Observaciones ?? $"Directo desde {origen.Nombre} (sin pasar por Exologística)"
        };
        db.Ciclos.Add(c);
        await db.SaveChangesAsync();

        c.CartaPorteRetiro = await CartaLibreAsync(db, numero, c.Id);
        c.ImpresaRetiro = impresa;
        c.ImpresionesRetiro = impresiones;
        c.FechaRetiro = d.FechaPedido;
        c.LugarRetiroId = d.OrigenId;
        c.PlantaId = d.PlantaId;
        c.FechaLlegadaPlaya = d.FechaLlegada;
        c.Estado = EstadosIsotanque.LlenoPlaya;
        var vr = await NuevoViajeAsync(db, c, RolesViaje.Retiro, new DatosPaso { SemiId = d.SemiId, Tractor = d.Tractor, ChoferId = d.ChoferId },
            origenId: d.OrigenId, destinoId: d.PlantaId, fechaPedido: d.FechaPedido, fechaCarga: d.FechaLlegada);   // provisoria: la entrada a YPF la cierra
        vr.Observaciones = $"Directo {origen.Nombre} → planta: hace de carta de retiro del isotanque";
        c.ViajeRetiroId = vr.Id;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
        return (c.Id, vr.Id);
    }

    /// <summary>Carga el pedido semanal del mail de YPF. Los aditivos que no existen se dan de alta (después se marcan peligrosa / calienta).</summary>
    /// <param name="fechaPorDefecto">Se usa solo en las filas que no traen "Fecha pedido".</param>
    public async Task<ResultadoPedido> CargarPedidoAsync(DateOnly fechaPorDefecto, IEnumerable<LineaPedido> lineas)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var aditivos = (await db.Aditivos.ToListAsync()).ToDictionary(a => Texto.Clave(a.Nombre));
        var activos = (await db.Ciclos.Where(c => c.Estado != EstadosIsotanque.Devuelto).Select(c => c.Isotanque).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nuevosAditivos = new List<string>();
        var omitidos = new List<string>();
        var n = 0;

        foreach (var l in lineas)
        {
            var iso = Normalizar(l.Isotanque);
            if (iso.Length == 0) continue;
            if (!activos.Add(iso)) { omitidos.Add($"{iso}: ya está en curso"); continue; }

            var claveAd = Texto.Clave(l.Producto);
            if (claveAd.Length == 0) { omitidos.Add($"{iso}: falta el producto"); activos.Remove(iso); continue; }
            if (!aditivos.TryGetValue(claveAd, out var ad))
            {
                ad = new Aditivo { Nombre = Texto.NombreLugar(l.Producto) };
                db.Aditivos.Add(ad);
                await db.SaveChangesAsync();
                aditivos[claveAd] = ad;
                nuevosAditivos.Add(ad.Nombre);
            }
            // Si el mail trae la columna CALIENTA, manda: actualiza el aditivo (si no viene, se deja como está).
            if (l.Calienta is { } calienta && ad.RequiereCalentamiento != calienta) ad.RequiereCalentamiento = calienta;

            db.Ciclos.Add(new IsotanqueCiclo
            {
                Isotanque = iso, AditivoId = ad.Id, FechaPedido = l.FechaPedido ?? fechaPorDefecto,
                CodigoYpf = Texto.Limpio(l.Codigo), Interno = Texto.Limpio(l.Interno)?.ToUpperInvariant(),
                Estado = EstadosIsotanque.ARetirar
            });
            n++;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        eventos.NotificarCambios();
        return new(n, nuevosAditivos, omitidos);
    }

    public static AccionCiclo? ProximaAccion(IsotanqueCiclo c) => c.Estado switch
    {
        EstadosIsotanque.ARetirar => c.CartaPorteRetiro is null ? AccionCiclo.CartaRetiro : AccionCiclo.LlegoPlaya,
        EstadosIsotanque.LlenoPlaya => AccionCiclo.EntroPlanta,
        EstadosIsotanque.EnPlanta => AccionCiclo.SalioVacio,
        EstadosIsotanque.VacioPlaya => AccionCiclo.SolicitarDevolucion,
        EstadosIsotanque.DevolucionSolicitada => AccionCiclo.ProgramarDevolucion,
        EstadosIsotanque.DevolucionProgramada => AccionCiclo.Devuelto,
        _ => null
    };

    public static string Etiqueta(AccionCiclo a) => a switch
    {
        AccionCiclo.CartaRetiro => "Carta de porte de retiro",
        AccionCiclo.LlegoPlaya => "Llegó lleno (volvió la carta)",
        AccionCiclo.EntroPlanta => "Entró a YPF",
        AccionCiclo.SalioVacio => "Salió vacío",
        AccionCiclo.SolicitarDevolucion => "Pedí la devolución",
        AccionCiclo.ProgramarDevolucion => "Carta de porte de devolución",
        AccionCiclo.Devuelto => "Devuelto (volvió la carta)",
        AccionCiclo.RechazadoLleno => "Rechazado lleno (va al lavadero)",
        _ => a.ToString()
    };

    /// <summary>
    /// Días entre la fecha de pedido y la entrada a YPF (lo que mide la estadía de la carta de retiro, como en el Excel).
    /// Si entró antes del pedido da 0: el viaje toma pedido = carga y no cobra estadía.
    /// </summary>
    public static int DiasPedidoAEntrada(DateOnly pedido, DateOnly entrada) => Math.Max(0, entrada.DayNumber - pedido.DayNumber);

    public Task EjecutarAsync(int cicloId, AccionCiclo accion, DatosPaso d) => EjecutarVariosAsync([(cicloId, accion, d)]);

    /// <summary>Registra varios pasos en una sola operación (Control de playa). Si uno falla, no se guarda ninguno.</summary>
    public async Task EjecutarVariosAsync(IReadOnlyList<(int CicloId, AccionCiclo Accion, DatosPaso Datos)> pasos)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        foreach (var (cicloId, accion, d) in pasos)
        {
            var c = await db.Ciclos.Include(x => x.Aditivo).FirstAsync(x => x.Id == cicloId);
            try { await AplicarAsync(db, c, accion, d); }
            catch (InvalidOperationException ex) when (pasos.Count > 1)
            {
                throw new InvalidOperationException($"{c.Isotanque}: {ex.Message}", ex);
            }
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    private async Task AplicarAsync(FletesDbContext db, IsotanqueCiclo c, AccionCiclo accion, DatosPaso d)
    {
        var permitido = accion == AccionCiclo.RechazadoLleno ? c.Estado == EstadosIsotanque.EnPlanta : ProximaAccion(c) == accion;
        if (!permitido) throw new InvalidOperationException("El isotanque cambió de estado mientras tanto. Actualizá la pantalla.");

        void FechaNoAnterior(DateOnly? previa, string que)
        {
            if (previa is { } p && d.Fecha < p) throw new InvalidOperationException($"La fecha no puede ser anterior a {que} ({p:dd/MM/yyyy}).");
        }

        switch (accion)
        {
            case AccionCiclo.CartaRetiro:
                Exigir(d.LugarId, "el lugar de retiro"); Exigir(d.PlantaId, "la planta de descarga");
                c.CartaPorteRetiro = await CartaLibreAsync(db, d.CartaPorte, c.Id);
                if (d.YaImpresa) { c.ImpresaRetiro = DateTime.Now; c.ImpresionesRetiro = 0; }   // impresa aparte
                c.FechaRetiro = d.Fecha;
                c.LugarRetiroId = d.LugarId;
                c.PlantaId = d.PlantaId;
                // Reingreso desde el lavadero: no hay pedido del mail; la estadía corre desde la carta (se corrige en Corregir datos).
                if (c.CicloOrigenId is not null) c.FechaPedido = d.Fecha;
                break;

            case AccionCiclo.LlegoPlaya:
                // Volvió la carta completada por tráfico: recién ahí hay semi y chofer, y el viaje está hecho.
                Exigir(d.SemiId, "el semi que figura en la carta");
                // Confirma el día real del retiro: a veces lo sacan antes de la fecha del pedido (pedido 8/10, retiro 7/10).
                if (d.FechaRetiro is { } fr) c.FechaRetiro = fr;
                FechaNoAnterior(c.FechaRetiro, "el retiro");
                c.FechaLlegadaPlaya = d.Fecha;
                c.Estado = EstadosIsotanque.LlenoPlaya;
                var vr = await NuevoViajeAsync(db, c, RolesViaje.Retiro, d, origenId: c.LugarRetiroId!.Value, destinoId: c.PlantaId!.Value,
                    fechaPedido: c.FechaPedido, fechaCarga: d.Fecha);   // provisoria: se reemplaza por la entrada a YPF
                c.ViajeRetiroId = vr.Id;
                if (c.CicloOrigenId is not null) vr.Observaciones = "Reingreso: retiro lleno desde el lavadero (YPF lo había rechazado)";
                break;

            case AccionCiclo.EntroPlanta:
                FechaNoAnterior(c.FechaLlegadaPlaya, "la llegada a la playa");
                c.PlantaId = d.PlantaId ?? c.PlantaId;
                c.FechaIngresoPlanta = d.Fecha;
                c.Estado = EstadosIsotanque.EnPlanta;
                // La entrada a YPF es la "fecha de carga" de la carta de retiro: cierra su estadía y define la tarifa.
                var pedidoViaje = c.FechaPedido > d.Fecha ? d.Fecha : c.FechaPedido;   // entró antes de su fecha de pedido: sin estadía
                await db.Viajes.Where(v => v.Id == c.ViajeRetiroId && v.LiquidacionId == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.DestinoId, c.PlantaId!.Value)
                        .SetProperty(v => v.FechaSalidaYPF, d.Fecha)
                        .SetProperty(v => v.FechaPedido, pedidoViaje));
                break;

            case AccionCiclo.SalioVacio:
                FechaNoAnterior(c.FechaIngresoPlanta, "la entrada a planta");
                if (d.Hora is null) throw new InvalidOperationException("Cargá la hora de salida: define la estadía de 14 hs.");
                c.FechaSalidaVacio = d.Fecha;
                c.HoraSalidaVacio = d.Hora;
                c.SemiSalidaId = d.SemiId;   // null = el del retiro
                c.Estado = EstadosIsotanque.VacioPlaya;
                await db.Viajes.Where(v => v.Id == c.ViajeRetiroId && v.LiquidacionId == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.HoraSalida, d.Hora));
                break;

            case AccionCiclo.RechazadoLleno:
                // YPF lo devuelve lleno (pierde, etc.): sale de YPF lleno y va al lavadero. La carta de retiro se cierra acá
                // (estadía pedido → entrada a YPF, sin 14 hs) y sigue como una devolución, pero LLENO y al lavadero.
                Exigir(d.LugarId, "el lavadero");
                FechaNoAnterior(c.FechaIngresoPlanta, "la entrada a YPF");
                c.DevolucionLleno = true;
                c.FechaSalidaVacio = d.Fecha;
                c.HoraSalidaVacio = null;
                c.SemiSalidaId = d.SemiId;
                c.FechaSolicitudDevolucion = d.Fecha;
                c.LugarDevolucionId = d.LugarId;
                c.Estado = EstadosIsotanque.DevolucionSolicitada;
                break;

            case AccionCiclo.SolicitarDevolucion:
                // Se puede pedir antes de que salga vacío (ya saben cuándo va a salir): la estadía de la devolución corre
                // de la salida vacío a la devolución real, el pedido no la cambia. Solo no puede ser antes de entrar a YPF.
                FechaNoAnterior(c.FechaIngresoPlanta, "la entrada a YPF");
                c.FechaSolicitudDevolucion = d.Fecha;
                c.Estado = EstadosIsotanque.DevolucionSolicitada;
                break;

            case AccionCiclo.ProgramarDevolucion:
                Exigir(d.LugarId, "el lugar de devolución");
                FechaNoAnterior(c.FechaSalidaVacio, "la salida vacío");
                c.CartaPorteDevolucion = await CartaLibreAsync(db, d.CartaPorte, c.Id);
                if (d.YaImpresa) { c.ImpresaDevolucion = DateTime.Now; c.ImpresionesDevolucion = 0; }   // impresa aparte
                c.LugarDevolucionId = d.LugarId;
                c.FechaDevolucionProgramada = d.Fecha;
                c.Estado = EstadosIsotanque.DevolucionProgramada;
                break;

            case AccionCiclo.Devuelto:
                // Volvió la carta de devolución completada: se crea el viaje con la fecha real (define tarifa y estadía).
                Exigir(d.SemiId, "el semi que figura en la carta");
                FechaNoAnterior(c.FechaSalidaVacio, "la salida vacío");
                c.FechaDevuelto = d.Fecha;
                if (Texto.Limpio(d.ReporteLavadero) is { } lav) c.ReporteLavadero = lav.ToUpperInvariant();
                c.Estado = EstadosIsotanque.Devuelto;
                var vd = await NuevoViajeAsync(db, c, RolesViaje.Devolucion, d, origenId: c.PlantaId!.Value, destinoId: c.LugarDevolucionId!.Value,
                    fechaPedido: c.FechaSalidaVacio!.Value, fechaCarga: d.Fecha);
                vd.ReporteLavadero = c.ReporteLavadero;   // el viaje de devolución lleva el mismo Nº (como en el Excel)
                c.ViajeDevolucionId = vd.Id;
                if (c.DevolucionLleno)
                {
                    vd.Observaciones = "Devolución LLENO al lavadero (YPF lo rechazó)";
                    // Queda abierto el reingreso: retiro lleno desde el lavadero, que después sigue el ciclo normal.
                    db.Ciclos.Add(new IsotanqueCiclo
                    {
                        Isotanque = c.Isotanque, AditivoId = c.AditivoId, CodigoYpf = c.CodigoYpf, Interno = c.Interno,
                        FechaPedido = d.Fecha, LugarRetiroId = c.LugarDevolucionId, PlantaId = c.PlantaId,
                        Estado = EstadosIsotanque.ARetirar, CicloOrigenId = c.Id,
                        Observaciones = "Reingreso: vuelve lleno del lavadero"
                    });
                }
                break;
        }

    }

    /// <summary>
    /// Genera varias cartas de porte juntas (todo un pedido de retiro, o devoluciones con el mismo lugar y fecha).
    /// Los números son consecutivos desde <paramref name="numeroInicial"/>, en el orden de la lista: así coinciden con el talonario.
    /// </summary>
    /// <param name="numeros">Un número de remito por isotanque, en el mismo orden (pueden saltar al próximo talonario).</param>
    public async Task GenerarCartasLoteAsync(bool retiro, IReadOnlyList<int> cicloIds, IReadOnlyList<int> numeros, DatosPaso comunes)
    {
        if (cicloIds.Count == 0) throw new InvalidOperationException("No elegiste ningún isotanque.");
        if (numeros.Count != cicloIds.Count) throw new InvalidOperationException("La cantidad de números de remito no coincide con la de isotanques.");
        var accion = retiro ? AccionCiclo.CartaRetiro : AccionCiclo.ProgramarDevolucion;
        var pasos = cicloIds.Select((id, i) => (id, accion, new DatosPaso
        {
            CartaPorte = numeros[i].ToString(), Fecha = comunes.Fecha,
            LugarId = comunes.LugarId, PlantaId = comunes.PlantaId, YaImpresa = comunes.YaImpresa
        })).ToList();
        await EjecutarVariosAsync(pasos);
    }

    /// <summary>Vuelve el isotanque al estado anterior (para corregir un clic de más). Si el paso creó un viaje sin liquidar, lo borra.</summary>
    public async Task DeshacerAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = await db.Ciclos.FirstAsync(x => x.Id == cicloId);

        async Task BorrarViaje(int? viajeId)
        {
            if (viajeId is null) return;
            var v = await db.Viajes.FirstOrDefaultAsync(x => x.Id == viajeId);
            if (v is null) return;
            if (v.LiquidacionId is not null)
                throw new InvalidOperationException($"La carta de porte {v.CartaPorte} ya está liquidada: no se puede deshacer este paso.");
            db.Viajes.Remove(v);
        }

        async Task Revertir(int? viajeId, Action<Viaje> cambio)
        {
            if (viajeId is null) return;
            var v = await db.Viajes.FirstOrDefaultAsync(x => x.Id == viajeId);
            if (v is null) return;
            if (v.LiquidacionId is not null)
                throw new InvalidOperationException($"La carta de porte {v.CartaPorte} ya está liquidada: no se puede deshacer este paso.");
            cambio(v);
        }

        switch (c.Estado)
        {
            case EstadosIsotanque.ARetirar when c.CartaPorteRetiro is not null:
                c.CartaPorteRetiro = null; c.FechaRetiro = null; c.LugarRetiroId = null; c.PlantaId = null;
                break;
            case EstadosIsotanque.LlenoPlaya:
                await BorrarViaje(c.ViajeRetiroId);
                c.ViajeRetiroId = null; c.FechaLlegadaPlaya = null; c.Estado = EstadosIsotanque.ARetirar; break;
            case EstadosIsotanque.EnPlanta:
                await Revertir(c.ViajeRetiroId, v =>
                {
                    v.FechaSalidaYPF = c.FechaLlegadaPlaya ?? c.FechaRetiro ?? c.FechaPedido;
                    v.FechaPedido = c.FechaPedido > v.FechaSalidaYPF ? v.FechaSalidaYPF : c.FechaPedido;
                });
                c.FechaIngresoPlanta = null; c.Estado = EstadosIsotanque.LlenoPlaya; break;
            case EstadosIsotanque.VacioPlaya:
                await Revertir(c.ViajeRetiroId, v => v.HoraSalida = null);
                c.FechaSalidaVacio = null; c.HoraSalidaVacio = null; c.SemiSalidaId = null; c.Estado = EstadosIsotanque.EnPlanta; break;
            case EstadosIsotanque.DevolucionSolicitada when c.DevolucionLleno:
                // Deshace el rechazo: vuelve a En planta.
                c.FechaSolicitudDevolucion = null; c.FechaSalidaVacio = null; c.HoraSalidaVacio = null; c.SemiSalidaId = null;
                c.LugarDevolucionId = null; c.DevolucionLleno = false; c.Estado = EstadosIsotanque.EnPlanta; break;
            case EstadosIsotanque.DevolucionSolicitada:
                c.FechaSolicitudDevolucion = null; c.Estado = EstadosIsotanque.VacioPlaya; break;
            case EstadosIsotanque.DevolucionProgramada:
                c.CartaPorteDevolucion = null; c.FechaDevolucionProgramada = null;
                if (!c.DevolucionLleno) c.LugarDevolucionId = null;   // en la devolución lleno queda el lavadero elegido
                c.Estado = EstadosIsotanque.DevolucionSolicitada;
                break;
            case EstadosIsotanque.Devuelto:
                if (c.DevolucionLleno && await db.Ciclos.FirstOrDefaultAsync(x => x.CicloOrigenId == c.Id) is { } reingreso)
                {
                    if (reingreso.CartaPorteRetiro is not null)
                        throw new InvalidOperationException("El reingreso desde el lavadero ya tiene carta de retiro: deshacé primero ese isotanque.");
                    db.Ciclos.Remove(reingreso);
                }
                await BorrarViaje(c.ViajeDevolucionId);
                c.ViajeDevolucionId = null; c.FechaDevuelto = null; c.Estado = EstadosIsotanque.DevolucionProgramada; break;
            default:
                throw new InvalidOperationException("No hay ningún paso para deshacer.");
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>Qué representa un viaje en el circuito, según sus lugares (lo usa el importador de viajes).</summary>
    public static string? RolSegunLugares(Lugar origen, Lugar destino) =>
        origen.EsPuerto ? "Abastecimiento"
        : destino.EsPlantaDescarga && !origen.EsPlantaDescarga ? RolesViaje.Retiro
        : origen.EsPlantaDescarga && !destino.EsPlantaDescarga ? RolesViaje.Devolucion
        : null;

    /// <summary>
    /// Engancha al ciclo del isotanque los viajes cargados desde el Excel de viajes, para que Isotanques quede igual que si
    /// se hubiera cargado desde la app:
    /// · Retiro (depósito → CILE/DAPSA): carta de retiro, entrada a YPF = fecha cargado. Con hora: ya salió vacío.
    /// · Devolución (CILE/DAPSA → lugar): salida vacío = fecha pedido, devuelto = fecha cargado.
    /// · Abastecimiento (puerto → Exologística): da por realizada la carga de puerto del mismo contenedor.
    /// Si el isotanque no tiene ciclo (no vino en un pedido cargado), se crea.
    /// </summary>
    /// <param name="sinFechaCarga">Cartas de retiro que vinieron sin fecha de salida: el isotanque está lleno en la playa.</param>
    public static async Task<int> VincularViajesAsync(FletesDbContext db, IEnumerable<Viaje> viajes, ISet<string>? sinFechaCarga = null)
    {
        var lugares = await db.Lugares.AsNoTracking().ToDictionaryAsync(l => l.Id);
        var lista = viajes.Where(v => v.LiquidacionId is null && !string.IsNullOrWhiteSpace(v.Isotanque))
            .Select(v => (Viaje: v, Rol: RolSegunLugares(lugares[v.OrigenId], lugares[v.DestinoId])))
            .Where(x => x.Rol is not null)
            // Primero los retiros, después las devoluciones; dentro de cada uno, por fecha.
            .OrderBy(x => x.Rol == RolesViaje.Retiro ? 0 : x.Rol == RolesViaje.Devolucion ? 1 : 2).ThenBy(x => x.Viaje.FechaPedido)
            .ToList();
        var n = 0;

        foreach (var (v, rol) in lista)
        {
            var iso = Normalizar(v.Isotanque);
            v.Isotanque = iso;

            if (rol == "Abastecimiento")
            {
                var carga = await db.CargasPuerto.FirstOrDefaultAsync(c => c.Contenedor == iso && c.ViajeId == null);
                if (carga is not null) { carga.ViajeId = v.Id; n++; }
                continue;
            }

            IsotanqueCiclo? c = v.CicloId is { } id ? await db.Ciclos.FirstOrDefaultAsync(x => x.Id == id) : null;
            if (rol == RolesViaje.Retiro)
            {
                c ??= await db.Ciclos.FirstOrDefaultAsync(x => x.CartaPorteRetiro == v.CartaPorte)
                   ?? await db.Ciclos.Where(x => x.Isotanque == iso && x.Estado != EstadosIsotanque.Devuelto && x.CartaPorteRetiro == null)
                                     .OrderBy(x => x.FechaPedido).FirstOrDefaultAsync()
                   ?? await NuevoCicloAsync(db, v, iso);
                var retiro = v.FechaPedido > v.FechaSalidaYPF ? v.FechaSalidaYPF : v.FechaPedido;
                c.CartaPorteRetiro = v.CartaPorte;
                c.ImpresaRetiro ??= DateTime.Now;   // vino del Excel: se imprimió por fuera de la app
                c.LugarRetiroId = v.OrigenId;
                c.PlantaId = v.DestinoId;
                c.FechaRetiro ??= retiro;
                c.FechaLlegadaPlaya ??= retiro;
                c.ViajeRetiroId = v.Id;
                if (sinFechaCarga?.Contains(v.CartaPorte) == true)
                {
                    // Lleno en la playa: todavía no entró a YPF. La fecha de carga la pone el paso "Entró a planta".
                    v.HoraSalida = null;
                    c.Estado = EstadoSegunFechas(c);
                    v.CicloId = c.Id;
                    v.Rol = rol;
                    await db.SaveChangesAsync();
                    n++;
                    continue;
                }
                c.FechaIngresoPlanta = v.FechaSalidaYPF;
                c.Interno ??= v.CileNro;
                if (v.HoraSalida is { } hora)
                {
                    // Con hora de salida ya salió vacío. Si después viene la carta de devolución, su fecha de pedido corrige el día.
                    c.HoraSalidaVacio = hora;
                    c.FechaSalidaVacio ??= v.FechaSalidaYPF;
                }
                c.ViajeRetiroId = v.Id;
            }
            else
            {
                c ??= await db.Ciclos.FirstOrDefaultAsync(x => x.CartaPorteDevolucion == v.CartaPorte)
                   ?? await db.Ciclos.Where(x => x.Isotanque == iso && x.Estado != EstadosIsotanque.Devuelto && x.CartaPorteDevolucion == null)
                                     .OrderByDescending(x => x.FechaPedido).FirstOrDefaultAsync()
                   ?? await NuevoCicloAsync(db, v, iso);
                c.CartaPorteDevolucion = v.CartaPorte;
                c.ImpresaDevolucion ??= DateTime.Now;   // vino del Excel: se imprimió por fuera de la app
                c.PlantaId ??= v.OrigenId;
                c.FechaSalidaVacio = v.FechaPedido;            // pedido de la carta de devolución = salida vacío de YPF
                c.FechaSolicitudDevolucion ??= v.FechaPedido;
                c.LugarDevolucionId = v.DestinoId;
                c.FechaDevolucionProgramada = v.FechaSalidaYPF;
                c.FechaDevuelto = v.FechaSalidaYPF;            // fecha cargado = devolución
                c.ReporteLavadero = Texto.Limpio(v.ReporteLavadero)?.ToUpperInvariant() ?? c.ReporteLavadero;
                c.ViajeDevolucionId = v.Id;
                // La hora de la fila de devolución es la de salida vacío de YPF: si la carta de retiro no la tenía, se la pasa
                // (ahí se evalúa la de 14 hs). En la devolución en sí nunca se cobra la de 14 hs.
                if (v.HoraSalida is { } horaVacio && c.HoraSalidaVacio is null)
                {
                    c.HoraSalidaVacio = horaVacio;
                    if (c.ViajeRetiroId is { } idRetiro)
                    {
                        var retiro = await db.Viajes.FirstOrDefaultAsync(x => x.Id == idRetiro && x.LiquidacionId == null);
                        if (retiro is not null) retiro.HoraSalida = horaVacio;
                    }
                }
                v.HoraSalida = null;
            }

            c.Estado = EstadoSegunFechas(c);
            v.CicloId = c.Id;
            v.Rol = rol;
            await db.SaveChangesAsync();
            n++;
        }
        return n;
    }

    /// <summary>El estado que corresponde según hasta dónde llegó el isotanque (nunca retrocede por sí solo).</summary>
    public static string EstadoSegunFechas(IsotanqueCiclo c) =>
        c.FechaDevuelto is not null ? EstadosIsotanque.Devuelto
        : c.CartaPorteDevolucion is not null ? EstadosIsotanque.DevolucionProgramada
        : c.FechaSolicitudDevolucion is not null ? EstadosIsotanque.DevolucionSolicitada
        : c.FechaSalidaVacio is not null ? EstadosIsotanque.VacioPlaya
        : c.FechaIngresoPlanta is not null ? EstadosIsotanque.EnPlanta
        : c.FechaLlegadaPlaya is not null && c.ViajeRetiroId is not null ? EstadosIsotanque.LlenoPlaya
        : EstadosIsotanque.ARetirar;

    private static async Task<IsotanqueCiclo> NuevoCicloAsync(FletesDbContext db, Viaje v, string iso)
    {
        var nombre = Texto.NombreLugar(v.Denominacion) is { Length: > 0 } d ? d : "SIN INFORMAR";
        var aditivo = await db.Aditivos.FirstOrDefaultAsync(a => a.Nombre == nombre);
        if (aditivo is null)
        {
            aditivo = new Aditivo { Nombre = nombre };
            db.Aditivos.Add(aditivo);
            await db.SaveChangesAsync();
        }
        var c = new IsotanqueCiclo
        {
            Isotanque = iso, AditivoId = aditivo.Id, FechaPedido = v.FechaPedido, Interno = v.CileNro,
            Estado = EstadosIsotanque.ARetirar, Observaciones = "Creado al importar viajes desde Excel"
        };
        db.Ciclos.Add(c);
        await db.SaveChangesAsync();
        return c;
    }

    /// <summary>
    /// Corrige errores de tipeo de un isotanque (número, producto, fechas, cartas, lugares) y copia los cambios a sus viajes
    /// sin liquidar, que se recalculan. Lo que pertenece a una carta ya liquidada no se puede cambiar.
    /// </summary>
    public async Task CorregirAsync(IsotanqueCiclo datos)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = await db.Ciclos.FirstAsync(x => x.Id == datos.Id);
        var vr = c.ViajeRetiroId is { } ir ? await db.Viajes.FirstOrDefaultAsync(v => v.Id == ir) : null;
        var vd = c.ViajeDevolucionId is { } id ? await db.Viajes.FirstOrDefaultAsync(v => v.Id == id) : null;

        // Lo que no se puede tocar porque su carta ya está liquidada
        if (vr is { LiquidacionId: not null } && (
                datos.CartaPorteRetiro != c.CartaPorteRetiro || datos.FechaPedido != c.FechaPedido || datos.FechaRetiro != c.FechaRetiro
                || datos.FechaLlegadaPlaya != c.FechaLlegadaPlaya || datos.FechaIngresoPlanta != c.FechaIngresoPlanta
                || datos.PlantaId != c.PlantaId || datos.HoraSalidaVacio != c.HoraSalidaVacio))
            throw new InvalidOperationException($"La carta de retiro {c.CartaPorteRetiro} ya está liquidada: sus datos no se pueden cambiar.");
        if (vd is { LiquidacionId: not null } && (
                datos.CartaPorteDevolucion != c.CartaPorteDevolucion || datos.FechaSalidaVacio != c.FechaSalidaVacio
                || datos.FechaDevuelto != c.FechaDevuelto || datos.LugarDevolucionId != c.LugarDevolucionId))
            throw new InvalidOperationException($"La carta de devolución {c.CartaPorteDevolucion} ya está liquidada: sus datos no se pueden cambiar.");

        // Isotanque: no puede quedar duplicado con otro ciclo abierto
        var iso = Normalizar(datos.Isotanque);
        if (iso.Length == 0) throw new InvalidOperationException("El número de isotanque es obligatorio.");
        if (iso != c.Isotanque && await db.Ciclos.AnyAsync(x => x.Id != c.Id && x.Isotanque == iso && x.Estado != EstadosIsotanque.Devuelto))
            throw new InvalidOperationException($"El isotanque {iso} ya está en curso en otro pedido.");

        // Cartas: el número no puede estar usado en otro lado
        async Task<string?> Carta(string? nueva, string? actual, int? viajePropio)
        {
            var cp = Texto.Limpio(nueva);
            if (cp is null || cp == actual) return cp;
            if (await db.Viajes.AnyAsync(v => v.CartaPorte == cp && v.Id != viajePropio))
                throw new InvalidOperationException($"La carta de porte {cp} ya está usada en otro viaje.");
            if (await db.Ciclos.Where(x => x.Id != c.Id && (x.CartaPorteRetiro == cp || x.CartaPorteDevolucion == cp)).Select(x => x.Isotanque).FirstOrDefaultAsync() is { } otro)
                throw new InvalidOperationException($"La carta de porte {cp} ya está asignada al isotanque {otro}.");
            return cp;
        }
        var cartaRetiro = await Carta(datos.CartaPorteRetiro, c.CartaPorteRetiro, c.ViajeRetiroId);
        var cartaDevolucion = await Carta(datos.CartaPorteDevolucion, c.CartaPorteDevolucion, c.ViajeDevolucionId);
        if (c.CartaPorteRetiro is not null && cartaRetiro is null) throw new InvalidOperationException("La carta de retiro no puede quedar vacía (para sacarla usá \"Deshacer el último paso\").");
        if (c.CartaPorteDevolucion is not null && cartaDevolucion is null) throw new InvalidOperationException("La carta de devolución no puede quedar vacía (para sacarla usá \"Deshacer el último paso\").");
        if (cartaRetiro is not null && cartaRetiro == cartaDevolucion) throw new InvalidOperationException("La carta de retiro y la de devolución no pueden tener el mismo número.");

        // Fechas en orden: retiro ≤ llegada a playa ≤ entrada a YPF ≤ salida vacío ≤ devolución.
        // El pedido de devolución solo tiene que ser posterior a la entrada a YPF (se pide anticipado).
        void Orden(DateOnly? antes, string nombreAntes, DateOnly? despues, string nombreDespues)
        {
            if (antes is { } a && despues is { } b && b < a)
                throw new InvalidOperationException($"{nombreDespues} ({b:dd/MM/yyyy}) no puede ser anterior a {nombreAntes} ({a:dd/MM/yyyy}).");
        }
        Orden(datos.FechaRetiro, "el retiro", datos.FechaLlegadaPlaya, "La llegada a la playa");
        Orden(datos.FechaLlegadaPlaya, "la llegada a la playa", datos.FechaIngresoPlanta, "La entrada a YPF");
        Orden(datos.FechaIngresoPlanta, "la entrada a YPF", datos.FechaSalidaVacio, "La salida vacío");
        Orden(datos.FechaIngresoPlanta, "la entrada a YPF", datos.FechaSolicitudDevolucion, "El pedido de devolución");   // puede ser anticipado
        Orden(datos.FechaSalidaVacio, "la salida vacío", datos.FechaDevolucionProgramada, "La fecha de devolución");
        Orden(datos.FechaSalidaVacio, "la salida vacío", datos.FechaDevuelto, "La devolución");

        // Se aplican solo los datos de los pasos que el isotanque ya hizo (no se adelanta el ciclo desde acá).
        c.Isotanque = iso;
        c.AditivoId = datos.AditivoId;
        c.FechaPedido = datos.FechaPedido;
        c.CodigoYpf = Texto.Limpio(datos.CodigoYpf);
        c.Interno = Texto.Limpio(datos.Interno)?.ToUpperInvariant();
        c.Observaciones = Texto.Limpio(datos.Observaciones);
        c.ReporteLavadero = Texto.Limpio(datos.ReporteLavadero)?.ToUpperInvariant();
        if (c.CartaPorteRetiro is not null)
        {
            c.CartaPorteRetiro = cartaRetiro;
            c.FechaRetiro = datos.FechaRetiro ?? c.FechaRetiro;
            c.LugarRetiroId = datos.LugarRetiroId ?? c.LugarRetiroId;
            c.PlantaId = datos.PlantaId ?? c.PlantaId;
        }
        if (c.FechaLlegadaPlaya is not null) c.FechaLlegadaPlaya = datos.FechaLlegadaPlaya ?? c.FechaLlegadaPlaya;
        if (c.FechaIngresoPlanta is not null) c.FechaIngresoPlanta = datos.FechaIngresoPlanta ?? c.FechaIngresoPlanta;
        if (c.FechaSalidaVacio is not null)
        {
            c.FechaSalidaVacio = datos.FechaSalidaVacio ?? c.FechaSalidaVacio;
            c.HoraSalidaVacio = datos.HoraSalidaVacio ?? c.HoraSalidaVacio;
            // El semi de salida define la estadía de la devolución: no se toca si la devolución ya está liquidada.
            if (vd?.LiquidacionId is null) c.SemiSalidaId = datos.SemiSalidaId;
        }
        if (c.FechaSolicitudDevolucion is not null) c.FechaSolicitudDevolucion = datos.FechaSolicitudDevolucion ?? c.FechaSolicitudDevolucion;
        if (c.CartaPorteDevolucion is not null)
        {
            c.CartaPorteDevolucion = cartaDevolucion;
            c.LugarDevolucionId = datos.LugarDevolucionId ?? c.LugarDevolucionId;
            c.FechaDevolucionProgramada = datos.FechaDevolucionProgramada ?? c.FechaDevolucionProgramada;
        }
        if (c.FechaDevuelto is not null)
        {
            c.FechaDevuelto = datos.FechaDevuelto ?? c.FechaDevuelto;
        }

        // Viajes sin liquidar: misma información que el isotanque
        var aditivo = await db.Aditivos.FirstAsync(a => a.Id == c.AditivoId);
        if (vr is { LiquidacionId: null })
        {
            var carga = c.FechaIngresoPlanta ?? c.FechaLlegadaPlaya ?? c.FechaRetiro ?? vr.FechaSalidaYPF;
            vr.CartaPorte = c.CartaPorteRetiro!;
            vr.FechaSalidaYPF = carga;
            vr.FechaPedido = c.FechaPedido > carga ? carga : c.FechaPedido;
            vr.DestinoId = c.PlantaId ?? vr.DestinoId;
            if (c.LugarRetiroId is { } lr) vr.OrigenId = lr;
            vr.HoraSalida = c.FechaSalidaVacio is not null ? c.HoraSalidaVacio : null;
            vr.Isotanque = c.Isotanque; vr.Denominacion = aditivo.Nombre; vr.CileNro = c.Interno;
            vr.FechaModificacion = DateTime.Now;
        }
        if (vd is { LiquidacionId: null })
        {
            vd.CartaPorte = c.CartaPorteDevolucion!;
            vd.FechaPedido = c.FechaSalidaVacio ?? vd.FechaPedido;
            vd.FechaSalidaYPF = c.FechaDevuelto ?? c.FechaDevolucionProgramada ?? vd.FechaSalidaYPF;
            vd.DestinoId = c.LugarDevolucionId ?? vd.DestinoId;
            vd.Isotanque = c.Isotanque; vd.Denominacion = aditivo.Nombre; vd.CileNro = c.Interno;
            vd.FechaModificacion = DateTime.Now;
        }
        if (vd is not null) vd.ReporteLavadero = c.ReporteLavadero;   // no toca importes: se sincroniza aunque esté liquidado

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await calculo.RecalcularPendientesAsync();
        eventos.NotificarCambios();
    }

    /// <summary>
    /// Borra el isotanque completo (su ciclo) y los viajes que generó, para corregir una carga equivocada.
    /// No se puede si alguno de esos viajes ya está liquidado.
    /// </summary>
    public async Task EliminarCicloAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = await db.Ciclos.FirstAsync(x => x.Id == cicloId);
        var viajes = await db.Viajes.Where(v => v.CicloId == cicloId || v.Id == c.ViajeRetiroId || v.Id == c.ViajeDevolucionId).ToListAsync();
        if (viajes.FirstOrDefault(v => v.LiquidacionId is not null) is { } liquidado)
            throw new InvalidOperationException($"La carta de porte {liquidado.CartaPorte} ya está liquidada: no se puede borrar este isotanque.");
        db.Viajes.RemoveRange(viajes);
        await db.SaveChangesAsync();
        db.Ciclos.Remove(c);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await adjuntos.EliminarDeCicloAsync(cicloId);   // las fotos del lavadero están en otra base
        eventos.NotificarCambios();
    }

    /// <summary>Borra un pedido que todavía no tiene carta de porte (por ejemplo, YPF lo canceló).</summary>
    public async Task EliminarPedidoAsync(int cicloId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.Ciclos.FirstAsync(x => x.Id == cicloId);
        if (c.Estado != EstadosIsotanque.ARetirar || c.CartaPorteRetiro is not null)
            throw new InvalidOperationException("Solo se puede borrar un pedido que todavía no tiene carta de porte.");
        db.Ciclos.Remove(c);
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    private static void Exigir(int? valor, string que)
    {
        if (valor is null or 0) throw new InvalidOperationException($"Elegí {que}.");
    }

    private static async Task<string> CartaLibreAsync(FletesDbContext db, string? carta, int cicloId)
    {
        var cp = Texto.Limpio(carta);
        if (cp is null) throw new InvalidOperationException("Escribí el número de carta de porte.");
        if (await db.Viajes.AnyAsync(v => v.CartaPorte == cp))
            throw new InvalidOperationException($"La carta de porte {cp} ya está usada en otro viaje.");
        var otro = await db.Ciclos.Where(c => c.Id != cicloId && (c.CartaPorteRetiro == cp || c.CartaPorteDevolucion == cp))
            .Select(c => c.Isotanque).FirstOrDefaultAsync();
        if (otro is not null) throw new InvalidOperationException($"La carta de porte {cp} ya está asignada al isotanque {otro}.");
        if (await db.CartasSueltas.AnyAsync(s => s.Numero == cp))
            throw new InvalidOperationException($"La carta de porte {cp} ya está usada en una carta extraordinaria o de puerto.");
        return cp;
    }

    private static async Task<Viaje> NuevoViajeAsync(FletesDbContext db, IsotanqueCiclo c, string rol, DatosPaso d,
        int origenId, int destinoId, DateOnly fechaPedido, DateOnly fechaCarga)
    {
        var chofer = d.ChoferId is { } cid ? await db.Choferes.FirstAsync(x => x.Id == cid) : null;
        var v = new Viaje
        {
            CartaPorte = rol == RolesViaje.Retiro ? c.CartaPorteRetiro! : c.CartaPorteDevolucion!,
            CicloId = c.Id, Rol = rol,
            // Si se mueve antes de su fecha de pedido no corre estadía: el viaje toma pedido = fecha de carga.
            FechaPedido = fechaPedido > fechaCarga ? fechaCarga : fechaPedido, FechaSalidaYPF = fechaCarga,
            SemiId = d.SemiId!.Value, ChoferId = chofer?.Id, Chofer = chofer?.Nombre,
            Tractor = Texto.Limpio(d.Tractor)?.ToUpperInvariant(),
            OrigenId = origenId, DestinoId = destinoId,
            Isotanque = c.Isotanque, Denominacion = c.Aditivo?.Nombre, CileNro = c.Interno,
            EnCurso = true
        };
        db.Viajes.Add(v);
        await db.SaveChangesAsync();
        return v;
    }
}
