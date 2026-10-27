using GyT.Fletes.Services;
using Microsoft.Data.Sqlite;
using System.IO;

namespace GyT.Fletes.Data;

public static class DbInitializer
{
    /// <summary>Versión de esquema que espera esta versión de la app (PRAGMA user_version).</summary>
    private const int VersionEsquema = 13;

    /// <summary>
    /// Primer arranque: copia la base inicial (tarifas, semis, usuario) a la carpeta de datos.
    /// Después aplica las migraciones pendientes, así una base vieja se actualiza sola sin perder datos.
    /// </summary>
    public static void EnsureDatabase()
    {
        Directory.CreateDirectory(AppPaths.DataFolder);
        if (!File.Exists(AppPaths.DatabaseFile))
        {
            if (!File.Exists(AppPaths.SeedDatabaseFile))
                throw new FileNotFoundException("No se encontró la base inicial (Seed\\TarifarioViajes.db).", AppPaths.SeedDatabaseFile);
            File.Copy(AppPaths.SeedDatabaseFile, AppPaths.DatabaseFile);
        }
        Migrar();
    }

    private static void Migrar()
    {
        using var cn = new SqliteConnection($"Data Source={AppPaths.DatabaseFile}");
        cn.Open();
        var version = Escalar<long>(cn, "PRAGMA user_version");
        if (version >= VersionEsquema) return;

        // Antes de tocar la estructura, una copia de la base tal como estaba (por si la actualización sale mal).
        CopiaPrevia(cn, version);

        // Algunas migraciones rehacen tablas (SQLite no deja sacar un CHECK): las claves foráneas se controlan al final.
        Ejecutar(cn, null, "PRAGMA foreign_keys = OFF");

        using var tx = cn.BeginTransaction();

        // v1: maestro de choferes (Propio / Subcontratado) y vínculo desde el viaje.
        if (version < 1)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS Chofer (
                    Id      INTEGER PRIMARY KEY,
                    Nombre  TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Tipo    TEXT NOT NULL DEFAULT 'Propio' CHECK (Tipo IN ('Propio','Subcontratado')),
                    Activo  INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
                )
                """);
            if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Viaje') WHERE name = 'ChoferId'", tx) == 0)
                Ejecutar(cn, tx, "ALTER TABLE Viaje ADD COLUMN ChoferId INTEGER NULL REFERENCES Chofer(Id)");
        }

        // v2: ciclo de vida de isotanques (aditivos, plantas de descarga, ciclos y vínculo con viajes).
        if (version < 2)
        {
            foreach (var sql in EsquemaV2) Ejecutar(cn, tx, sql);
            void Columna(string tabla, string col, string def)
            {
                if (Escalar<long>(cn, $"SELECT COUNT(*) FROM pragma_table_info('{tabla}') WHERE name = '{col}'", tx) == 0)
                    Ejecutar(cn, tx, $"ALTER TABLE {tabla} ADD COLUMN {col} {def}");
            }
            Columna("Lugar", "EsPlantaDescarga", "INTEGER NOT NULL DEFAULT 0 CHECK (EsPlantaDescarga IN (0,1))");
            Columna("Viaje", "CicloId", "INTEGER NULL REFERENCES IsotanqueCiclo(Id)");
            Columna("Viaje", "Rol", "TEXT NULL CHECK (Rol IN ('Retiro','Devolucion'))");
            Columna("Viaje", "EnCurso", "INTEGER NOT NULL DEFAULT 0 CHECK (EnCurso IN (0,1))");
            Ejecutar(cn, tx, "UPDATE Lugar SET EsPlantaDescarga = 1 WHERE Nombre IN ('CILE','DAPSA')");
        }

        // v3: puertos (viajes de abastecimiento a Exologística).
        if (version < 3)
        {
            if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Lugar') WHERE name = 'EsPuerto'", tx) == 0)
                Ejecutar(cn, tx, "ALTER TABLE Lugar ADD COLUMN EsPuerto INTEGER NOT NULL DEFAULT 0 CHECK (EsPuerto IN (0,1))");
            Ejecutar(cn, tx, "UPDATE Lugar SET EsPuerto = 1, TipoMovimientoComoOrigen = 'PUERTO' WHERE Nombre IN ('PUERTO BS AS','EXOLGAN','TECPLATA')");
        }

        // v4: domicilio de los lugares (carta de porte).
        if (version < 4 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Lugar') WHERE name = 'Domicilio'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE Lugar ADD COLUMN Domicilio TEXT NULL");

        // v5: registro de impresión de las cartas de porte.
        if (version < 5)
        {
            foreach (var (col, def) in new[] {
                ("ImpresaRetiro", "TEXT NULL"), ("ImpresionesRetiro", "INTEGER NOT NULL DEFAULT 0"),
                ("ImpresaDevolucion", "TEXT NULL"), ("ImpresionesDevolucion", "INTEGER NOT NULL DEFAULT 0") })
                if (Escalar<long>(cn, $"SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = '{col}'", tx) == 0)
                    Ejecutar(cn, tx, $"ALTER TABLE IsotanqueCiclo ADD COLUMN {col} {def}");
        }

        // v6: maestro de tractores (los viajes guardan la patente como texto).
        if (version < 6)
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS Tractor (
                    Id          INTEGER PRIMARY KEY,
                    Patente     TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Descripcion TEXT NULL,
                    Tipo        TEXT NOT NULL DEFAULT 'Propio' CHECK (Tipo IN ('Propio','Subcontratado')),
                    Activo      INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
                )
                """);

