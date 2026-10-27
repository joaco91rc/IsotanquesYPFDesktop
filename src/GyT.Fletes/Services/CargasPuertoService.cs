using ClosedXML.Excel;
using GyT.Fletes.Data;
using Microsoft.EntityFrameworkCore;
using System.IO;

namespace GyT.Fletes.Services;

public class FilaCargaPuerto
{
    public int Fila { get; init; }
    public required CargaPuerto Carga { get; init; }
    public bool Error { get; set; }
    public bool Omitida { get; set; }
    public List<string> Mensajes { get; } = [];
    public string Detalle => string.Join(" · ", Mensajes);
}

public class ResultadoCargasPuerto
{
    public required string Archivo { get; init; }
    public List<FilaCargaPuerto> Filas { get; } = [];
    /// <summary>Terminal del Excel → lugar (puerto) de la app. Las que no se reconocen las elige el administrativo.</summary>
    public Dictionary<string, int?> Terminales { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Nuevas => Filas.Count(f => !f.Error && !f.Omitida);
}

/// <summary>
/// Importa el Excel de YPF con las cargas que salen del puerto hacia Exologística (hoja con CONTENEDOR, TERMINAL, REMITO DOXA…).
/// Quedan como "a completar" hasta que se hace el viaje; ahí se cargan semi, tractor y chofer y pasan a Pendientes.
/// </summary>
public class CargasPuertoService(IDbContextFactory<FletesDbContext> dbf, AppEvents eventos)
{
    // Terminales que no se llaman igual que el lugar de la app.
    private static readonly Dictionary<string, string> Equivalencias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TERMINAL 4"] = "PUERTO BS AS", ["T4"] = "PUERTO BS AS", ["APM"] = "PUERTO BS AS", ["APM TERMINALS"] = "PUERTO BS AS",
        ["PUERTO BUENOS AIRES"] = "PUERTO BS AS", ["TEC PLATA"] = "TECPLATA", ["EXOLGAN DOCK SUD"] = "EXOLGAN",
    };

