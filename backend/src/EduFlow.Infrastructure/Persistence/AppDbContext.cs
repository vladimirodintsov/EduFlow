using EduFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Tutor> Tutors => Set<Tutor>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<ScheduleTemplate> ScheduleTemplates => Set<ScheduleTemplate>();
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<InviteLink> InviteLinks => Set<InviteLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Tutor>(e =>
        {
            e.HasKey(t => t.Id);
            e.Property(t => t.DefaultCancelCutoffHours).HasDefaultValue(24);
        });

        modelBuilder.Entity<Student>(e =>
        {
            e.HasKey(s => s.Id);
            e.HasIndex(s => s.TelegramChatId);
            e.HasOne(s => s.Tutor).WithMany().HasForeignKey(s => s.TutorId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.LessonPrice).HasPrecision(10, 2);
        });

        modelBuilder.Entity<ScheduleTemplate>(e =>
        {
            e.HasKey(t => t.Id);
            e.HasOne(t => t.Tutor).WithMany().HasForeignKey(t => t.TutorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Lesson>(e =>
        {
            e.HasKey(l => l.Id);
            e.HasIndex(l => new { l.TutorId, l.Date });
            e.HasOne(l => l.Student).WithMany().HasForeignKey(l => l.StudentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(l => l.Tutor).WithMany().HasForeignKey(l => l.TutorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InviteLink>(e =>
        {
            e.HasKey(i => i.Id);
            e.HasIndex(i => i.Code);
            e.HasOne(i => i.Student).WithMany().HasForeignKey(i => i.StudentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