        // v7: datos del pedido semanal de YPF (código e interno).
        if (version < 7)
            foreach (var col in new[] { "CodigoYpf", "Interno" })
                if (Escalar<long>(cn, $"SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = '{col}'", tx) == 0)
                    Ejecutar(cn, tx, $"ALTER TABLE IsotanqueCiclo ADD COLUMN {col} TEXT NULL");

        // v8: cargas de puerto informadas por YPF (abastecimiento a Exologística).
        if (version < 8)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS CargaPuerto (
                    Id                 INTEGER PRIMARY KEY,
                    Contenedor         TEXT NOT NULL COLLATE NOCASE,
                    Producto           TEXT NULL,
                    InternoCile        TEXT NULL,
                    PedidoYpf          TEXT NULL,
                    RemitoDoxa         TEXT NULL,
                    Buque              TEXT NULL,
                    Terminal           TEXT NULL,
                    OrigenId           INTEGER NULL REFERENCES Lugar(Id),
                    Eta                TEXT NULL,
                    SalidaPuerto       TEXT NULL,
                    VencimientoForzoso TEXT NULL,
                    Kilos              REAL NULL,
                    Archivo            TEXT NULL,
                    ViajeId            INTEGER NULL,
                    FechaAlta          TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                )
                """);
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_CargaPuerto_Pendientes ON CargaPuerto(ViajeId)");
        }

        // v9: semis de terceros (subcontratados).
        if (version < 9 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Semi') WHERE name = 'EsSubcontratado'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE Semi ADD COLUMN EsSubcontratado INTEGER NOT NULL DEFAULT 0 CHECK (EsSubcontratado IN (0,1))");

        // v10: DNI de los choferes.
        if (version < 10 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Chofer') WHERE name = 'Dni'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE Chofer ADD COLUMN Dni TEXT NULL");

        // v11: número de reporte del lavadero (va en el reporte de devoluciones para YPF).
        if (version < 11 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'ReporteLavadero'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE IsotanqueCiclo ADD COLUMN ReporteLavadero TEXT NULL");

        // v12: transportistas (Carvet y otros). Choferes y tractores guardan "Propio" o el nombre del transportista;
        // hay que rehacer las tablas para sacar el CHECK (Tipo IN ('Propio','Subcontratado')).
        if (version < 12)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS Transportista (
                    Id        INTEGER PRIMARY KEY,
                    Nombre    TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Cuit      TEXT NULL,
                    Telefono  TEXT NULL,
                    Activo    INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
                )
                """);
            Ejecutar(cn, tx, "INSERT OR IGNORE INTO Transportista (Nombre) VALUES ('CARVET')");

            Ejecutar(cn, tx, """
                CREATE TABLE Chofer_v12 (
                    Id      INTEGER PRIMARY KEY,
                    Nombre  TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Tipo    TEXT NOT NULL DEFAULT 'Propio',
                    Activo  INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1)),
                    Dni     TEXT NULL
                )
                """);
            Ejecutar(cn, tx, "INSERT INTO Chofer_v12 (Id, Nombre, Tipo, Activo, Dni) SELECT Id, Nombre, CASE WHEN Tipo = 'Subcontratado' THEN 'SUBCONTRATADO' ELSE Tipo END, Activo, Dni FROM Chofer");
            Ejecutar(cn, tx, "DROP TABLE Chofer");
            Ejecutar(cn, tx, "ALTER TABLE Chofer_v12 RENAME TO Chofer");

            Ejecutar(cn, tx, """
                CREATE TABLE Tractor_v12 (
                    Id          INTEGER PRIMARY KEY,
                    Patente     TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Descripcion TEXT NULL,
                    Tipo        TEXT NOT NULL DEFAULT 'Propio',
                    Activo      INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
                )
                """);
            Ejecutar(cn, tx, "INSERT INTO Tractor_v12 (Id, Patente, Descripcion, Tipo, Activo) SELECT Id, Patente, Descripcion, CASE WHEN Tipo = 'Subcontratado' THEN 'SUBCONTRATADO' ELSE Tipo END, Activo FROM Tractor");
            Ejecutar(cn, tx, "DROP TABLE Tractor");
            Ejecutar(cn, tx, "ALTER TABLE Tractor_v12 RENAME TO Tractor");

            if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('Semi') WHERE name = 'Transportista'", tx) == 0)
                Ejecutar(cn, tx, "ALTER TABLE Semi ADD COLUMN Transportista TEXT NULL");
            Ejecutar(cn, tx, "UPDATE Semi SET Transportista = 'SUBCONTRATADO' WHERE EsSubcontratado = 1 AND Transportista IS NULL");

            // El Nº de lavadero que vino en los viajes de devolución (Excel) pasa al isotanque.
            Ejecutar(cn, tx, """
                UPDATE IsotanqueCiclo SET ReporteLavadero =
                    (SELECT UPPER(TRIM(v.ReporteLavadero)) FROM Viaje v WHERE v.Id = IsotanqueCiclo.ViajeDevolucionId AND TRIM(v.ReporteLavadero) <> '')
                WHERE ReporteLavadero IS NULL AND ViajeDevolucionId IS NOT NULL
                """);

            // Lo que estaba marcado como "Subcontratado" queda en un transportista genérico: se renombra o se reasigna desde Transportistas.
            Ejecutar(cn, tx, """
                INSERT OR IGNORE INTO Transportista (Nombre)
                SELECT 'SUBCONTRATADO' WHERE EXISTS (SELECT 1 FROM Chofer WHERE Tipo = 'SUBCONTRATADO')
                                          OR EXISTS (SELECT 1 FROM Tractor WHERE Tipo = 'SUBCONTRATADO')
                                          OR EXISTS (SELECT 1 FROM Semi WHERE Transportista = 'SUBCONTRATADO')
                """);
        }

        // v13: varios talonarios de cartas de porte (antes había uno solo en Configuración; se copia al arrancar la app).
        if (version < 13)
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS Talonario (
                    Id             INTEGER PRIMARY KEY,
                    Cai            TEXT NOT NULL,
                    Vencimiento    TEXT NULL,
                    Desde          INTEGER NOT NULL CHECK (Desde > 0),
                    Hasta          INTEGER NOT NULL,
                    Observaciones  TEXT NULL,
                    FechaAlta      TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    CHECK (Hasta >= Desde)
                )
                """);

        Ejecutar(cn, tx, $"PRAGMA user_version = {VersionEsquema}");
        tx.Commit();
    }

    internal static readonly string[] EsquemaV2 =
    [
        """
        CREATE TABLE IF NOT EXISTS Aditivo (
            Id                    INTEGER PRIMARY KEY,
            Nombre                TEXT NOT NULL UNIQUE COLLATE NOCASE,
            CargaPeligrosa        INTEGER NOT NULL DEFAULT 0 CHECK (CargaPeligrosa IN (0,1)),
            RequiereCalentamiento INTEGER NOT NULL DEFAULT 0 CHECK (RequiereCalentamiento IN (0,1)),
            Activo                INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
        )
        """,
        """
        CREATE TABLE IF NOT EXISTS IsotanqueCiclo (
            Id                         INTEGER PRIMARY KEY,
            Isotanque                  TEXT NOT NULL COLLATE NOCASE,
            AditivoId                  INTEGER NOT NULL REFERENCES Aditivo(Id),
            Estado                     TEXT NOT NULL,
            FechaPedido                TEXT NOT NULL,
            FechaEstimadaIngreso       TEXT NULL,
            CartaPorteRetiro           TEXT NULL,
            FechaRetiro                TEXT NULL,
            LugarRetiroId              INTEGER NULL REFERENCES Lugar(Id),
            PlantaId                   INTEGER NULL REFERENCES Lugar(Id),
            ViajeRetiroId              INTEGER NULL,
            FechaLlegadaPlaya          TEXT NULL,
            FechaIngresoPlanta         TEXT NULL,
            FechaSalidaVacio           TEXT NULL,
            HoraSalidaVacio            TEXT NULL,
            FechaSolicitudDevolucion   TEXT NULL,
            LugarDevolucionId          INTEGER NULL REFERENCES Lugar(Id),
            FechaDevolucionProgramada  TEXT NULL,
            CartaPorteDevolucion       TEXT NULL,
            ViajeDevolucionId          INTEGER NULL,
            FechaDevuelto              TEXT NULL,
            Observaciones              TEXT NULL,
            FechaAlta                  TEXT NOT NULL DEFAULT (datetime('now','localtime'))
        )
        """,
        "CREATE INDEX IF NOT EXISTS IX_IsotanqueCiclo_Estado ON IsotanqueCiclo(Estado)",
        "CREATE INDEX IF NOT EXISTS IX_IsotanqueCiclo_Isotanque ON IsotanqueCiclo(Isotanque)",
    ];

    /// <summary>
    /// Copia consistente de la base antes de migrar, en %LOCALAPPDATA%\GyTFletes\antes-de-actualizar (se guardan las 5 últimas).
    /// Si la base recién se copió de la inicial (sin datos), no hace falta.
    /// </summary>
    private static void CopiaPrevia(SqliteConnection cn, long version)
    {
        try
        {
            if (Escalar<long>(cn, "SELECT (SELECT COUNT(*) FROM Viaje) + (SELECT COUNT(*) FROM Liquidacion)") == 0) return;
            var carpeta = Path.Combine(AppPaths.DataFolder, "antes-de-actualizar");
            Directory.CreateDirectory(carpeta);
            var destino = Path.Combine(carpeta, $"TarifarioViajes_v{version}_a_v{VersionEsquema}_{DateTime.Now:yyyy-MM-dd_HHmmss}.db");
            using (var copia = new SqliteConnection($"Data Source={destino}"))
            {
                copia.Open();
                cn.BackupDatabase(copia);
            }
            foreach (var viejo in Directory.GetFiles(carpeta, "*.db").OrderByDescending(File.GetCreationTime).Skip(5))
                File.Delete(viejo);
        }
        catch
        {
            // La copia es una red de seguridad: si falla (disco lleno, permisos) la actualización sigue igual.
        }
    }

    /// <summary>
    /// El talonario que estaba en Configuración (versiones anteriores) pasa a la lista de talonarios, una sola vez.
    /// </summary>
    public static void TalonarioDesdeConfiguracion(ConfigCartaPorte cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.Cai) || cfg.NumeroDesde <= 0 || cfg.NumeroHasta < cfg.NumeroDesde) return;
        using var cn = new SqliteConnection($"Data Source={AppPaths.DatabaseFile}");
        cn.Open();
        if (Escalar<long>(cn, "SELECT COUNT(*) FROM Talonario") > 0) return;
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "INSERT INTO Talonario (Cai, Vencimiento, Desde, Hasta, Observaciones) VALUES ($c, $v, $d, $h, 'Copiado de la configuración anterior')";
        cmd.Parameters.AddWithValue("$c", cfg.Cai.Trim());
        cmd.Parameters.AddWithValue("$v", cfg.CaiVencimiento is { } v ? v.ToString("yyyy-MM-dd") : DBNull.Value);
        cmd.Parameters.AddWithValue("$d", cfg.NumeroDesde);
        cmd.Parameters.AddWithValue("$h", cfg.NumeroHasta);
        cmd.ExecuteNonQuery();
    }

    private static void Ejecutar(SqliteConnection cn, SqliteTransaction? tx, string sql)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static T Escalar<T>(SqliteConnection cn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
    }
}
