using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using GyT.Fletes.Data;

namespace GyT.Fletes.Services;

/// <summary>
/// Template de carga de viajes, sin fórmulas. Trae listas desplegables con tractores, semis y lugares dados de alta,
/// así no se escriben patentes o destinos a mano.
/// </summary>
public class PlantillaService(IDbContextFactory<FletesDbContext> dbf)
{
    public static readonly string[] Columnas =
    [
        "FECHA PEDIDO", "FECHA SALIDA YPF", "HORA SALIDA", "CARTA DE PORTE", "TRACTOR", "SEMI", "CHOFER",
        "ORIGEN", "DESTINO", "KM", "ISOTANQUE", "DENOMINACION", "CILE Nº", "REPORTE LAVADERO", "OBSERVACIONES"
    ];

    private const int Filas = 1500;

    public async Task GenerarAsync(string ruta)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var semis = await db.Semis.Where(s => s.Activo).OrderBy(s => s.Patente).Select(s => s.Patente).ToListAsync();
        var lugares = await db.Lugares.Where(l => l.Activo).OrderBy(l => l.Nombre).Select(l => l.Nombre).ToListAsync();
        var choferes = await db.Choferes.Where(c => c.Activo).OrderBy(c => c.Nombre).Select(c => c.Nombre).ToListAsync();
        var tractores = await db.Tractores.Where(t => t.Activo).OrderBy(t => t.Patente).Select(t => t.Patente).ToListAsync();

        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial";
        wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add("Viajes");
        var listas = wb.Worksheets.Add("Listas");

        for (var i = 0; i < Columnas.Length; i++) ws.Cell(1, i + 1).Value = Columnas[i];
        ws.Range(1, 1, 1, Columnas.Length).Style
            .Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#C8102E"));
        ws.Row(1).Height = 24;
        ws.SheetView.FreezeRows(1);

        ws.Cell(1, 2).CreateComment().AddText("Fecha en que sale de YPF. Define qué tarifa se aplica.");
        ws.Cell(1, 3).CreateComment().AddText("Formato 24 hs, por ejemplo 14:30. Si es 14:01 o más y el movimiento es CILE, suma estadía de 14 hs.");
        ws.Cell(1, 10).CreateComment().AddText("Solo si la ruta no está en el tarifario: se cobra por tramo de km.");

        for (var i = 0; i < semis.Count; i++) listas.Cell(i + 1, 1).Value = semis[i];
        for (var i = 0; i < lugares.Count; i++) listas.Cell(i + 1, 2).Value = lugares[i];
        for (var i = 0; i < choferes.Count; i++) listas.Cell(i + 1, 3).Value = choferes[i];
        for (var i = 0; i < tractores.Count; i++) listas.Cell(i + 1, 4).Value = tractores[i];

        if (tractores.Count > 0)
            ws.Range(2, 5, Filas, 5).CreateDataValidation().List(listas.Range(1, 4, tractores.Count, 4), true);
        if (semis.Count > 0)
            ws.Range(2, 6, Filas, 6).CreateDataValidation().List(listas.Range(1, 1, semis.Count, 1), true);
        if (choferes.Count > 0)
            ws.Range(2, 7, Filas, 7).CreateDataValidation().List(listas.Range(1, 3, choferes.Count, 3), true);
        if (lugares.Count > 0)
        {
            ws.Range(2, 8, Filas, 8).CreateDataValidation().List(listas.Range(1, 2, lugares.Count, 2), true);
            ws.Range(2, 9, Filas, 9).CreateDataValidation().List(listas.Range(1, 2, lugares.Count, 2), true);
        }

        ws.Range(2, 1, Filas, 2).Style.NumberFormat.Format = "dd/mm/yyyy";
        ws.Range(2, 3, Filas, 3).Style.NumberFormat.Format = "hh:mm";
        ws.Range(2, 4, Filas, 4).Style.NumberFormat.Format = "@";
        ws.Columns(1, Columnas.Length).Width = 16;
        ws.Column(7).Width = 24;
        ws.Columns(8, 9).Width = 22;
        ws.Column(15).Width = 34;
        listas.Hide();

        wb.SaveAs(ruta);
    }
}
