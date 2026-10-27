using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GyT.Fletes.Services;

public static partial class Texto
{
    /// <summary>Mayúsculas, sin acentos ni º, espacios simples. Sirve para comparar encabezados y nombres.</summary>
    public static string Clave(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sinAcentos = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c != 'º' && c != '°')
                sinAcentos.Append(c);
        return Espacios().Replace(sinAcentos.ToString().ToUpperInvariant(), " ").Trim();
    }

    /// <summary>Nombre de lugar prolijo: trim, espacios simples y mayúsculas (respeta acentos).</summary>
    public static string NombreLugar(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : Espacios().Replace(s.Trim().ToUpperInvariant(), " ");

    public static string? Limpio(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : Espacios().Replace(s.Trim(), " ");

    [GeneratedRegex(@"\s+")] private static partial Regex Espacios();
}

public static partial class Patentes
{
    /// <summary>
    /// "oaa751" → "OAA 751" · "AA 33 NG" → "AA 033 NG" · "aa033ng" → "AA 033 NG".
    /// Si no matchea ningún formato conocido, devuelve el texto en mayúsculas con espacios simples.
    /// </summary>
    public static string Normalizar(string? patente)
    {
        if (string.IsNullOrWhiteSpace(patente)) return "";
        var p = Espacios().Replace(patente.ToUpperInvariant(), "");
        var m = Mercosur().Match(p);
        if (m.Success) return $"{m.Groups[1].Value} {int.Parse(m.Groups[2].Value):000} {m.Groups[3].Value}";
        m = Vieja().Match(p);
        if (m.Success) return $"{m.Groups[1].Value} {m.Groups[2].Value}";
        return Texto.Limpio(patente)!.ToUpperInvariant();
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Espacios();
    [GeneratedRegex(@"^([A-Z]{2})(\d{1,3})([A-Z]{2})$")] private static partial Regex Mercosur();
    [GeneratedRegex(@"^([A-Z]{3})(\d{3})$")] private static partial Regex Vieja();
}
