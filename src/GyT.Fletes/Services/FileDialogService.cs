using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace GyT.Fletes.Services;

public interface IFileDialogService
{
    string? AbrirExcel(string titulo);
    string? GuardarExcel(string titulo, string nombreSugerido);
    /// <summary>Fotos o PDF (se pueden elegir varios).</summary>
    string[] AbrirAdjuntos(string titulo);
    string? GuardarZip(string titulo, string nombreSugerido);
    /// <summary>Imagen copiada (PNG) o archivos copiados en el Explorador. Null si no hay nada que sirva.</summary>
    (byte[]? Imagen, string[] Archivos) LeerPortapapeles();
    void AbrirArchivo(string ruta);
    void AbrirCarpeta(string ruta);
}

/// <summary>Usa los diálogos nativos de Windows (más cómodos que un input file dentro del WebView).</summary>
public class WpfFileDialogService : IFileDialogService
{
    private const string FiltroExcel = "Libros de Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm";

    public string? AbrirExcel(string titulo) => Application.Current.Dispatcher.Invoke(() =>
    {
        var dlg = new OpenFileDialog { Title = titulo, Filter = FiltroExcel, CheckFileExists = true };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileName : null;
    });

    public string? GuardarExcel(string titulo, string nombreSugerido) => Application.Current.Dispatcher.Invoke(() =>
    {
        var dlg = new SaveFileDialog
        {
            Title = titulo, Filter = "Libro de Excel (*.xlsx)|*.xlsx", FileName = nombreSugerido,
            DefaultExt = ".xlsx", AddExtension = true, OverwritePrompt = true
        };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileName : null;
    });

    public string[] AbrirAdjuntos(string titulo) => Application.Current.Dispatcher.Invoke(() =>
    {
        var dlg = new OpenFileDialog
        {
            Title = titulo, Multiselect = true, CheckFileExists = true,
            Filter = "Fotos o PDF|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.webp;*.pdf|Todos los archivos|*.*"
        };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileNames : [];
    });

    public string? GuardarZip(string titulo, string nombreSugerido) => Application.Current.Dispatcher.Invoke(() =>
    {
        var dlg = new SaveFileDialog
        {
            Title = titulo, Filter = "Carpeta comprimida (*.zip)|*.zip", FileName = nombreSugerido,
            DefaultExt = ".zip", AddExtension = true, OverwritePrompt = true
        };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileName : null;
    });

    public (byte[]? Imagen, string[] Archivos) LeerPortapapeles() => Application.Current.Dispatcher.Invoke(() =>
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
                return ((byte[]?)null, Clipboard.GetFileDropList().Cast<string>().ToArray());
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                using var ms = new MemoryStream();
                enc.Save(ms);
                return (ms.ToArray(), Array.Empty<string>());
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Otro programa tiene tomado el portapapeles: se trata como vacío.
        }
        return ((byte[]?)null, Array.Empty<string>());
    });

    public void AbrirArchivo(string ruta) => Process.Start(new ProcessStartInfo(ruta) { UseShellExecute = true });

    public void AbrirCarpeta(string ruta)
    {
        Directory.CreateDirectory(ruta);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ruta}\"") { UseShellExecute = true });
    }
}
