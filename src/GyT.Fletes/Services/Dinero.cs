using System.Globalization;

namespace GyT.Fletes.Services;

/// <summary>Todos los importes viajan en centavos (long). Solo se convierten para mostrar o exportar.</summary>
public static class Dinero
{
    public static readonly CultureInfo Ar = CultureInfo.GetCultureInfo("es-AR");

    /// <summary>"$ 1.234,56" con espacio duro: el importe nunca se parte en dos renglones.</summary>
    public static string Fmt(long cent) => "$\u00A0" + (cent / 100m).ToString("N2", Ar);
    public static string FmtOGuion(long cent) => cent == 0 ? "—" : Fmt(cent);
    public static decimal ADecimal(long cent) => cent / 100m;
    public static long DeDecimal(decimal monto) => (long)Math.Round(monto * 100m, MidpointRounding.AwayFromZero);
    public static long AplicarPorcentaje(long cent, decimal pct) =>
        (long)Math.Round(cent * (1 + pct / 100m), MidpointRounding.AwayFromZero);
    public static string Pct(double pct) => (pct >= 0 ? "+" : "") + pct.ToString("N2", Ar) + "\u00A0%";

    /// <summary>Acepta números de Excel o texto tipo "$ 1.234.567,89" / "1234567.89".</summary>
    public static bool TryParse(string? texto, out long cent)
    {
        cent = 0;
        if (string.IsNullOrWhiteSpace(texto)) return false;
        var t = texto.Replace("$", "").Replace(" ", "").Trim();
        if (t.Contains(',') && t.Contains('.')) t = t.Replace(".", "").Replace(',', '.');
        else if (t.Contains(',')) t = t.Replace(',', '.');
        if (!decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return false;
        cent = DeDecimal(d);
        return true;
    }

    public static string NombreMes(DateOnly fecha)
    {
        var mes = Ar.DateTimeFormat.GetMonthName(fecha.Month);
        return char.ToUpper(mes[0]) + mes[1..] + " " + fecha.Year;
    }
}
