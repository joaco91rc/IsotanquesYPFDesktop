using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public enum EstadoTalonario { EnUso, Proximo, Agotado, Vencido }

public record TalonarioResumen(Talonario T, int Usados, int? UltimoUsado, EstadoTalonario Estado)
{
    public int Quedan => T.Hasta - (UltimoUsado ?? T.Desde - 1);
}

/// <summary>
/// Talonarios de remitos cargados. Se usa el primero (por numeración) que no esté vencido ni agotado; cuando se termina
/// o vence, el siguiente número sale solo del próximo. Es singleton: los avisos se muestran mientras se escribe el número
/// y no pueden ir a la base en cada tecla (la foto se actualiza al pedir el siguiente número y al guardar talonarios).
/// </summary>
public class TalonariosService(IDbContextFactory<FletesDbContext> dbf)
{
    private List<TalonarioResumen> _resumen = [];
    private bool _cargado;

    private static DateOnly Hoy => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Talonarios con lo usado de cada uno, ordenados por numeración.</summary>
    public async Task<List<TalonarioResumen>> ResumenAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        var talonarios = await db.Talonarios.AsNoTracking().OrderBy(t => t.Desde).ToListAsync();
        var usados = await NumerosUsadosAsync(db);

        var lista = new List<TalonarioResumen>();
        var hayEnUso = false;
        foreach (var t in talonarios)
        {
            var propios = usados.Where(t.Contiene).ToList();
            int? ultimo = propios.Count > 0 ? propios.Max() : null;
            EstadoTalonario estado;
            if (t.Vencido(Hoy)) estado = EstadoTalonario.Vencido;
            else if (ultimo >= t.Hasta) estado = EstadoTalonario.Agotado;
            else if (!hayEnUso) { estado = EstadoTalonario.EnUso; hayEnUso = true; }
            else estado = EstadoTalonario.Proximo;
            lista.Add(new TalonarioResumen(t, propios.Count, ultimo, estado));
        }
        _resumen = lista;
        _cargado = true;
        return lista;
    }

    /// <summary>El que se está usando (null si no hay ninguno vigente).</summary>
    public TalonarioResumen? Vigente => _resumen.FirstOrDefault(r => r.Estado == EstadoTalonario.EnUso);

    /// <summary>Próximo número: el último usado del talonario en uso + 1 (o su primer número si recién empieza).</summary>
    public async Task<string?> SiguienteNumeroAsync()
    {
        await ResumenAsync();
        return Vigente is { } v ? ((v.UltimoUsado ?? v.T.Desde - 1) + 1).ToString() : null;
    }

    /// <summary>
    /// Números para un lote de cartas a partir de <paramref name="desde"/>: si el talonario se termina en el medio,
    /// sigue con el próximo talonario cargado (sin saltar a números que no existen en el papel).
    /// </summary>
    public List<int> Numeros(int desde, int cantidad)
    {
        var usables = _resumen.Where(r => r.Estado is EstadoTalonario.EnUso or EstadoTalonario.Proximo).Select(r => r.T).ToList();
        var lista = new List<int>(cantidad);
        var n = desde;
        var actual = usables.FirstOrDefault(t => t.Contiene(n));
        while (lista.Count < cantidad)
        {
            if (actual is not null && n > actual.Hasta)
            {
                var hasta = actual.Hasta;
                actual = usables.FirstOrDefault(t => t.Desde > hasta);
                if (actual is not null) n = Math.Max(n, actual.Desde);   // se terminó el talonario: sigue en el próximo
            }
            lista.Add(n++);
        }
        return lista;
    }

    /// <summary>Avisos del talonario: CAI vencido o por vencer, número fuera de los talonarios, pocos remitos.</summary>
    public List<(bool Bloquea, string Texto)> Avisos(string? numero = null)
    {
        var lista = new List<(bool, string)>();
        if (!_cargado) return lista;
        var vigente = Vigente;
        var hayProximo = _resumen.Any(r => r.Estado == EstadoTalonario.Proximo);

        if (vigente is null)
            lista.Add((true, _resumen.Count == 0
                ? "No hay talonarios de remitos cargados. Cargalos en Configuración › Talonarios."
                : "No queda ningún talonario vigente (vencidos o terminados). Cargá el nuevo en Configuración › Talonarios."));
        else
        {
            if (vigente.T.Vencimiento is { } vto && !hayProximo)
            {
                var dias = vto.DayNumber - Hoy.DayNumber;
                if (dias <= 15)
                    lista.Add((false, $"El CAI de los remitos vence el {vto:dd/MM/yyyy} ({(dias == 0 ? "hoy" : $"en {dias} días")}). Pedí el talonario nuevo a la imprenta."));
            }
            if (vigente.Quedan < 50 && !hayProximo)
                lista.Add((false, $"Quedan {vigente.Quedan} remitos en el talonario {vigente.T.Desde}–{vigente.T.Hasta} y no hay otro cargado."));
        }

        if (numero is not null && vigente is not null)
        {
            var n = CartaPorteService.Numero(numero);
            var t = n is { } x ? _resumen.FirstOrDefault(r => r.T.Contiene(x)) : null;
            if (t is null)
                lista.Add((false, $"El número {numero} no está en ningún talonario cargado."));
            else if (t.Estado == EstadoTalonario.Vencido)
                lista.Add((true, $"El número {numero} es del talonario con CAI {t.T.Cai}, que venció el {t.T.Vencimiento:dd/MM/yyyy}: ese remito ya no se puede usar."));
        }
        return lista;
    }

    public async Task GuardarAsync(Talonario t)
    {
        t.Cai = new string((t.Cai ?? "").Where(char.IsDigit).ToArray());
        t.Observaciones = Texto.Limpio(t.Observaciones);
        if (t.Cai.Length != 14) throw new InvalidOperationException("El C.A.I. tiene que tener 14 números (está en el pie del remito).");
        if (t.Desde <= 0 || t.Hasta < t.Desde) throw new InvalidOperationException("El rango de numeración no es válido: \"hasta\" tiene que ser mayor o igual que \"desde\".");
        if (t.Vencimiento is null) throw new InvalidOperationException("Cargá la fecha de vencimiento del CAI.");

        await using var db = await dbf.CreateDbContextAsync();
        if (await db.Talonarios.AsNoTracking().Where(x => x.Id != t.Id && x.Desde <= t.Hasta && t.Desde <= x.Hasta).FirstOrDefaultAsync() is { } pisa)
            throw new InvalidOperationException($"El rango {t.Desde}–{t.Hasta} se pisa con el talonario {pisa.Desde}–{pisa.Hasta}.");
        if (t.Id != 0)
        {
            // Si achica el rango, no puede dejar afuera cartas ya emitidas.
            var anterior = await db.Talonarios.AsNoTracking().FirstAsync(x => x.Id == t.Id);
            var afuera = (await NumerosUsadosAsync(db)).Where(n => anterior.Contiene(n) && !t.Contiene(n)).OrderBy(n => n).ToList();
            if (afuera.Count > 0)
                throw new InvalidOperationException($"Ya hay cartas emitidas con números que quedarían afuera del rango (ej. {afuera[0]}).");
            db.Talonarios.Update(t);
        }
        else db.Talonarios.Add(t);
        await db.SaveChangesAsync();
        await ResumenAsync();
    }

    public async Task EliminarAsync(int id)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var t = await db.Talonarios.FirstAsync(x => x.Id == id);
        var usados = (await NumerosUsadosAsync(db)).Count(t.Contiene);
        if (usados > 0) throw new InvalidOperationException($"Este talonario ya tiene {usados} cartas emitidas: no se puede borrar.");
        db.Talonarios.Remove(t);
        await db.SaveChangesAsync();
        await ResumenAsync();
    }

    /// <summary>Números de remito ya usados: viajes (incluye los importados del Excel), cartas de los isotanques y cartas sueltas.</summary>
    private static async Task<HashSet<int>> NumerosUsadosAsync(FletesDbContext db) =>
        (await db.Viajes.Select(v => v.CartaPorte).ToListAsync())
            .Concat(await db.Ciclos.Where(c => c.CartaPorteRetiro != null).Select(c => c.CartaPorteRetiro!).ToListAsync())
            .Concat(await db.Ciclos.Where(c => c.CartaPorteDevolucion != null).Select(c => c.CartaPorteDevolucion!).ToListAsync())
            .Concat(await db.CartasSueltas.Select(c => c.Numero).ToListAsync())
            .Select(CartaPorteService.Numero).Where(n => n is not null).Select(n => n!.Value).ToHashSet();
}
