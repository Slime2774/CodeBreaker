using Microsoft.EntityFrameworkCore;

namespace CodeBreaker.Server.Data;

public sealed class CodeBreakerDbContext(DbContextOptions<CodeBreakerDbContext> options)
    : DbContext(options)
{
    public DbSet<PlayerEntity> Players => Set<PlayerEntity>();
    public DbSet<MatchEntity> Matches => Set<MatchEntity>();
    public DbSet<MatchParticipantEntity> MatchParticipants => Set<MatchParticipantEntity>();
    public DbSet<SubmissionEntity> Submissions => Set<SubmissionEntity>();
    public DbSet<PlayerStatsEntity> PlayerStats => Set<PlayerStatsEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PlayerEntity>(e =>
        {
            e.HasKey(p => p.Id);
            e.HasIndex(p => p.Nickname).IsUnique();
            e.Property(p => p.Nickname).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<MatchEntity>(e =>
        {
            e.HasKey(m => m.Id);
            e.HasIndex(m => m.RoomId);
        });

        modelBuilder.Entity<MatchParticipantEntity>(e =>
        {
            e.HasKey(mp => mp.Id);
            e.HasOne(mp => mp.Match).WithMany(m => m.Participants).HasForeignKey(mp => mp.MatchId);
            e.HasOne(mp => mp.Player).WithMany(p => p.Participations).HasForeignKey(mp => mp.PlayerId);
        });

        modelBuilder.Entity<SubmissionEntity>(e =>
        {
            e.HasKey(s => s.Id);
            e.HasOne(s => s.Player).WithMany(p => p.Submissions).HasForeignKey(s => s.PlayerId);
            e.HasOne(s => s.Match).WithMany(m => m.Submissions).HasForeignKey(s => s.MatchId);
        });

        modelBuilder.Entity<PlayerStatsEntity>(e =>
        {
            e.HasKey(ps => ps.PlayerId);
            e.HasOne(ps => ps.Player).WithOne(p => p.Stats).HasForeignKey<PlayerStatsEntity>(ps => ps.PlayerId);
        });
    }
}