using BAQU.Entities;
using Microsoft.EntityFrameworkCore;

namespace BAQU.Data;

public class QualityCheckDBContext(DbContextOptions<QualityCheckDBContext> options) : DbContext(options)
{
    public DbSet<QualityCheckDetails> QualityCheckDetails => Set<QualityCheckDetails>();
    public DbSet<ServiceLogs> ServiceLog => Set<ServiceLogs>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<QualityCheck>().UseTptMappingStrategy().ToTable("Check").HasKey(x => x.CheckId);
        modelBuilder.Entity<QualityCheckDetails>().ToTable("BankAccount");
        modelBuilder.Entity<QualityCheck>().HasOne(x => x.QualityCheckDetails).WithOne()
            .HasForeignKey<QualityCheckDetails>(x => x.CheckId);
        modelBuilder.Entity<ServiceLogs>().ToTable("WorkerServiceLog").HasKey(x => x.Id);
    }
}
