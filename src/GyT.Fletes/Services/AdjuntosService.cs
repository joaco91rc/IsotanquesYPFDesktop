using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GyT.Fletes.Data;
using Microsoft.Data.Sqlite;

namespace GyT.Fletes.Services;

public record AdjuntoInfo(int Id, int CicloId, string Nombre, string ContentType, long Bytes, DateTime Fecha)
{
    public bool EsImagen => ContentType.StartsWith("image/");
}

public static class TiposAdjunto
{
    public const string Lavadero = "LAVADERO";
}

/// <summary>
/// Fotos (y PDF) adjuntos a un isotanque, por ahora el reporte del lavadero de la devolución.
/// Se guardan dentro de una base SQLite aparte (Adjuntos.db, al lado de la principal): las fotos ocupan mucho
/// y la principal se copia en cada backup. Las fotos se achican a 1600 px en JPEG (~200 KB) y quedan legibles.
/// </summary>
public class AdjuntosService
{
    private const int LadoMaximo = 1600;
    private const int CalidadJpeg = 78;
    private const long MaximoPdf = 10 * 1024 * 1024;
    public static readonly string[] Extensiones = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp", ".pdf"];

    private static SqliteConnection Abrir()
    {
        Directory.CreateDirectory(AppPaths.DataFolder);
        var cn = new SqliteConnection($"Data Source={AppPaths.AdjuntosFile}");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Adjunto (
                Id           INTEGER PRIMARY KEY,
                CicloId      INTEGER NOT NULL,
                Tipo         TEXT NOT NULL DEFAULT 'LAVADERO',
                Nombre       TEXT NOT NULL,
                ContentType  TEXT NOT NULL,
                Contenido    BLOB NOT NULL,
                Bytes        INTEGER NOT NULL,
                FechaAlta    TEXT NOT NULL DEFAULT (datetime('now','localtime'))
            );
            CREATE INDEX IF NOT EXISTS IX_Adjunto_Ciclo ON Adjunto(CicloId, Tipo);
            """;
        cmd.ExecuteNonQuery();
        return cn;
    }

    public Task<List<AdjuntoInfo>> ListarAsync(int cicloId, string tipo = TiposAdjunto.Lavadero) => Task.Run(() =>
    {
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT Id, CicloId, Nombre, ContentType, Bytes, FechaAlta FROM Adjunto WHERE CicloId = $c AND Tipo = $t ORDER BY Id";
        cmd.Parameters.AddWithValue("$c", cicloId);
        cmd.Parameters.AddWithValue("$t", tipo);
        return Leer(cmd);
    });

    /// <summary>Cantidad de adjuntos por isotanque (para mostrar el ícono de foto en las grillas).</summary>
    public Task<Dictionary<int, int>> ContarAsync(IEnumerable<int> cicloIds, string tipo = TiposAdjunto.Lavadero) => Task.Run(() =>
    {
        var ids = cicloIds.Distinct().ToList();
        var res = new Dictionary<int, int>();
        if (ids.Count == 0 || !File.Exists(AppPaths.AdjuntosFile)) return res;
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT CicloId, COUNT(*) FROM Adjunto WHERE Tipo = $t AND CicloId IN ({string.Join(",", ids)}) GROUP BY CicloId";
        cmd.Parameters.AddWithValue("$t", tipo);
        using var r = cmd.ExecuteReader();
        while (r.Read()) res[r.GetInt32(0)] = r.GetInt32(1);
        return res;
    });

    public Task<(byte[] Datos, string ContentType, string Nombre)> LeerAsync(int id) => Task.Run(() =>
    {
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT Contenido, ContentType, Nombre FROM Adjunto WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("El adjunto ya no existe.");
        return ((byte[])r[0], r.GetString(1), r.GetString(2));
    });

    /// <summary>Adjunta archivos elegidos en el disco (fotos o PDF). Devuelve cuántos se guardaron.</summary>
    public async Task<int> AgregarArchivosAsync(int cicloId, IEnumerable<string> rutas, string tipo = TiposAdjunto.Lavadero)
    {
        var n = 0;
        foreach (var ruta in rutas)
        {
            var ext = Path.GetExtension(ruta).ToLowerInvariant();
            var bytes = await File.ReadAllBytesAsync(ruta);
            if (ext == ".pdf")
            {
                if (bytes.Length > MaximoPdf) throw new InvalidOperationException($"{Path.GetFileName(ruta)} pesa más de 10 MB.");
                Guardar(cicloId, tipo, Path.GetFileName(ruta), "application/pdf", bytes);
            }
            else
                Guardar(cicloId, tipo, Path.ChangeExtension(Path.GetFileName(ruta), ".jpg"), "image/jpeg", AJpeg(bytes, Path.GetFileName(ruta)));
            n++;
        }
        return n;
    }

    /// <summary>Adjunta una imagen pegada del portapapeles (ej. copiada de WhatsApp Web).</summary>
    public Task AgregarImagenAsync(int cicloId, byte[] imagen, string tipo = TiposAdjunto.Lavadero)
    {
        Guardar(cicloId, tipo, $"pegada_{DateTime.Now:yyyyMMdd_HHmmss}.jpg", "image/jpeg", AJpeg(imagen, "la imagen pegada"));
        return Task.CompletedTask;
    }

    public Task EliminarAsync(int id) => Task.Run(() =>
    {
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "DELETE FROM Adjunto WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    });

    /// <summary>Se llama al borrar un isotanque para no dejar fotos huérfanas.</summary>
    public Task EliminarDeCicloAsync(int cicloId) => Task.Run(() =>
    {
        if (!File.Exists(AppPaths.AdjuntosFile)) return;
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "DELETE FROM Adjunto WHERE CicloId = $c";
        cmd.Parameters.AddWithValue("$c", cicloId);
        cmd.ExecuteNonQuery();
    });

    /// <summary>Lo deja en la carpeta temporal para abrirlo con el visor de Windows (zoom, imprimir).</summary>
    public async Task<string> ArchivoTemporalAsync(int id)
    {
        var (datos, _, nombre) = await LeerAsync(id);
        var carpeta = Path.Combine(Path.GetTempPath(), "GyTFletes");
        Directory.CreateDirectory(carpeta);
        var ruta = Path.Combine(carpeta, $"{id}_{nombre}");
        await File.WriteAllBytesAsync(ruta, datos);
        return ruta;
    }

    /// <summary>
    /// Un .zip con las fotos de los isotanques (2026-10-15_ABCU1234567_L-5521.jpg) y, si viene, otro archivo
    /// adentro (el Excel del reporte), así a YPF se le manda un solo adjunto.
    /// </summary>
    public Task<int> ExportarZipAsync(IEnumerable<IsotanqueCiclo> ciclos, string ruta, string? archivoExtra = null) => Task.Run(() =>
    {
        var lista = ciclos.ToList();
        var porId = lista.ToDictionary(c => c.Id);
        if (File.Exists(ruta)) File.Delete(ruta);
        var n = 0;
        using var zip = ZipFile.Open(ruta, ZipArchiveMode.Create);
        if (archivoExtra is not null && File.Exists(archivoExtra))
            zip.CreateEntryFromFile(archivoExtra, Path.GetFileName(archivoExtra), CompressionLevel.Optimal);
        if (lista.Count == 0 || !File.Exists(AppPaths.AdjuntosFile)) return 0;
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT CicloId, Nombre, ContentType, Contenido FROM Adjunto WHERE Tipo = '{TiposAdjunto.Lavadero}' AND CicloId IN ({string.Join(",", porId.Keys)}) ORDER BY CicloId, Id";
        using var r = cmd.ExecuteReader();
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
        {
            var c = porId[r.GetInt32(0)];
            var ext = r.GetString(2) == "application/pdf" ? ".pdf" : ".jpg";
            var baseNombre = Seguro($"{c.FechaDevuelto:yyyy-MM-dd}_{c.Isotanque}_{c.ReporteLavadero ?? "sin-numero"}");
            var nombre = baseNombre + ext;
            for (var i = 2; !usados.Add(nombre); i++) nombre = $"{baseNombre}_{i}{ext}";
            var entrada = zip.CreateEntry(nombre, CompressionLevel.NoCompression);   // JPEG y PDF ya vienen comprimidos
            using var s = entrada.Open();
            var datos = (byte[])r[3];
            s.Write(datos, 0, datos.Length);
            n++;
        }
        return n;
    });

    private static void Guardar(int cicloId, string tipo, string nombre, string contentType, byte[] datos)
    {
        using var cn = Abrir();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "INSERT INTO Adjunto (CicloId, Tipo, Nombre, ContentType, Contenido, Bytes) VALUES ($c, $t, $n, $ct, $d, $b)";
        cmd.Parameters.AddWithValue("$c", cicloId);
        cmd.Parameters.AddWithValue("$t", tipo);
        cmd.Parameters.AddWithValue("$n", nombre);
        cmd.Parameters.AddWithValue("$ct", contentType);
        cmd.Parameters.AddWithValue("$d", datos);
        cmd.Parameters.AddWithValue("$b", (long)datos.Length);
        cmd.ExecuteNonQuery();
    }

    private static List<AdjuntoInfo> Leer(SqliteCommand cmd)
    {
        var lista = new List<AdjuntoInfo>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            lista.Add(new AdjuntoInfo(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetInt64(4),
                DateTime.TryParse(r.GetString(5), out var f) ? f : DateTime.MinValue));
        return lista;
    }

    /// <summary>
    /// Achica la foto a 1600 px de lado y la pasa a JPEG. Respeta la orientación de la cámara del celular
    /// (si no, las fotos verticales quedan acostadas).
    /// </summary>
    private static byte[] AJpeg(byte[] original, string nombre)
    {
        try
        {
            using var ms = new MemoryStream(original);
            var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            BitmapSource img = frame;

            var escala = Math.Min(1.0, (double)LadoMaximo / Math.Max(frame.PixelWidth, frame.PixelHeight));
            if (escala < 1) img = new TransformedBitmap(img, new ScaleTransform(escala, escala));

            var grados = Rotacion(frame.Metadata as BitmapMetadata);
            if (grados != 0) img = new TransformedBitmap(img, new RotateTransform(grados));

            if (img.Format != PixelFormats.Bgr24 && img.Format != PixelFormats.Bgr32)
                img = new FormatConvertedBitmap(img, PixelFormats.Bgr24, null, 0);

            var enc = new JpegBitmapEncoder { QualityLevel = CalidadJpeg };
            enc.Frames.Add(BitmapFrame.Create(img));
            using var salida = new MemoryStream();
            enc.Save(salida);
            return salida.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException($"No pude leer {nombre} como imagen. Probá guardarla como JPG o PNG.", ex);
        }
    }

    private static int Rotacion(BitmapMetadata? meta)
    {
        try
        {
            return meta?.GetQuery("System.Photo.Orientation") is ushort o
                ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 }
                : 0;
        }
        catch { return 0; }   // formatos sin metadatos (PNG, BMP)
    }

    private static string Seguro(string nombre) =>
        string.Concat(nombre.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == ' ' ? '-' : ch));
}
