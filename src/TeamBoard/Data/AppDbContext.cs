using Microsoft.EntityFrameworkCore;

namespace TeamBoard.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Board> Boards => Set<Board>();
    public DbSet<BoardMember> BoardMembers => Set<BoardMember>();
    public DbSet<BoardColumn> Columns => Set<BoardColumn>();
    public DbSet<Card> Cards => Set<Card>();
    public DbSet<Activity> Activities => Set<Activity>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.Property(x => x.Nick).IsRequired().HasMaxLength(24).UseCollation("NOCASE");
            e.Property(x => x.Color).IsRequired().HasMaxLength(9);
            e.HasIndex(x => x.Nick).IsUnique();
        });

        b.Entity<Board>(e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(60);
            e.Property(x => x.InviteCode).IsRequired().HasMaxLength(6);
            e.HasIndex(x => x.InviteCode).IsUnique();
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<BoardMember>(e =>
        {
            e.HasKey(x => new { x.BoardId, x.UserId });
            e.HasOne(x => x.Board).WithMany(x => x.Members).HasForeignKey(x => x.BoardId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            // ДОБАВЛЕНИЕ к утверждённой схеме: PK начинается с BoardId, поэтому
            // запрос «мои доски» (WHERE UserId = ?) без этого индекса идёт полным сканом.
            e.Property(x => x.Role).HasMaxLength(32);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<BoardColumn>(e =>
        {
            e.ToTable("Columns");
            e.Property(x => x.Name).IsRequired().HasMaxLength(60);
            e.HasOne(x => x.Board).WithMany(x => x.Columns).HasForeignKey(x => x.BoardId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Card>(e =>
        {
            e.Property(x => x.Title).IsRequired().HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.Label).HasMaxLength(32);
            e.ToTable(t => t.HasCheckConstraint("CK_Cards_Priority", "Priority BETWEEN 0 AND 3"));
            e.HasOne(x => x.Column).WithMany(c => c.Cards).HasForeignKey(x => x.ColumnId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Assignee).WithMany().HasForeignKey(x => x.AssigneeId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.BoardId, x.ColumnId, x.Position });
        });

        b.Entity<Activity>(e =>
        {
            e.Property(x => x.ActorNick).IsRequired().HasMaxLength(24);
            e.Property(x => x.Message).IsRequired().HasMaxLength(500);
            e.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.BoardId, x.CreatedAt });
        });
    }
}
