using GyT.Fletes.Services;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.RegularExpressions;

namespace GyT.Fletes.Data;

public static class DbInitializer
{
    /// <summary>Versión de esquema que espera esta versión de la app (PRAGMA user_version).</summary>
    private const int VersionEsquema = 22;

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

        // v14: destinatarios de la carta de porte por lugar de entrega (antes era un único dato en Configuración).
        if (version < 14)
            Ejecutar(cn, tx, EsquemaDestinos);

        // v15: una versión de prueba tenía "Fabrica" por isotanque: sus datos pasan a DestinoIsotanque y la tabla se borra.
        if (version < 15)
        {
            Ejecutar(cn, tx, EsquemaDestinos);
            if (Escalar<long>(cn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Fabrica'", tx) > 0)
            {
                Ejecutar(cn, tx, """
                    INSERT INTO DestinoIsotanque (Senores, Nombre, Cuit, Domicilio, Localidad, CodigoPostal, Provincia, Telefono, CondicionIva, PorDefecto, Activo)
                    SELECT Senores, Nombre, Cuit, Domicilio, Localidad, CodigoPostal, Provincia, Telefono, CondicionIva, PorDefecto, Activo
                    FROM Fabrica WHERE NOT EXISTS (SELECT 1 FROM DestinoIsotanque)
                    """);
                if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'FabricaId'", tx) > 0)
                    Ejecutar(cn, tx, "UPDATE IsotanqueCiclo SET FabricaId = NULL");
                Ejecutar(cn, tx, "DROP TABLE Fabrica");
            }
        }

        // v16: el isotanque esperó vacío en una araña de YPF (la devolución con semi de G&T no suma estadía).
        if (version < 16 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'EsperoEnArana'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE IsotanqueCiclo ADD COLUMN EsperoEnArana INTEGER NULL");

        // v17: un viaje comercial de abastecimiento puede dividirse en dos tramos internos
        // (por ejemplo TECPLATA → G&T y G&T → EXOLOGISTICA) sin duplicar lo que se liquida a YPF.
        if (version < 17)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS ViajeTramo (
                    Id         INTEGER PRIMARY KEY,
                    ViajeId    INTEGER NOT NULL REFERENCES Viaje(Id) ON DELETE CASCADE,
                    Orden      INTEGER NOT NULL CHECK (Orden IN (1,2)),
                    OrigenId   INTEGER NOT NULL REFERENCES Lugar(Id),
                    DestinoId  INTEGER NOT NULL REFERENCES Lugar(Id),
                    Tractor    TEXT NULL,
                    SemiId     INTEGER NOT NULL REFERENCES Semi(Id),
                    ChoferId   INTEGER NULL REFERENCES Chofer(Id),
                    Chofer     TEXT NULL,
                    Km         INTEGER NULL CHECK (Km IS NULL OR Km > 0),
                    UNIQUE (ViajeId, Orden)
                )
                """);
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_ViajeTramo_Chofer ON ViajeTramo(ChoferId)");
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_ViajeTramo_Semi ON ViajeTramo(SemiId)");
        }

        // v18: la versión de prueba con "Fabrica" dejó la columna IsotanqueCiclo.FabricaId apuntando a una tabla que la v15 borró.
        // Con las claves foráneas activas, SQLite no deja insertar ni modificar esas filas ("no such table: main.Fabrica"):
        // se rehace la tabla sin esa columna.
        if (version < 18)
            SacarReferenciasAFabrica(cn, tx);

        // v19: semi con el que el isotanque salió vacío de YPF (define la estadía de la devolución). Reemplaza al tilde
        // "esperó vacío en araña de YPF" (la columna EsperoEnArana queda en la base, sin uso).
        if (version < 19 && Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'SemiSalidaId'", tx) == 0)
            Ejecutar(cn, tx, "ALTER TABLE IsotanqueCiclo ADD COLUMN SemiSalidaId INTEGER NULL REFERENCES Semi(Id)");

        // v20: devolución LLENO al lavadero (YPF rechazó el isotanque) y reingreso desde el lavadero (ciclo de origen).
        if (version < 20)
        {
            if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'DevolucionLleno'", tx) == 0)
                Ejecutar(cn, tx, "ALTER TABLE IsotanqueCiclo ADD COLUMN DevolucionLleno INTEGER NOT NULL DEFAULT 0");
            if (Escalar<long>(cn, "SELECT COUNT(*) FROM pragma_table_info('IsotanqueCiclo') WHERE name = 'CicloOrigenId'", tx) == 0)
                Ejecutar(cn, tx, "ALTER TABLE IsotanqueCiclo ADD COLUMN CicloOrigenId INTEGER NULL REFERENCES IsotanqueCiclo(Id)");
        }

        // v21: cartas de porte sueltas (viajes extraordinarios y cargas de puerto que hace G&T).
        if (version < 21)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS CartaSuelta (
                    Id            INTEGER PRIMARY KEY,
                    Numero        TEXT NOT NULL UNIQUE,
                    Tipo          TEXT NOT NULL,
                    Fecha         TEXT NOT NULL,
                    OrigenId      INTEGER NOT NULL REFERENCES Lugar(Id),
                    DestinoId     INTEGER NOT NULL REFERENCES Lugar(Id),
                    Isotanque     TEXT NOT NULL,
                    Producto      TEXT NULL,
                    Lleno         INTEGER NOT NULL DEFAULT 1,
                    Codigo        TEXT NULL,
                    Interno       TEXT NULL,
                    Motivo        TEXT NULL,
                    CargaPuertoId INTEGER NULL REFERENCES CargaPuerto(Id) ON DELETE SET NULL,
                    ViajeId       INTEGER NULL REFERENCES Viaje(Id) ON DELETE SET NULL,
                    Impresa       TEXT NULL,
                    Impresiones   INTEGER NOT NULL DEFAULT 0,
                    FechaAlta     TEXT NOT NULL
                )
                """);
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_CartaSuelta_Viaje ON CartaSuelta(ViajeId)");
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_CartaSuelta_Carga ON CartaSuelta(CargaPuertoId)");
        }

        // v22: reclamos de estadía sobre viajes ya liquidados (entran en la próxima liquidación).
        if (version < 22)
        {
            Ejecutar(cn, tx, """
                CREATE TABLE IF NOT EXISTS ReclamoEstadia (
                    Id            INTEGER PRIMARY KEY,
                    ViajeId       INTEGER NOT NULL REFERENCES Viaje(Id),
                    Dias          INTEGER NOT NULL CHECK (Dias > 0),
                    ValorDiaCent  INTEGER NOT NULL,
                    ImporteCent   INTEGER NOT NULL,
                    Concepto      TEXT NULL,
                    Motivo        TEXT NULL,
                    LiquidacionId INTEGER NULL REFERENCES Liquidacion(Id),
                    FechaAlta     TEXT NOT NULL
                )
                """);
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_ReclamoEstadia_Viaje ON ReclamoEstadia(ViajeId)");
            Ejecutar(cn, tx, "CREATE INDEX IF NOT EXISTS IX_ReclamoEstadia_Liquidacion ON ReclamoEstadia(LiquidacionId)");
        }

        Ejecutar(cn, tx, $"PRAGMA user_version = {VersionEsquema}");
        tx.Commit();
    }

