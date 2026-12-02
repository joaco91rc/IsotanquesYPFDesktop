using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Foto en memoria del tarifario completo (son pocos cientos de filas): evita ir a la base por cada viaje.</summary>
public class TarifaSnapshot
{
    public required List<TarifaVigencia> Vigencias { get; init; }          // ordenadas por FechaDesde
    public required Dictionary<string, int> ListaIdPorCodigo { get; init; }
    public required Dictionary<(int Vig, int Lista, int Origen, int Destino), long> Rutas { get; init; }
    public required ILookup<int, TarifaConcepto> ConceptosPorVigencia { get; init; }

    public static async Task<TarifaSnapshot> CargarAsync(FletesDbContext db) => new()
    {
        Vigencias = await db.TarifaVigencias.AsNoTracking().OrderBy(v => v.FechaDesde).ToListAsync(),
        ListaIdPorCodigo = await db.TarifaListas.AsNoTracking().ToDictionaryAsync(l => l.Codigo, l => l.Id),
        Rutas = (await db.TarifaRutas.AsNoTracking().ToListAsync())
            .ToDictionary(r => (r.VigenciaId, r.ListaId, r.OrigenId, r.DestinoId), r => r.PrecioCent),
        ConceptosPorVigencia = (await db.TarifaConceptos.AsNoTracking().ToListAsync()).ToLookup(c => c.VigenciaId)
    };

    /// <summary>La vigencia que rige es la última que empezó antes o el mismo día de la salida de YPF.</summary>
    public TarifaVigencia? VigenciaPara(DateOnly fecha) => Vigencias.LastOrDefault(v => v.FechaDesde <= fecha);

    public long? Concepto(int vigenciaId, string tipo) =>
        ConceptosPorVigencia[vigenciaId].FirstOrDefault(c => c.Tipo == tipo)?.PrecioCent;

    public TarifaConcepto? Tramo(int vigenciaId, int km) =>
        ConceptosPorVigencia[vigenciaId]
            .Where(c => c.Tipo == TiposConcepto.TramoKm && km >= c.KmDesde && (c.KmHasta is null || km <= c.KmHasta))
            .OrderByDescending(c => c.KmDesde)
            .FirstOrDefault();
}

/// <summary>
/// Reglas de cálculo de un viaje (todas en un solo lugar). Cada carta de porte tiene su propia estadía:
/// 1. Normal = el semi es araña YPF → lista YPF. Si no, Eventual → lista GYT.
/// 2. Vigencia = la última con FechaDesde &lt;= FechaSalidaYPF (fecha de carga / entrada a YPF, o de devolución).
/// 3. Flete = precio de la ruta en esa lista y vigencia. Si la ruta no existe, se cobra por km (tramos).
///    Sin ruta y sin km → error que bloquea la liquidación.
/// 4. Estadía: días = FechaSalidaYPF − FechaPedido.
///    · Retiro (Exologística → CILE/DAPSA): desde el pedido hasta que entra a YPF (lleno en la playa de G&T).
///      Solo semis de G&T, × "Estadía CILE".
///    · Devolución: desde que sale vacío de YPF hasta la fecha de devolución, × "Estadía devolución".
///      La define el semi con el que SALIÓ de YPF (IsotanqueCiclo.SemiSalidaId o, si no se indicó, el del retiro),
///      no el que hace el viaje: salió en araña de YPF → sin estadía aunque se devuelva en un semi de G&T;
///      salió en semi de G&T → cobra aunque se devuelva en una araña de YPF. Sin ciclo (viaje suelto): el semi de la carta.
///    Las arañas de YPF no cobran estadía por días: son de uso exclusivo para YPF y no le quitan cupo a G&T.
/// 5. Estadía 14 hs: el isotanque sale vacío de YPF o DAPSA a las 14:01 o después. Va en la carta de retiro
///    (la que entró a YPF), cualquier semi. Nunca en las cartas de devolución.
/// 6. Abastecimiento (puerto → Exologística): días = ingreso a Exologística − pedido. Solo semis de G&T,
///    × "Estadía CILE". Sin estadía 14 hs.
/// 7. La carta de retiro queda "en curso" hasta que el isotanque sale vacío de YPF: recién ahí se conocen la estadía
///    (pedido → entrada a YPF) y la de 14 hs. No se liquida antes para no perderlas; se muestra aparte en "Cuánto llevamos".
/// </summary>
public class CalculoViajeService(IDbContextFactory<FletesDbContext> dbf, AppSettings settings)
{
    private static readonly TimeOnly CorteEstadia14 = new(14, 1);

