using Microsoft.Data.Sqlite;
using System.IO;

namespace GyT.Fletes.Services;

/// <summary>
/// Copia la base con la API de backup de SQLite (copia consistente aunque la app esté abierta).
/// Corre al cerrar la app, al generar o anular una liquidación y a mano desde Configuración.
/// </summary>
public class BackupService(AppSettings settings)
{
    public DateTime? UltimoBackup { get; private set; } = BuscarUltimo(settings.CarpetaBackup);
    public string? UltimoError { get; private set; }
    public event Action? Cambio;

    public bool Ejecutar(string motivo)
    {
        try
        {
            Directory.CreateDirectory(settings.CarpetaBackup);
            var destino = Path.Combine(settings.CarpetaBackup, $"TarifarioViajes_{DateTime.Now:yyyy-MM-dd_HHmmss}_{motivo}.db");

            using (var origen = new SqliteConnection($"Data Source={AppPaths.DatabaseFile};Mode=ReadOnly"))
            using (var copia = new SqliteConnection($"Data Source={destino}"))
            {
                origen.Open();
                copia.Open();
                origen.BackupDatabase(copia);
            }
            CopiarAdjuntos();
            SqliteConnection.ClearAllPools();

            foreach (var viejo in Directory.GetFiles(settings.CarpetaBackup, "TarifarioViajes_*.db")
                         .OrderByDescending(File.GetCreationTime).Skip(Math.Max(settings.BackupsAConservar, 1)))
                File.Delete(viejo);

            UltimoBackup = DateTime.Now;
            UltimoError = null;
            Cambio?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            UltimoError = ex.Message;
            Cambio?.Invoke();
            return false;
        }
    }

    /// <summary>
    /// Las fotos van en una sola copia (Adjuntos_GyT.db) que se pisa: casi nunca cambian y así los
    /// 30 backups de la base principal no se multiplican por el peso de las fotos.
    /// </summary>
    private void CopiarAdjuntos()
    {
        if (!File.Exists(AppPaths.AdjuntosFile)) return;
        var destino = Path.Combine(settings.CarpetaBackup, "Adjuntos_GyT.db");
        if (File.Exists(destino) && File.GetLastWriteTime(destino) >= File.GetLastWriteTime(AppPaths.AdjuntosFile)) return;
        var temporal = destino + ".tmp";
        using (var origen = new SqliteConnection($"Data Source={AppPaths.AdjuntosFile};Mode=ReadOnly"))
        using (var copia = new SqliteConnection($"Data Source={temporal}"))
        {
            origen.Open();
            copia.Open();
            origen.BackupDatabase(copia);
        }
        SqliteConnection.ClearAllPools();
        File.Move(temporal, destino, overwrite: true);
    }

    private static DateTime? BuscarUltimo(string carpeta)
    {
        if (!Directory.Exists(carpeta)) return null;
        var f = Directory.GetFiles(carpeta, "TarifarioViajes_*.db").OrderByDescending(File.GetCreationTime).FirstOrDefault();
        return f is null ? null : File.GetCreationTime(f);
    }
}
