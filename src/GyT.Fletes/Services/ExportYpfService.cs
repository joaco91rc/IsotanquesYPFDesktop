using ClosedXML.Excel;
using GyT.Fletes.Data;

namespace GyT.Fletes.Services;

/// <summary>Arma el Excel que se manda a YPF: hoja Detalle (viaje por viaje) y hoja Resumen (como la tabla dinámica).</summary>
public class ExportYpfService
{
    private const string FmtPesos = "\"$\" #,##0.00";
    private static readonly XLColor Rojo = XLColor.FromHtml("#C8102E");
    private static readonly XLColor Gris = XLColor.FromHtml("#F2F2F3");

    public void Exportar(DatosLiquidacion d, string ruta)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;

        var titulo = d.Liquidacion is { } l
            ? $"Liquidación Nº {l.Numero} · {l.FechaGeneracion:dd/MM/yyyy}"
            : $"Vista previa (sin confirmar) · {DateTime.Today:dd/MM/yyyy}";
        if (!string.IsNullOrWhiteSpace(d.OC ?? d.Liquidacion?.OC)) titulo += $" · O/C {d.OC ?? d.Liquidacion?.OC}";

        Resumen(wb.Worksheets.Add("Resumen"), d, titulo);
        Detalle(wb.Worksheets.Add("Detalle"), d, titulo);
        wb.SaveAs(ruta);
    }

    /// <summary>Reporte para YPF: isotanques devueltos en el período con su Nº de reporte de lavadero.</summary>
    public void ExportarDevoluciones(IReadOnlyList<IsotanqueCiclo> ciclos, DateOnly desde, DateOnly hasta, string ruta, ISet<int>? conFoto = null)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add("Devoluciones");

        ws.Cell(1, 1).Value = $"G&T Logística S.A. — Isotanques devueltos del {desde:dd/MM/yyyy} al {hasta:dd/MM/yyyy}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);

        string[] enc = ["Isotanque", "Producto", "Código YPF", "Interno", "Planta", "Salió vacío", "Fecha devolución",
            "Lugar de devolución", "Carta de porte", "Nº reporte lavadero", "Foto"];
        Encabezado(ws, 3, enc);

        var r = 4;
        foreach (var c in ciclos)
        {
            ws.Cell(r, 1).Value = c.Isotanque;
            ws.Cell(r, 2).Value = c.Aditivo?.Nombre ?? "";
            ws.Cell(r, 3).Value = c.CodigoYpf ?? "";
            ws.Cell(r, 4).Value = c.Interno ?? "";
            ws.Cell(r, 5).Value = c.Planta?.Nombre ?? "";
            Fecha(ws.Cell(r, 6), c.FechaSalidaVacio);
            Fecha(ws.Cell(r, 7), c.FechaDevuelto);
            ws.Cell(r, 8).Value = c.LugarDevolucion?.Nombre ?? "";
            ws.Cell(r, 9).Value = c.CartaPorteDevolucion ?? "";
            ws.Cell(r, 10).Value = c.ReporteLavadero ?? "";
            if (c.ReporteLavadero is null) ws.Cell(r, 10).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FFF4CC"));
            if (conFoto is not null) ws.Cell(r, 11).Value = conFoto.Contains(c.Id) ? "Sí" : "No";
            if (r % 2 == 1) ws.Range(r, 1, r, 9).Style.Fill.SetBackgroundColor(Gris);
            r++;
        }
        ws.Cell(r + 1, 1).Value = $"Total: {ciclos.Count} isotanques";
        ws.Cell(r + 1, 1).Style.Font.SetBold();

        ws.Columns(1, enc.Length).AdjustToContents();
        ws.SheetView.FreezeRows(3);
        if (ciclos.Count > 0) ws.Range(3, 1, r - 1, enc.Length).SetAutoFilter();
        wb.SaveAs(ruta);
    }

    /// <summary>
    /// Excel para un transportista (Carvet, etc.) con sus viajes de una liquidación, para que controle lo que se le va a
    /// pagar. Precio y estadía van vacíos: los completa administración con el precio especial del transportista.
    /// </summary>
    public void ExportarTransportista(string transportista, Liquidacion liq, IReadOnlyList<Viaje> viajes, string ruta)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add("Viajes");

        ws.Cell(1, 1).Value = $"G&T Logística S.A. — Viajes de {transportista} · liquidación Nº {liq.Numero} del {liq.FechaGeneracion:dd/MM/yyyy}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);
        ws.Cell(2, 1).Value = "Para controlar los viajes. Los importes los completa G&T.";
        ws.Cell(2, 1).Style.Font.SetItalic();

        string[] enc = ["Fecha pedido", "Fecha viaje", "Carta de porte", "Tractor", "Semi", "Chofer", "Origen", "Destino",
            "Isotanque / contenedor", "Producto", "CILE Nº", "Días estadía", "Precio", "Estadía", "Total"];
        Encabezado(ws, 4, enc);

        var r = 5;
        foreach (var v in viajes.OrderBy(v => v.FechaSalidaYPF).ThenBy(v => v.CartaPorte))
        {
            Fecha(ws.Cell(r, 1), v.FechaPedido);
            Fecha(ws.Cell(r, 2), v.FechaSalidaYPF);
            ws.Cell(r, 3).Value = v.CartaPorte;
            ws.Cell(r, 4).Value = v.Tractor ?? "";
            ws.Cell(r, 5).Value = v.Semi?.Patente ?? "";
            ws.Cell(r, 6).Value = v.Chofer ?? "";
            ws.Cell(r, 7).Value = v.Origen?.Nombre ?? "";
            ws.Cell(r, 8).Value = v.Destino?.Nombre ?? "";
            ws.Cell(r, 9).Value = v.Isotanque ?? "";
            ws.Cell(r, 10).Value = v.Denominacion ?? "";
            ws.Cell(r, 11).Value = v.CileNro ?? "";
            ws.Cell(r, 12).Value = (double)v.DiasEstadia;
            // Precio (13) y estadía (14) quedan vacíos a propósito; el total se arma solo cuando se completan.
            ws.Cell(r, 15).FormulaA1 = $"IF(COUNT(M{r}:N{r})=0,\"\",SUM(M{r}:N{r}))";
            ws.Range(r, 13, r, 14).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FFF8DC"));
            if (r % 2 == 0) ws.Range(r, 1, r, 12).Style.Fill.SetBackgroundColor(Gris);
            r++;
        }
        var ultima = r - 1;
        ws.Cell(r, 1).Value = "Totales";
        ws.Cell(r, 3).Value = $"{viajes.Count} viajes";
        if (ultima >= 5)
        {
            ws.Cell(r, 12).FormulaA1 = $"SUM(L5:L{ultima})";
            for (var c = 13; c <= 15; c++) ws.Cell(r, c).FormulaA1 = $"SUM({Col(c)}5:{Col(c)}{ultima})";
            ws.Range(4, 1, ultima, enc.Length).SetAutoFilter();
        }
        ws.Range(r, 1, r, enc.Length).Style.Font.SetBold().Fill.SetBackgroundColor(Gris);
        ws.Range(5, 13, r, 15).Style.NumberFormat.Format = FmtPesos;
        ws.Columns(1, enc.Length).AdjustToContents();
        ws.Column(13).Width = ws.Column(14).Width = ws.Column(15).Width = 16;
        ws.SheetView.FreezeRows(4);
        wb.SaveAs(ruta);
    }

    private static void Fecha(IXLCell c, DateOnly? f)
    {
        if (f is not { } d) return;
        c.Value = d.ToDateTime(TimeOnly.MinValue);
        c.Style.DateFormat.Format = "dd/MM/yyyy";
    }

    private static void Resumen(IXLWorksheet ws, DatosLiquidacion d, string titulo)
    {
        ws.Cell(1, 1).Value = "G&T Logística S.A. — " + titulo;
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);

        string[] enc = ["Descripción", "Cantidad", "Importe Fletes", "Estadías", "Estadía 14 Hs", "Fletes x KM", "Total"];
        Encabezado(ws, 3, enc);

        // Una sección por solapa (Viajes YPF / Abastecimiento Exologística), cada una con su subtotal.
        var r = 4;
        var subtotales = new List<int>();
        foreach (var cat in Categorias.Todas)
        {
            var filas = d.Resumen.Where(f => f.Categoria == cat).ToList();
            if (filas.Count == 0) continue;
            ws.Cell(r, 1).Value = cat;
            ws.Range(r, 1, r, 7).Style.Font.SetBold().Font.SetFontColor(Rojo);
            var desde = ++r;
            foreach (var f in filas)
            {
                ws.Cell(r, 1).Value = f.Descripcion;
                ws.Cell(r, 2).Value = (double)f.Cantidad;
                Pesos(ws.Cell(r, 3), f.FletesCent);
                Pesos(ws.Cell(r, 4), f.EstadiasCent);
                Pesos(ws.Cell(r, 5), f.Estadia14Cent);
                Pesos(ws.Cell(r, 6), f.FletesKmCent);
                ws.Cell(r, 7).FormulaA1 = $"SUM(C{r}:F{r})";
                r++;
            }
            ws.Cell(r, 1).Value = $"Subtotal {cat}";
            ws.Cell(r, 2).FormulaA1 = $"SUM(B{desde}:B{r - 1})";
            for (var c = 3; c <= 7; c++) ws.Cell(r, c).FormulaA1 = $"SUM({Col(c)}{desde}:{Col(c)}{r - 1})";
            ws.Range(r, 1, r, 7).Style.Font.SetBold().Fill.SetBackgroundColor(Gris);
            subtotales.Add(r);
            r += 2;
        }

        // Estadías reclamadas sobre viajes ya liquidados: una línea por reclamo, con el isotanque y la ruta.
        if (d.Reclamos.Count > 0)
        {
            ws.Cell(r, 1).Value = "Estadías reclamadas";
            ws.Range(r, 1, r, 7).Style.Font.SetBold().Font.SetFontColor(Rojo);
            var desde = ++r;
            foreach (var rc in d.Reclamos)
            {
                ws.Cell(r, 1).Value = $"{rc.Descripcion} · {rc.Dias} {(rc.Dias == 1 ? "día" : "días")} · carta {rc.Viaje?.CartaPorte}";
                ws.Cell(r, 2).Value = 1d;
                Pesos(ws.Cell(r, 4), rc.ImporteCent);
                ws.Cell(r, 7).FormulaA1 = $"SUM(C{r}:F{r})";
                r++;
            }
            ws.Cell(r, 1).Value = "Subtotal estadías reclamadas";
            ws.Cell(r, 2).FormulaA1 = $"SUM(B{desde}:B{r - 1})";
            for (var c = 3; c <= 7; c++) ws.Cell(r, c).FormulaA1 = $"SUM({Col(c)}{desde}:{Col(c)}{r - 1})";
            ws.Range(r, 1, r, 7).Style.Font.SetBold().Fill.SetBackgroundColor(Gris);
            subtotales.Add(r);
            r += 2;
        }

        ws.Cell(r, 1).Value = d.Reclamos.Count > 0 ? "Total viajes y estadías reclamadas" : "Total viajes";
        if (subtotales.Count > 0)
        {
            ws.Cell(r, 2).FormulaA1 = string.Join("+", subtotales.Select(x => $"B{x}"));
            for (var c = 3; c <= 7; c++) ws.Cell(r, c).FormulaA1 = string.Join("+", subtotales.Select(x => $"{Col(c)}{x}"));
        }
        ws.Range(r, 1, r, 7).Style.Font.SetBold().Fill.SetBackgroundColor(Gris);
        var filaViajes = r;

        r += 2;
        ws.Cell(r, 6).Value = "Interno";
        Pesos(ws.Cell(r, 7), d.InternoAplicadoCent);
        var filaInterno = r++;
        ws.Cell(r, 6).Value = "Subtotal";
        ws.Cell(r, 7).FormulaA1 = $"G{filaViajes}+G{filaInterno}";
        var filaSub = r++;
        ws.Cell(r, 6).Value = $"IVA {d.PorcentajeIva:0.##} %";
        ws.Cell(r, 7).FormulaA1 = $"ROUND(G{filaSub}*{d.PorcentajeIva.ToString(System.Globalization.CultureInfo.InvariantCulture)}/100,2)";
        var filaIva = r++;
        ws.Cell(r, 6).Value = "Total";
        ws.Cell(r, 7).FormulaA1 = $"G{filaSub}+G{filaIva}";
        ws.Range(r, 6, r, 7).Style.Font.SetBold().Font.SetFontSize(12);
        ws.Range(4, 3, r, 7).Style.NumberFormat.Format = FmtPesos;

        ws.Columns().AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 46);
        ws.SheetView.FreezeRows(3);
    }

    private static void Detalle(IXLWorksheet ws, DatosLiquidacion d, string titulo)
    {
        ws.Cell(1, 1).Value = "Detalle de viajes — " + titulo;
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);

        string[] enc = ["Fecha pedido", "Fecha carga / devolución", "Hora", "Carta de porte", "Tractor", "Semi", "Tipo", "Movimiento", "Origen", "Destino",
            "Km", "Días estadía", "Flete", "Flete x km", "Estadía", "Estadía 14 hs", "Total", "Vigencia", "Isotanque", "CILE Nº", "Solapa"];
        Encabezado(ws, 3, enc);

        var r = 4;
        foreach (var v in d.Viajes.OrderBy(v => Array.IndexOf(Categorias.Todas, v.Categoria)).ThenBy(v => v.FechaSalidaYPF))
        {
            ws.Cell(r, 1).Value = v.FechaPedido.ToDateTime(TimeOnly.MinValue);
            ws.Cell(r, 2).Value = v.FechaSalidaYPF.ToDateTime(TimeOnly.MinValue);
            if (v.HoraSalida is { } h) ws.Cell(r, 3).Value = h.ToTimeSpan();
            ws.Cell(r, 4).Value = v.CartaPorte;
            ws.Cell(r, 5).Value = v.Tractor ?? "";   // el chofer es control interno: no va a YPF
            ws.Cell(r, 6).Value = v.Semi?.Patente ?? "";
            ws.Cell(r, 7).Value = v.EsNormal == true ? "Normal" : "Eventual";
            ws.Cell(r, 8).Value = v.TipoMovimiento ?? "";
            ws.Cell(r, 9).Value = v.Origen?.Nombre ?? "";
            ws.Cell(r, 10).Value = v.Destino?.Nombre ?? "";
            if (v.FleteKmCent > 0 && v.Km is { } km) ws.Cell(r, 11).Value = (double)km;
            ws.Cell(r, 12).Value = (double)v.DiasEstadia;
            Pesos(ws.Cell(r, 13), v.FleteCent);
            Pesos(ws.Cell(r, 14), v.FleteKmCent);
            Pesos(ws.Cell(r, 15), v.EstadiaCent);
            Pesos(ws.Cell(r, 16), v.Estadia14Cent);
            ws.Cell(r, 17).FormulaA1 = $"SUM(M{r}:P{r})";
            ws.Cell(r, 18).Value = v.Vigencia?.Nombre ?? "";
            ws.Cell(r, 19).Value = v.Isotanque ?? "";
            ws.Cell(r, 20).Value = v.CileNro ?? "";
            ws.Cell(r, 21).Value = v.Categoria;
            r++;
        }
        foreach (var rc in d.Reclamos)
        {
            var v = rc.Viaje;
            if (v is not null)
            {
                ws.Cell(r, 1).Value = v.FechaPedido.ToDateTime(TimeOnly.MinValue);
                ws.Cell(r, 2).Value = v.FechaSalidaYPF.ToDateTime(TimeOnly.MinValue);
                ws.Cell(r, 4).Value = v.CartaPorte;
                ws.Cell(r, 5).Value = v.Tractor ?? "";
                ws.Cell(r, 9).Value = v.Origen?.Nombre ?? "";
                ws.Cell(r, 10).Value = v.Destino?.Nombre ?? "";
                ws.Cell(r, 19).Value = v.Isotanque ?? "";
                ws.Cell(r, 20).Value = v.CileNro ?? "";
            }
            ws.Cell(r, 8).Value = "Estadía reclamada";
            ws.Cell(r, 12).Value = (double)rc.Dias;
            Pesos(ws.Cell(r, 15), rc.ImporteCent);
            ws.Cell(r, 17).FormulaA1 = $"SUM(M{r}:P{r})";
            ws.Cell(r, 18).Value = rc.Viaje?.Liquidacion is { } lq ? $"Liquidado en Nº {lq.Numero}" : "";
            ws.Cell(r, 21).Value = "Estadías reclamadas";
            r++;
        }
        var ultima = r - 1;
        ws.Cell(r, 1).Value = "Totales";
        ws.Cell(r, 4).Value = $"{d.Viajes.Count} viajes" + (d.Reclamos.Count > 0 ? $" + {d.Reclamos.Count} reclamos" : "");
        for (var c = 13; c <= 17; c++) ws.Cell(r, c).FormulaA1 = $"SUM({Col(c)}4:{Col(c)}{ultima})";
        ws.Range(r, 1, r, 21).Style.Font.SetBold().Fill.SetBackgroundColor(Gris);

        ws.Range(4, 1, r, 2).Style.NumberFormat.Format = "dd/mm/yyyy";
        ws.Range(4, 3, r, 3).Style.NumberFormat.Format = "hh:mm";
        ws.Range(4, 13, r, 17).Style.NumberFormat.Format = FmtPesos;
        if (ultima >= 4) ws.Range(3, 1, ultima, 21).SetAutoFilter();
        ws.Columns().AdjustToContents();
        ws.SheetView.FreezeRows(3);
    }

    private static void Encabezado(IXLWorksheet ws, int fila, string[] titulos)
    {
        for (var i = 0; i < titulos.Length; i++) ws.Cell(fila, i + 1).Value = titulos[i];
        ws.Range(fila, 1, fila, titulos.Length).Style
            .Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(Rojo)
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        ws.Row(fila).Height = 22;
    }

    private static void Pesos(IXLCell c, long cent) => c.Value = (double)Dinero.ADecimal(cent);

    private static string Col(int n) => XLHelper.GetColumnLetterFromNumber(n);
}
