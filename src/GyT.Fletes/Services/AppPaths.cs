using System.IO;

namespace GyT.Fletes.Services;

public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\GyTFletes: queda fuera de la carpeta de la app, así una actualización no toca los datos.</summary>
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GyTFletes");

    public static string DatabaseFile => Path.Combine(DataFolder, "TarifarioViajes.db");
    /// <summary>Fotos y PDF adjuntos (reporte de lavadero). Base aparte para que los backups diarios de la principal no crezcan.</summary>
    public static string AdjuntosFile => Path.Combine(DataFolder, "Adjuntos.db");
    public static string SettingsFile => Path.Combine(DataFolder, "configuracion.json");
    public static string SeedDatabaseFile => Path.Combine(AppContext.BaseDirectory, "Seed", "TarifarioViajes.db");
}
