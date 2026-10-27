using System.Globalization;
using System.IO;
using ClosedXML.Excel;

namespace GyT.Fletes.Services;

/// <summary>Lectura tolerante de celdas: los Excel que se cargan a mano mezclan números, textos y fechas.</summary>
public static class ExcelLectura
{
    private static readonly string[] FormatosFecha = ["dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy", "d/M/yy", "yyyy-MM-dd", "dd-MM-yyyy"];

    /// <summary>Abre el libro aunque esté abierto en Excel (lectura compartida).</summary>
    public static XLWorkbook Abrir(string ruta)
    {
        try
        {
            using var fs = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var ms = new MemoryStream();
            fs.CopyTo(ms);
            ms.Position = 0;
            return new XLWorkbook(ms);
        }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new InvalidOperationException(
                "No se pudo leer el archivo. Si tiene contraseña de apertura, sacásela en Excel (Archivo › Información › Proteger libro) y probá de nuevo.", ex);
        }
    }

    public static string? Texto(IXLCell c)
    {
        var v = c.Value;
        if (v.IsBlank) return null;
        if (v.IsText) return Services.Texto.Limpio(v.GetText());
        if (v.IsNumber)
        {
            var n = v.GetNumber();
            return n == Math.Floor(n) ? ((long)n).ToString(CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture);
        }
        if (v.IsDateTime) return v.GetDateTime().ToString("dd/MM/yyyy");
        return Services.Texto.Limpio(c.GetFormattedString());
    }

    public static DateOnly? Fecha(IXLCell c)
    {
        var v = c.Value;
        if (v.IsBlank) return null;
        if (v.IsDateTime) return DateOnly.FromDateTime(v.GetDateTime());
        if (v.IsNumber)
        {
            var n = v.GetNumber();
            return n is > 20000 and < 80000 ? DateOnly.FromDateTime(DateTime.FromOADate(n)) : null;
        }
        if (v.IsText && DateTime.TryParseExact(v.GetText().Trim(), FormatosFecha, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return DateOnly.FromDateTime(d);
        return null;
    }

    public static TimeOnly? Hora(IXLCell c)
    {
        var v = c.Value;
        if (v.IsBlank) return null;
        if (v.IsTimeSpan) return TimeOnly.FromTimeSpan(v.GetTimeSpan());
        if (v.IsDateTime) return TimeOnly.FromDateTime(v.GetDateTime());
        if (v.IsNumber)
        {
            var frac = v.GetNumber() % 1;
            return frac >= 0 ? TimeOnly.FromTimeSpan(TimeSpan.FromDays(frac)) : null;
        }
        if (v.IsText && TimeOnly.TryParse(v.GetText().Trim().Replace(".", ":"), CultureInfo.InvariantCulture, out var t)) return t;
        return null;
    }

    public static int? Entero(IXLCell c)
    {
        var v = c.Value;
        if (v.IsNumber) return (int)Math.Round(v.GetNumber());
        if (v.IsText && int.TryParse(v.GetText().Trim(), out var n)) return n;
        return null;
    }

    public static long? Importe(IXLCell c)
    {
        var v = c.Value;
        if (v.IsNumber) return Dinero.DeDecimal((decimal)v.GetNumber());
        if (v.IsText && Dinero.TryParse(v.GetText(), out var cent)) return cent;
        return null;
    }
}
