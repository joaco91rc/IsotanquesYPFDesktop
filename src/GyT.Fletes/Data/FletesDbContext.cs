using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Data;

/// <summary>
/// Mapea el esquema SQLite existente (TarifarioViajes.db). No usa migraciones:
/// la base inicial viene armada en Seed\ y se copia en el primer arranque.
/// Importes en centavos (long) para evitar las limitaciones de decimal en SQLite.
/// </summary>
public class FletesDbContext(DbContextOptions<FletesDbContext> options) : DbContext(options)
{
    public DbSet<Lugar> Lugares => Set<Lugar>();
    public DbSet<Semi> Semis => Set<Semi>();
    public DbSet<Chofer> Choferes => Set<Chofer>();
    public DbSet<Tractor> Tractores => Set<Tractor>();
    public DbSet<Transportista> Transportistas => Set<Transportista>();
    public DbSet<Talonario> Talonarios => Set<Talonario>();
    public DbSet<CargaPuerto> CargasPuerto => Set<CargaPuerto>();
    public DbSet<CartaSuelta> CartasSueltas => Set<CartaSuelta>();
    public DbSet<ReclamoEstadia> ReclamosEstadia => Set<ReclamoEstadia>();
    public DbSet<Aditivo> Aditivos => Set<Aditivo>();
    public DbSet<DestinoIsotanque> DestinosIsotanque => Set<DestinoIsotanque>();
    public DbSet<IsotanqueCiclo> Ciclos => Set<IsotanqueCiclo>();
    public DbSet<TarifaLista> TarifaListas => Set<TarifaLista>();
    public DbSet<Importacion> Importaciones => Set<Importacion>();
    public DbSet<TarifaVigencia> TarifaVigencias => Set<TarifaVigencia>();
    public DbSet<TarifaRuta> TarifaRutas => Set<TarifaRuta>();
    public DbSet<TarifaConcepto> TarifaConceptos => Set<TarifaConcepto>();
    public DbSet<Liquidacion> Liquidaciones => Set<Liquidacion>();
    public DbSet<Viaje> Viajes => Set<Viaje>();
    public DbSet<ViajeTramo> ViajeTramos => Set<ViajeTramo>();
    public DbSet<Usuario> Usuarios => Set<Usuario>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<Lugar>().ToTable("Lugar");
        mb.Entity<Semi>(e =>
        {
            e.ToTable("Semi");
            e.Ignore(x => x.Tipo);
        });
        mb.Entity<Chofer>().ToTable("Chofer");
        mb.Entity<Tractor>().ToTable("Tractor");
        mb.Entity<Transportista>().ToTable("Transportista");
        mb.Entity<Talonario>(e =>
        {
            e.ToTable("Talonario");
            e.Ignore(x => x.Cantidad);
        });
        mb.Entity<CargaPuerto>(e =>
        {
            e.ToTable("CargaPuerto");
            e.HasOne(x => x.Origen).WithMany().HasForeignKey(x => x.OrigenId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.Identificador);
        });
        mb.Entity<CartaSuelta>(e =>
        {
            e.ToTable("CartaSuelta");
            e.HasIndex(x => x.Numero).IsUnique();
            e.HasOne(x => x.Origen).WithMany().HasForeignKey(x => x.OrigenId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Destino).WithMany().HasForeignKey(x => x.DestinoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CargaPuerto>().WithMany().HasForeignKey(x => x.CargaPuertoId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Viaje>().WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.SetNull);
        });
        mb.Entity<ReclamoEstadia>(e =>
        {
            e.ToTable("ReclamoEstadia");
            e.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Liquidacion).WithMany().HasForeignKey(x => x.LiquidacionId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.Descripcion);
        });
        mb.Entity<Aditivo>().ToTable("Aditivo");
        mb.Entity<DestinoIsotanque>().ToTable("DestinoIsotanque");
        mb.Entity<IsotanqueCiclo>(e =>
        {
            e.ToTable("IsotanqueCiclo");
            e.HasOne(x => x.Aditivo).WithMany().HasForeignKey(x => x.AditivoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Planta).WithMany().HasForeignKey(x => x.PlantaId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.LugarDevolucion).WithMany().HasForeignKey(x => x.LugarDevolucionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SemiSalida).WithMany().HasForeignKey(x => x.SemiSalidaId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<IsotanqueCiclo>().WithMany().HasForeignKey(x => x.CicloOrigenId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.FechaEstadoActual);
        });
        mb.Entity<TarifaLista>().ToTable("TarifaLista");
        mb.Entity<Importacion>().ToTable("Importacion");
        mb.Entity<TarifaVigencia>().ToTable("TarifaVigencia");
        mb.Entity<TarifaConcepto>().ToTable("TarifaConcepto");
        mb.Entity<Liquidacion>().ToTable("Liquidacion");
        mb.Entity<Usuario>().ToTable("Usuario");

        mb.Entity<TarifaRuta>(e =>
        {
            e.ToTable("TarifaRuta");
            e.HasKey(x => new { x.VigenciaId, x.ListaId, x.OrigenId, x.DestinoId });
            e.HasOne(x => x.Lista).WithMany().HasForeignKey(x => x.ListaId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Origen).WithMany().HasForeignKey(x => x.OrigenId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Destino).WithMany().HasForeignKey(x => x.DestinoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<TarifaVigencia>().WithMany().HasForeignKey(x => x.VigenciaId).OnDelete(DeleteBehavior.Restrict);
        });

        mb.Entity<Viaje>(e =>
        {
            e.ToTable("Viaje");
            e.Property(x => x.TotalCent)
             .HasComputedColumnSql("FleteCent + FleteKmCent + EstadiaCent + Estadia14Cent", stored: true);
            e.HasOne(x => x.Semi).WithMany().HasForeignKey(x => x.SemiId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Chofer>().WithMany().HasForeignKey(x => x.ChoferId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Origen).WithMany().HasForeignKey(x => x.OrigenId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Destino).WithMany().HasForeignKey(x => x.DestinoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vigencia).WithMany().HasForeignKey(x => x.VigenciaId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Liquidacion).WithMany().HasForeignKey(x => x.LiquidacionId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.TotalCalculadoCent);
            e.Ignore(x => x.Pendiente);
            e.Ignore(x => x.Dividido);
            e.Ignore(x => x.Ruta);
            e.Ignore(x => x.Descripcion);
            e.Ignore(x => x.EsAbastecimiento);
            e.Ignore(x => x.Categoria);
        });

        mb.Entity<ViajeTramo>(e =>
        {
            e.ToTable("ViajeTramo");
            e.HasIndex(x => new { x.ViajeId, x.Orden }).IsUnique();
            e.HasOne(x => x.Viaje).WithMany(x => x.Tramos).HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Origen).WithMany().HasForeignKey(x => x.OrigenId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Destino).WithMany().HasForeignKey(x => x.DestinoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Semi).WithMany().HasForeignKey(x => x.SemiId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Chofer>().WithMany().HasForeignKey(x => x.ChoferId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.Ruta);
        });
    }
}