    public const string ListaNormal = "YPF";
    public const string ListaEventual = "GYT";

    public void Calcular(Viaje v, Semi semi, Lugar origen, TarifaSnapshot t, IsotanqueCiclo? ciclo = null, bool? salioEnArana = null)
    {
        v.EsNormal = semi.EsAranaYPF;
        // Viajes del ciclo: el rol manda (un retiro desde una planta que también entrega, como LOGINTER, sigue siendo retiro).
        v.TipoMovimiento = v.Rol == RolesViaje.Devolucion ? TiposMovimiento.Devolucion
            : v.Rol == RolesViaje.Retiro ? TiposMovimiento.Cile
            : origen.TipoMovimientoComoOrigen;
        v.FleteCent = v.FleteKmCent = v.EstadiaCent = v.Estadia14Cent = 0;
        v.DiasEstadia = 0;
        v.AplicaEstadia14 = false;
        v.EnCurso = false;
        v.ErrorCalculo = null;
        v.VigenciaId = null;

        var errores = new List<string>();
        var vig = t.VigenciaPara(v.FechaSalidaYPF);
        if (vig is null)
        {
            v.ErrorCalculo = $"No hay tarifa vigente al {v.FechaSalidaYPF:dd/MM/yyyy}.";
            return;
        }
        v.VigenciaId = vig.Id;

        // Flete
        var lista = t.ListaIdPorCodigo[v.EsNormal == true ? ListaNormal : ListaEventual];
        if (t.Rutas.TryGetValue((vig.Id, lista, v.OrigenId, v.DestinoId), out var precio))
            v.FleteCent = precio;
        else if (v.Km is > 0)
        {
            var tramo = t.Tramo(vig.Id, v.Km.Value);
            if (tramo is null) errores.Add($"La vigencia {vig.Nombre} no tiene tramo para {v.Km} km.");
            else v.FleteKmCent = tramo.PrecioCent;
        }
        else errores.Add("Ruta sin tarifa: cargá los km del viaje.");

        // Estadías (misma regla para viajes del ciclo y viajes importados del Excel)
        var esDevolucion = v.TipoMovimiento == TiposMovimiento.Devolucion;
        v.EnCurso = ciclo is not null && v.Rol == RolesViaje.Retiro && ciclo.FechaSalidaVacio is null;

        int dias = 0;
        string? conceptoDias = null;
        // ¿El isotanque esperó en un semi de G&T? Retiro / abastecimiento: el semi de la carta. Devolución del ciclo: el semi con
        // el que salió vacío de YPF (la estadía corre mientras espera la devolución), no el que hace el viaje de devolución.
        var esperoEnSemiGyt = esDevolucion && v.Rol == RolesViaje.Devolucion && salioEnArana is { } enArana ? !enArana : v.EsNormal != true;
        if (esperoEnSemiGyt)   // las arañas de YPF son de uso exclusivo para YPF: nunca cobran estadía por días
        {
            dias = Math.Max(0, v.FechaSalidaYPF.DayNumber - v.FechaPedido.DayNumber);
            conceptoDias = esDevolucion ? TiposConcepto.EstadiaDevolucion : TiposConcepto.EstadiaCile;
        }
        var cartaQueEntroAYpf = v.Rol == RolesViaje.Retiro
            || (v.Rol is null && !origen.EsPuerto && v.TipoMovimiento == TiposMovimiento.Cile);
        var aplica14 = cartaQueEntroAYpf && v.HoraSalida is { } h && h >= CorteEstadia14;

        v.DiasEstadia = dias;
        if (dias > 0 && conceptoDias is not null)
        {
            var p = t.Concepto(vig.Id, conceptoDias) ?? t.Concepto(vig.Id, TiposConcepto.EstadiaCile);
            if (p is null) errores.Add($"La vigencia {vig.Nombre} no tiene valor de estadía.");
            else v.EstadiaCent = dias * p.Value;
        }
        if (aplica14)
        {
            var p = t.Concepto(vig.Id, TiposConcepto.Estadia14);
            if (p is null) errores.Add($"La vigencia {vig.Nombre} no tiene valor de estadía 14 hs.");
            else
            {
                v.AplicaEstadia14 = true;
                v.Estadia14Cent = p.Value;
            }
        }

        v.ErrorCalculo = errores.Count == 0 ? null : string.Join(" ", errores);
    }