    public async Task<ResultadoCargasPuerto> AnalizarAsync(string ruta)
    {
        using var wb = ExcelLectura.Abrir(ruta);
        var (hoja, filaEnc, col) = Buscar(wb)
            ?? throw new InvalidOperationException("No encontré la tabla de cargas: tiene que haber una columna \"CONTENEDOR\".");

        await using var db = await dbf.CreateDbContextAsync();
        var puertos = await db.Lugares.AsNoTracking().Where(l => l.EsPuerto && l.Activo).ToListAsync();
        var existentes = await db.CargasPuerto.AsNoTracking().Select(c => new { c.Contenedor, c.RemitoDoxa, c.PedidoYpf }).ToListAsync();
        var viajes = (await db.Viajes.AsNoTracking().Select(v => v.CartaPorte).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var res = new ResultadoCargasPuerto { Archivo = Path.GetFileName(ruta) };
        var ultima = hoja.LastRowUsed()?.RowNumber() ?? filaEnc;
        for (var r = filaEnc + 1; r <= ultima; r++)
        {
            string? T(string k) => col.TryGetValue(k, out var c) ? ExcelLectura.Texto(hoja.Cell(r, c)) : null;
            DateOnly? F(string k) => col.TryGetValue(k, out var c) ? ExcelLectura.Fecha(hoja.Cell(r, c)) : null;

            var contenedor = IsotanquesService.Normalizar(T("CONTENEDOR"));
            if (contenedor.Length == 0) continue;
            var carga = new CargaPuerto
            {
                Contenedor = contenedor, Producto = Texto.NombreLugar(T("PRODUCTO")),
                InternoCile = T("INTERNO CILE")?.ToUpperInvariant(), PedidoYpf = T("PEDIDO YPF"), RemitoDoxa = T("REMITO DOXA"),
                Buque = T("BUQUE"), Terminal = Texto.NombreLugar(T("TERMINAL")), Eta = F("ETA"), SalidaPuerto = F("SALIDA DE PUERTO"),
                VencimientoForzoso = F("FECHA VENCIMIENTO DEL FORZOSO"), Archivo = res.Archivo,
                Kilos = col.TryGetValue("CANTIDAD", out var cc) && hoja.Cell(r, cc).Value.IsNumber ? hoja.Cell(r, cc).Value.GetNumber() : null,
            };
            var f = new FilaCargaPuerto { Fila = r, Carga = carga };
            res.Filas.Add(f);

            if (existentes.Any(e => e.Contenedor == contenedor && (e.RemitoDoxa == carga.RemitoDoxa || e.PedidoYpf == carga.PedidoYpf))
                || viajes.Contains(carga.Identificador)
                || res.Filas.Take(res.Filas.Count - 1).Any(o => o.Carga.Identificador == carga.Identificador))
            {
                f.Omitida = true;
                f.Mensajes.Add("Ya está cargada.");
                continue;
            }
            if (carga.SalidaPuerto is null && carga.Eta is null) f.Mensajes.Add("Sin fecha de salida de puerto: se completa al hacer el viaje.");

            if (carga.Terminal is { Length: > 0 } t && !res.Terminales.ContainsKey(t))
            {
                var nombre = Equivalencias.TryGetValue(t, out var eq) ? eq : t;
                res.Terminales[t] = puertos.FirstOrDefault(p => Texto.Clave(p.Nombre) == Texto.Clave(nombre))?.Id;
            }
        }
        return res;
    }

    public async Task<int> ConfirmarAsync(ResultadoCargasPuerto res)
    {
        var sinPuerto = res.Terminales.Where(t => t.Value is null).Select(t => t.Key).ToList();
        if (sinPuerto.Count > 0) throw new InvalidOperationException($"Elegí a qué puerto corresponde: {string.Join(", ", sinPuerto)}.");

        await using var db = await dbf.CreateDbContextAsync();
        var n = 0;
        foreach (var f in res.Filas.Where(f => !f.Error && !f.Omitida))
        {
            f.Carga.OrigenId = f.Carga.Terminal is { } t && res.Terminales.TryGetValue(t, out var id) ? id : null;
            db.CargasPuerto.Add(f.Carga);
            n++;
        }
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
        return n;
    }

    public async Task<List<CargaPuerto>> AcompletarAsync()
    {
        await using var db = await dbf.CreateDbContextAsync();
        return await db.CargasPuerto.AsNoTracking().Include(c => c.Origen).Where(c => c.ViajeId == null)
            .OrderBy(c => c.SalidaPuerto).ThenBy(c => c.Contenedor).ToListAsync();
    }

    public async Task MarcarRealizadaAsync(int cargaId, int viajeId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var c = await db.CargasPuerto.FirstAsync(x => x.Id == cargaId);
        c.ViajeId = viajeId;
        await db.SaveChangesAsync();
        eventos.NotificarCambios();
    }

    public async Task EliminarAsync(int cargaId)
    {
        await using var db = await dbf.CreateDbContextAsync();
        await db.CargasPuerto.Where(c => c.Id == cargaId && c.ViajeId == null).ExecuteDeleteAsync();
        eventos.NotificarCambios();
    }

    private static (IXLWorksheet, int, Dictionary<string, int>)? Buscar(XLWorkbook wb)
    {
        string[] nombres = ["CONTENEDOR", "PRODUCTO", "INTERNO CILE", "PEDIDO YPF", "REMITO DOXA", "BUQUE", "CANTIDAD",
                            "ETA", "SALIDA DE PUERTO", "FECHA VENCIMIENTO DEL FORZOSO", "TERMINAL"];
        foreach (var hoja in wb.Worksheets)
            for (var r = 1; r <= 10; r++)
            {
                var mapa = new Dictionary<string, int>();
                foreach (var celda in hoja.Row(r).CellsUsed())
                {
                    var k = Texto.Clave(celda.GetString());
                    var n = nombres.FirstOrDefault(x => k == x) ?? (k.StartsWith("FECHA VENC") ? "FECHA VENCIMIENTO DEL FORZOSO" : null);
                    if (n is not null && !mapa.ContainsKey(n)) mapa[n] = celda.Address.ColumnNumber;
                }
                if (mapa.ContainsKey("CONTENEDOR")) return (hoja, r, mapa);
            }
        return null;
    }
}