    /// <summary>
    /// Rehace cada tabla que tenga una clave foránea a "Fabrica" (que ya no existe), sin esas columnas.
    /// Es el procedimiento de SQLite para sacar una columna con FK: tabla nueva, copiar datos, borrar la vieja,
    /// renombrar y volver a crear índices y triggers. Las claves foráneas están apagadas mientras dura la migración.
    /// </summary>
    private static void SacarReferenciasAFabrica(SqliteConnection cn, SqliteTransaction tx)
    {
        if (Escalar<long>(cn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Fabrica'", tx) > 0) return;

        var tablas = Lista(cn, tx, "SELECT name FROM sqlite_master WHERE type = 'table' AND sql LIKE '%REFERENCES%Fabrica%'");
        foreach (var tabla in tablas)
        {
            var columnasFk = Lista(cn, tx, $"SELECT \"from\" FROM pragma_foreign_key_list('{tabla}') WHERE \"table\" = 'Fabrica' COLLATE NOCASE");
            if (columnasFk.Count == 0) continue;

            var sql = Escalar<string>(cn, $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{tabla}'", tx);
            const string id = @"[""`\[]?";
            const string fin = @"[""`\]]?";
            foreach (var col in columnasFk)
            {
                var c = Regex.Escape(col);
                // FOREIGN KEY (FabricaId) REFERENCES Fabrica(Id) ... a nivel tabla
                sql = Regex.Replace(sql, $@",\s*FOREIGN\s+KEY\s*\(\s*{id}{c}{fin}\s*\)\s*REFERENCES\s+{id}Fabrica{fin}\s*(\([^)]*\))?[^,)]*", "", RegexOptions.IgnoreCase);
                // , FabricaId INTEGER NULL REFERENCES Fabrica(Id) ... como columna
                sql = Regex.Replace(sql, $@",\s*{id}{c}{fin}\s+[^,]*?REFERENCES\s+{id}Fabrica{fin}\s*(\([^)]*\))?[^,)]*", "", RegexOptions.IgnoreCase);
            }

            if (Regex.IsMatch(sql, @"\bFabrica\b", RegexOptions.IgnoreCase))
            {
                // No se pudo sacar la columna de la definición: como red de seguridad se crea una tabla Fabrica vacía,
                // así la FK vuelve a tener a dónde apuntar (las columnas FabricaId quedaron en NULL en la v15).
                Ejecutar(cn, tx, "CREATE TABLE IF NOT EXISTS Fabrica (Id INTEGER PRIMARY KEY)");
                return;
            }

            var nueva = $"{tabla}_v18";
            sql = Regex.Replace(sql, @"^\s*CREATE\s+TABLE\s+(""[^""]+""|\[[^\]]+\]|`[^`]+`|\S+?)(?=\s*\()", $"CREATE TABLE \"{nueva}\"", RegexOptions.IgnoreCase);
            var columnas = Lista(cn, tx, $"SELECT name FROM pragma_table_info('{tabla}')")
                .Where(n => !columnasFk.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Select(n => $"\"{n}\"").ToList();
            var extras = Lista(cn, tx, $"SELECT sql FROM sqlite_master WHERE type IN ('index','trigger') AND tbl_name = '{tabla}' AND sql IS NOT NULL")
                .Where(x => !columnasFk.Any(col => Regex.IsMatch(x, $@"\b{Regex.Escape(col)}\b", RegexOptions.IgnoreCase)))
                .ToList();

            Ejecutar(cn, tx, sql);
            Ejecutar(cn, tx, $"INSERT INTO \"{nueva}\" ({string.Join(", ", columnas)}) SELECT {string.Join(", ", columnas)} FROM \"{tabla}\"");
            Ejecutar(cn, tx, $"DROP TABLE \"{tabla}\"");
            Ejecutar(cn, tx, $"ALTER TABLE \"{nueva}\" RENAME TO \"{tabla}\"");
            foreach (var x in extras) Ejecutar(cn, tx, x);
        }
    }

    private static List<string> Lista(SqliteConnection cn, SqliteTransaction? tx, string sql)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var lista = new List<string>();
        while (r.Read()) if (!r.IsDBNull(0)) lista.Add(r.GetString(0));
        return lista;
    }

    private const string EsquemaDestinos = """
        CREATE TABLE IF NOT EXISTS DestinoIsotanque (
            Id            INTEGER PRIMARY KEY,
            Lugar         TEXT NULL UNIQUE COLLATE NOCASE,
            Senores       TEXT NOT NULL,
            Nombre        TEXT NULL,
            Cuit          TEXT NULL,
            Domicilio     TEXT NULL,
            Localidad     TEXT NULL,
            CodigoPostal  TEXT NULL,
            Provincia     TEXT NULL,
            Telefono      TEXT NULL,
            CondicionIva  TEXT NULL,
            PorDefecto    INTEGER NOT NULL DEFAULT 0 CHECK (PorDefecto IN (0,1)),
            Activo        INTEGER NOT NULL DEFAULT 1 CHECK (Activo IN (0,1))
        )
        """;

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
            EsperoEnArana              INTEGER NULL,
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

    /// <summary>
    /// El destinatario que estaba en Configuración (YPF S.A. y sus datos) pasa a ser el destino por defecto, una sola vez.
    /// Los lugares con datos propios (CARMOCAL VARELA, etc.) se cargan después en Maestros › Destinos.
    /// </summary>
    public static void DestinoDesdeConfiguracion(ConfigCartaPorte cfg)
    {
        using var cn = new SqliteConnection($"Data Source={AppPaths.DatabaseFile}");
        cn.Open();
        if (Escalar<long>(cn, "SELECT COUNT(*) FROM DestinoIsotanque") > 0) return;
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO DestinoIsotanque (Senores, Nombre, Cuit, Domicilio, Localidad, CodigoPostal, Provincia, Telefono, CondicionIva, PorDefecto, Activo)
            VALUES ($s, $n, $cuit, $d, $l, $cp, $p, $t, $iva, 1, 1)
            """;
        static object V(string? x) => string.IsNullOrWhiteSpace(x) ? DBNull.Value : x.Trim();
        cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(cfg.Senores) ? "YPF S.A." : cfg.Senores.Trim());
        cmd.Parameters.AddWithValue("$n", V(cfg.Nombre));
        cmd.Parameters.AddWithValue("$cuit", V(cfg.Cuit));
        cmd.Parameters.AddWithValue("$d", V(cfg.Domicilio));
        cmd.Parameters.AddWithValue("$l", V(cfg.Localidad));
        cmd.Parameters.AddWithValue("$cp", V(cfg.CodigoPostal));
        cmd.Parameters.AddWithValue("$p", V(cfg.Provincia));
        cmd.Parameters.AddWithValue("$t", V(cfg.Telefono));
        cmd.Parameters.AddWithValue("$iva", V(cfg.CondicionIva));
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