    /// <summary>Avisos que no bloquean: se muestran para que alguien revise el dato.</summary>
    public List<string> Advertencias(Viaje v, DateOnly? referencia = null)
    {
        var hoy = referencia ?? DateOnly.FromDateTime(DateTime.Today);
        var lista = new List<string>();
        if (hoy.DayNumber - v.FechaSalidaYPF.DayNumber > settings.DiasAdvertenciaAntiguedad)
        {
            lista.Add($"Salida {v.FechaSalidaYPF:dd/MM/yyyy}: hace más de {settings.DiasAdvertenciaAntiguedad} días. Revisá la fecha.");
        }
        if (v.FechaSalidaYPF > hoy) lista.Add("La fecha de salida es posterior a hoy.");
        if (v.CicloId is null && v.HoraSalida is null && v.TipoMovimiento == TiposMovimiento.Cile)
            lista.Add("Sin hora de salida: no se pudo evaluar la estadía de 14 hs.");
        return lista;
    }

    /// <summary>Recalcula los viajes pendientes (por ejemplo, después de cargar una tarifa retroactiva).</summary>
    public async Task<int> RecalcularPendientesAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var t = await TarifaSnapshot.CargarAsync(db);
        var viajes = await db.Viajes.Include(v => v.Semi).Include(v => v.Origen)
            .Where(v => v.LiquidacionId == null).ToListAsync();
        var idsCiclo = viajes.Where(v => v.CicloId != null).Select(v => v.CicloId!.Value).Distinct().ToList();
        var ciclos = await db.Ciclos.AsNoTracking().Where(c => idsCiclo.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        // Semi con el que salió vacío cada ciclo (puede venir de un retiro ya liquidado): define la estadía de la devolución.
        var salioEnArana = await SalioEnAranaAsync(db, ciclos.Values);
        foreach (var v in viajes)
        {
            var ciclo = v.CicloId is { } cid ? ciclos.GetValueOrDefault(cid) : null;
            bool? enArana = ciclo is not null && salioEnArana.TryGetValue(ciclo.Id, out var a) ? a : null;
            Calcular(v, v.Semi!, v.Origen!, t, ciclo, enArana);
            v.FechaModificacion = DateTime.Now;
        }
        await db.SaveChangesAsync();
        return viajes.Count;
    }

    /// <summary>Semi con el que salió vacío cada ciclo: el indicado en la salida o, si no, el del viaje de retiro (cicloId → semiId).</summary>
    public static async Task<Dictionary<int, int?>> SemiDeSalidaAsync(FletesDbContext db, IEnumerable<IsotanqueCiclo> ciclos)
    {
        var lista = ciclos.ToList();
        var idsRetiro = lista.Where(c => c.SemiSalidaId is null && c.ViajeRetiroId != null).Select(c => c.ViajeRetiroId!.Value).ToList();
        var semiRetiro = idsRetiro.Count == 0 ? [] : (await db.Viajes.AsNoTracking().Where(v => idsRetiro.Contains(v.Id))
            .Select(v => new { v.Id, v.SemiId }).ToListAsync()).ToDictionary(v => v.Id, v => v.SemiId);
        return lista.ToDictionary(c => c.Id,
            c => c.SemiSalidaId ?? (c.ViajeRetiroId is { } r && semiRetiro.TryGetValue(r, out var s) ? s : (int?)null));
    }

    /// <summary>¿Salió vacío de YPF en una araña de YPF? (cicloId → sí/no; los ciclos sin semi conocido no figuran).</summary>
    public static async Task<Dictionary<int, bool>> SalioEnAranaAsync(FletesDbContext db, IEnumerable<IsotanqueCiclo> ciclos)
    {
        var semiDe = await SemiDeSalidaAsync(db, ciclos);
        var ids = semiDe.Values.OfType<int>().Distinct().ToList();
        var aranas = ids.Count == 0 ? [] : (await db.Semis.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.EsAranaYPF }).ToListAsync()).ToDictionary(x => x.Id, x => x.EsAranaYPF);
        return semiDe.Where(kv => kv.Value is { } id && aranas.ContainsKey(id)).ToDictionary(kv => kv.Key, kv => aranas[kv.Value!.Value]);
    }
}
