using ClosedXML.Excel;
using GyT.Fletes.Components.Shared;

namespace GyT.Fletes.Services;

public enum EstadoFilaAbm { Nuevo, Actualiza, SinCambios, Error }

public class FilaAbm<T>
{
    public int Fila { get; init; }
    public string Clave { get; init; } = "";
    public required T Item { get; init; }
    public EstadoFilaAbm Estado { get; set; }
    public List<string> Mensajes { get; } = [];
    public string Detalle => string.Join(" · ", Mensajes);
    public bool SeGuarda => Estado is EstadoFilaAbm.Nuevo or EstadoFilaAbm.Actualiza;
}

/// <summary>
/// Importa y exporta cualquier maestro a Excel usando los mismos [AbmCampo] que arman la pantalla:
/// las columnas se reconocen por la etiqueta, el nombre de la propiedad o sus alias; el campo marcado como Clave
/// decide si la fila es nueva o actualiza una existente. Las columnas que no vienen no se tocan.
/// </summary>
public class AbmExcelService
{
    private static readonly string[] Verdadero = ["SI", "S", "X", "1", "TRUE", "VERDADERO", "ACTIVO"];
    private static readonly string[] Falso = ["NO", "N", "0", "FALSE", "FALSO", "INACTIVO"];

    public static string ClaveDe(AbmCampo campo, string? valor) =>
        campo.Meta.EsPatente ? Patentes.Normalizar(valor) : Texto.Clave(valor);

    /// <param name="campos">Los de la pantalla (con las opciones leídas de la base). Si no vienen, se leen del tipo.</param>
    public List<FilaAbm<T>> Analizar<T>(string ruta, List<T> existentes, List<AbmCampo>? campos = null) where T : class, new()
    {
        campos ??= AbmCampo.De<T>();
        var clave = campos.FirstOrDefault(c => c.Meta.Clave)
            ?? throw new InvalidOperationException("Este maestro no tiene un campo clave para importar.");

        using var wb = ExcelLectura.Abrir(ruta);
        var hoja = wb.Worksheets.First();
        var (filaEnc, columnas) = BuscarEncabezados(hoja, campos);
        if (!columnas.ContainsValue(clave))
            throw new InvalidOperationException($"No encontré la columna \"{clave.Meta.Etiqueta}\" en la primera hoja. Descargá la planilla con \"Exportar a Excel\" para ver el formato.");

        var porClave = existentes.GroupBy(e => ClaveDe(clave, clave.Prop.GetValue(e) as string))
            .ToDictionary(g => g.Key, g => g.First());
        var vistas = new Dictionary<string, int>();
        var filas = new List<FilaAbm<T>>();
        var ultima = hoja.LastRowUsed()?.RowNumber() ?? filaEnc;

        for (var r = filaEnc + 1; r <= ultima; r++)
        {
            var textos = columnas.ToDictionary(kv => kv.Value, kv => ExcelLectura.Texto(hoja.Cell(r, kv.Key)));
            if (textos.Values.All(string.IsNullOrWhiteSpace)) continue;

            var valorClave = textos[clave];
            var k = ClaveDe(clave, valorClave);
            var existente = (k.Length > 0 || clave.Meta.ClaveOpcional) && porClave.TryGetValue(k, out var e) ? e : null;
            var item = existente is null ? new T() : AbmCampo.Clonar(existente);
            var textoClave = k.Length > 0 && clave.Meta.EsPatente ? k
                : k.Length == 0 && clave.Meta.ClaveOpcional ? $"(sin {clave.Meta.Etiqueta.ToLowerInvariant()})" : valorClave ?? "";
            var fila = new FilaAbm<T> { Fila = r, Clave = textoClave, Item = item };
            filas.Add(fila);

            if (k.Length == 0 && !clave.Meta.ClaveOpcional) { Error(fila, $"Falta {clave.Meta.Etiqueta.ToLowerInvariant()}."); continue; }
            if (vistas.TryGetValue(k, out var previa))
            {
                Error(fila, k.Length == 0
                    ? $"Repetido en el archivo: la fila {previa} también viene sin {clave.Meta.Etiqueta.ToLowerInvariant()}."
                    : $"{valorClave} está repetido en el archivo (igual a la fila {previa}). Va uno por {clave.Meta.Etiqueta.ToLowerInvariant()}.");
                continue;
            }
            vistas[k] = r;

            var cambios = false;
            foreach (var (campo, texto) in textos)
            {
                if (string.IsNullOrWhiteSpace(texto)) continue;   // columna vacía: se deja como está
                var (ok, valor, mensaje) = Convertir(campo, texto);
                if (!ok) { Error(fila, mensaje!); continue; }
                if (!Equals(campo.Prop.GetValue(item), valor)) { campo.Prop.SetValue(item, valor); cambios = true; }
            }

            if (fila.Estado == EstadoFilaAbm.Error) continue;
            if (existente is null)
            {
                foreach (var req in campos.Where(c => c.Meta.Requerido && !c.EsBool))
                    if (string.IsNullOrWhiteSpace(req.Prop.GetValue(item) as string)) Error(fila, $"Falta {req.Meta.Etiqueta.ToLowerInvariant()}.");
                if (fila.Estado != EstadoFilaAbm.Error) fila.Estado = EstadoFilaAbm.Nuevo;
            }
            else fila.Estado = cambios ? EstadoFilaAbm.Actualiza : EstadoFilaAbm.SinCambios;
        }
        return filas;
    }

    /// <summary>Planilla con lo que hay cargado (sirve de plantilla y para editar en masa), con desplegables en las opciones.</summary>
    public void Exportar<T>(string ruta, string titulo, List<T> items, List<AbmCampo>? campos = null) where T : class
    {
        campos ??= AbmCampo.De<T>();
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add(titulo.Length > 31 ? titulo[..31] : titulo);
        var listas = wb.Worksheets.Add("Listas");

        for (var c = 0; c < campos.Count; c++)
        {
            var campo = campos[c];
            var celda = ws.Cell(1, c + 1);
            celda.Value = campo.Meta.Etiqueta;
            if (campo.Meta.Ayuda is { } ayuda) celda.CreateComment().AddText(ayuda);

            var opciones = campo.EsBool ? new[] { "SI", "NO" } : campo.Opciones;
            if (opciones.Length > 0)
            {
                for (var i = 0; i < opciones.Length; i++) listas.Cell(i + 1, c + 1).Value = opciones[i];
                ws.Range(2, c + 1, 2000, c + 1).CreateDataValidation()
                    .List(listas.Range(1, c + 1, opciones.Length, c + 1), true);
            }

            for (var r = 0; r < items.Count; r++)
            {
                var v = campo.Prop.GetValue(items[r]);
                ws.Cell(r + 2, c + 1).Value = v switch
                {
                    bool b => b ? "SI" : "NO",
                    null => "",
                    _ => v.ToString()
                };
            }
        }
        ws.Range(1, 1, 1, campos.Count).Style
            .Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#C8102E"));
        ws.Row(1).Height = 22;
        ws.SheetView.FreezeRows(1);
        ws.Columns(1, campos.Count).AdjustToContents();
        foreach (var col in ws.Columns(1, campos.Count)) col.Width = Math.Max(col.Width, 16);
        listas.Hide();
        wb.SaveAs(ruta);
    }

    private static void Error<T>(FilaAbm<T> f, string m)
    {
        f.Estado = EstadoFilaAbm.Error;
        f.Mensajes.Add(m);
    }

    private static (bool Ok, object? Valor, string? Mensaje) Convertir(AbmCampo campo, string texto)
    {
        var t = texto.Trim();
        if (campo.EsBool)
        {
            var k = Texto.Clave(t);
            if (Verdadero.Contains(k)) return (true, true, null);
            if (Falso.Contains(k)) return (true, false, null);
            return (false, null, $"{campo.Meta.Etiqueta}: \"{t}\" no es SI o NO.");
        }
        if (campo.Opciones.Length > 0)
        {
            var k = Texto.Clave(t);
            var opcion = campo.Opciones.FirstOrDefault(o => Texto.Clave(o) == k)
                ?? Equivalencia(campo, k)
                ?? campo.Opciones.FirstOrDefault(o => Texto.Clave(o).StartsWith(k) || k.StartsWith(Texto.Clave(o)));
            return opcion is null
                ? (false, null, $"{campo.Meta.Etiqueta}: \"{t}\" no es válido ({string.Join(" / ", campo.Opciones)}).")
                : (true, opcion, null);
        }
        var valor = campo.Meta.EsPatente ? Patentes.Normalizar(t) : campo.Meta.Mayusculas ? t.ToUpperInvariant() : t;
        return (true, valor, null);
    }

    private static string? Equivalencia(AbmCampo campo, string clave) =>
        campo.Meta.Equivalencias?.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2 && Texto.Clave(p[0]) == clave)
            .Select(p => p[1].Trim())
            .FirstOrDefault();

    private static (int Fila, Dictionary<int, AbmCampo> Columnas) BuscarEncabezados(IXLWorksheet hoja, List<AbmCampo> campos)
    {
        for (var r = 1; r <= 10; r++)
        {
            var mapa = new Dictionary<int, AbmCampo>();
            foreach (var celda in hoja.Row(r).CellsUsed())
            {
                var k = Texto.Clave(celda.GetString());
                var campo = campos.FirstOrDefault(c => Nombres(c).Contains(k))
                         ?? campos.FirstOrDefault(c => Nombres(c).Any(n => k.StartsWith(n + " ")));
                if (campo is not null && !mapa.ContainsValue(campo)) mapa[celda.Address.ColumnNumber] = campo;
            }
            if (mapa.Values.Any(c => c.Meta.Clave)) return (r, mapa);
        }
        return (1, new Dictionary<int, AbmCampo>());
    }

    private static IEnumerable<string> Nombres(AbmCampo c) =>
        new[] { c.Meta.Etiqueta, c.Prop.Name }
            .Concat(c.Meta.Alias?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [])
            .Select(Texto.Clave);
}
