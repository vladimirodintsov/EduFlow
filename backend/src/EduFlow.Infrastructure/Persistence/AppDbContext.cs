using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
    protected AppDbContext(DbContextOptions options) : base(options) { }

    public TenantContext? TenantContext { get; internal set; }
    private Guid? TenantId => TenantContext?.TenantId;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateTenantChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateTenantChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected virtual void ValidateTenantChanges()
    {
        foreach (var entry in ChangeTracker.Entries().Where(e =>
            e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var ownership = entry.Entity switch
            {
                ITenantRecord => entry.Property(nameof(ITenantRecord.TenantId)),
                Tenant => entry.Property(nameof(Tenant.Id)),
                _ => null
            };
            if (ownership is not null && (TenantId is null || !Equals(ownership.CurrentValue, TenantId) ||
                (entry.State != EntityState.Added && !Equals(ownership.OriginalValue, TenantId))))
                throw new InvalidOperationException("Tenant write is outside the current workspace.");
        }
    }

    public DbSet<Tutor> Tutors => Set<Tutor>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<ScheduleTemplate> ScheduleTemplates => Set<ScheduleTemplate>();
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<InviteLink> InviteLinks => Set<InviteLink>();

    public DbSet<User> Users => Set<User>();
    public DbSet<TelegramLogin> TelegramLogins => Set<TelegramLogin>();
    public DbSet<CredentialChallenge> CredentialChallenges => Set<CredentialChallenge>();
    public DbSet<AccountChallenge> AccountChallenges => Set<AccountChallenge>();
    public DbSet<AccountSession> AccountSessions => Set<AccountSession>();
    public DbSet<AccountAudit> AccountAudits => Set<AccountAudit>();
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantMember> TenantMembers => Set<TenantMember>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        void Scoped<T>() where T : class, ITenantRecord
        {
            var e = model.Entity<T>();
            e.HasQueryFilter(x => x.TenantId == TenantId);
            e.Property(x => x.TenantId).IsConcurrencyToken();
            e.HasAlternateKey(x => new { x.TenantId, x.Id });
            e.HasOne<Tenant>(typeof(T) == typeof(TenantMember) ? nameof(TenantMember.Tenant) : null)
                .WithMany().HasForeignKey(x => x.TenantId);
        }

        Scoped<TenantMember>();
        Scoped<Tutor>();
        Scoped<Student>();
        Scoped<ScheduleTemplate>();
        Scoped<Lesson>();
        Scoped<InviteLink>();

        model.Entity<User>(e =>
        {
            e.Property(u => u.Email).HasMaxLength(254);
            e.Property(u => u.NormalizedEmail).HasMaxLength(254);
            e.HasIndex(u => u.NormalizedEmail).IsUnique();
            e.Property(u => u.State).HasConversion<string>().HasDefaultValue(AccountState.Pending);
            e.Property(u => u.SecurityStamp).IsConcurrencyToken();
        });

        model.Entity<TelegramLogin>(e =>
        {
            e.Property(l => l.Issuer).HasMaxLength(255).UseCollation("C");
            e.Property(l => l.Subject).HasMaxLength(255).UseCollation("C");
            e.HasIndex(l => new { l.Issuer, l.Subject }).IsUnique();
            e.HasIndex(l => l.UserId).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(l => l.UserId);
        });

        model.Entity<CredentialChallenge>(e =>
        {
            e.Property(c => c.Purpose).HasConversion<string>();
            e.Property(c => c.Target).HasMaxLength(255);
            e.HasIndex(c => c.TokenHash).IsUnique();
            e.HasIndex(c => c.ExpiresAt);
            e.HasOne<User>().WithMany().HasForeignKey(c => c.UserId);
            e.HasOne<AccountSession>().WithMany().HasForeignKey(c => c.SessionId);
        });

        model.Entity<AccountChallenge>(e =>
        {
            e.Property(c => c.Purpose).HasConversion<string>();
            e.HasIndex(c => c.TokenHash).IsUnique();
            e.HasIndex(c => c.ExpiresAt);
            e.HasOne<User>().WithMany().HasForeignKey(c => c.UserId);
        });

        model.Entity<AccountSession>(e =>
        {
            e.HasOne<TenantMember>().WithMany()
                .HasForeignKey(s => new { s.ActiveTenantId, s.ActiveMemberId, s.UserId })
                .HasPrincipalKey(m => new { m.TenantId, m.Id, m.UserId });
            e.ToTable(t => t.HasCheckConstraint("CK_Session_Workspace",
                """("ActiveTenantId" IS NULL) = ("ActiveMemberId" IS NULL) AND "WorkspaceVersion" >= 0"""));
            e.HasIndex(s => s.TokenHash).IsUnique();
            e.HasIndex(s => new { s.UserId, s.ExpiresAt });
            e.HasIndex(s => s.ExpiresAt);
            e.Property(s => s.Device).HasMaxLength(256);
            e.HasOne<User>().WithMany().HasForeignKey(s => s.UserId);
        });

        model.Entity<AccountAudit>(e =>
        {
            e.HasIndex(a => new { a.UserId, a.OccurredAt });
            e.HasIndex(a => a.OccurredAt, "IX_PendingCredentialNotice").HasFilter("\"PendingNoticeEmail\" IS NOT NULL");
            e.Property(a => a.PendingNoticeEmail).HasMaxLength(254);
            e.HasOne<User>().WithMany().HasForeignKey(a => a.UserId);
        });

        model.Entity<Tenant>(e =>
        {
            e.HasQueryFilter(t => t.Id == TenantId);
            e.Property(t => t.State).HasConversion<string>();
            e.HasIndex(t => t.State);
            e.HasIndex(t => t.ProvisionedForUserId).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(t => t.ProvisionedForUserId);
            e.Property(t => t.CurrencyCode).HasDefaultValue("RUB");
            e.Property(t => t.Zone).HasDefaultValue("Etc/UTC");
            e.Property(t => t.CutoffHours).HasDefaultValue(24).ValueGeneratedNever();
            e.Property(t => t.RequestTTL).HasDefaultValue(TimeSpan.FromHours(2)).ValueGeneratedNever();
            e.Property(t => t.LateFeeMode).HasDefaultValue(0);
            e.Property(t => t.NoShowPct).HasDefaultValue(0);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Tenant_State", "\"State\" IN ('Draft','Active','Closed')");
                t.HasCheckConstraint("CK_Tenant_Name", "btrim(\"Name\") <> ''");
                t.HasCheckConstraint("CK_Tenant_Currency", "\"CurrencyCode\" = 'RUB'");
                t.HasCheckConstraint("CK_Tenant_Cutoff", "\"CutoffHours\" >= 0");
                t.HasCheckConstraint("CK_Tenant_Fee", "\"LateFeeMode\" IN (0,100)");
                t.HasCheckConstraint("CK_Tenant_NoShow", "\"NoShowPct\" BETWEEN 0 AND 100");
                t.HasCheckConstraint("CK_Tenant_TTL", "\"RequestTTL\" BETWEEN interval '15 minutes' AND interval '24 hours'");
            });
        });

        model.Entity<TenantMember>(e =>
        {
            e.Property(m => m.Role).HasConversion<string>();
            e.Property(m => m.State).HasConversion<string>();
            e.HasIndex(m => new { m.TenantId, m.UserId }).IsUnique();
            e.HasIndex(m => m.TenantId, "UX_ActiveOwner").IsUnique()
                .HasFilter("\"State\" = 'Active' AND \"Role\" = 'Owner'");
            e.HasIndex(m => m.TenantId, "UX_ActiveMember").IsUnique()
                .HasFilter("\"State\" = 'Active'");
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Member_State", "\"State\" IN ('Active','Revoked')");
                t.HasCheckConstraint("CK_Member_Role", "\"Role\" IN ('Owner','Teacher')");
            });
        });

        model.Entity<Tutor>().HasOne(t => t.Member).WithOne()
            .HasForeignKey<Tutor>(t => new { t.TenantId, t.Id })
            .HasPrincipalKey<TenantMember>(m => new { m.TenantId, m.Id });

        model.Entity<Student>(e =>
        {
            e.HasIndex(s => new { s.TenantId, s.TelegramChatId }).IsUnique()
                .HasFilter("\"TelegramVerifiedAt\" IS NOT NULL AND \"ArchivedAt\" IS NULL");
            e.HasIndex(s => new { s.TenantId, s.ArchivedAt, s.Name });
            e.HasOne(s => s.Tutor).WithMany().HasForeignKey(s => new { s.TenantId, s.TutorId })
                .HasPrincipalKey(t => new { t.TenantId, t.Id });
            e.Property(s => s.LessonPrice).HasPrecision(10, 2);
            e.ToTable(t => t.HasCheckConstraint("CK_Student_Terms", "\"LessonPrice\" >= 0 AND \"CancelCutoffHours\" >= 0"));
        });

        model.Entity<ScheduleTemplate>(e =>
        {
            e.HasIndex(s => new { s.TenantId, s.TutorId, s.DayOfWeek });
            e.HasOne(s => s.Tutor).WithMany().HasForeignKey(s => new { s.TenantId, s.TutorId })
                .HasPrincipalKey(t => new { t.TenantId, t.Id });
            e.ToTable(t => t.HasCheckConstraint("CK_Template_Time", "\"DayOfWeek\" BETWEEN 0 AND 6 AND \"DurationMinutes\" > 0"));
        });

        model.Entity<Lesson>(e =>
        {
            e.HasIndex(l => new { l.TenantId, l.TutorId, l.Date });
            e.HasIndex(l => new { l.TenantId, l.StudentId, l.Status });
            e.HasOne(l => l.Student).WithMany().HasForeignKey(l => new { l.TenantId, l.StudentId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id });
            e.HasOne(l => l.Tutor).WithMany().HasForeignKey(l => new { l.TenantId, l.TutorId })
                .HasPrincipalKey(t => new { t.TenantId, t.Id });
            e.HasOne<ScheduleTemplate>().WithMany().HasForeignKey(l => new { l.TenantId, l.TemplateId })
                .HasPrincipalKey(t => new { t.TenantId, t.Id });
            e.ToTable(t => t.HasCheckConstraint("CK_Lesson_Values",
                "\"DurationMinutes\" > 0 AND \"Status\" BETWEEN 0 AND 4 AND \"Recurrence\" IN (0,1)"));
        });

        model.Entity<InviteLink>(e =>
        {
            e.HasIndex(i => i.Code).IsUnique();
            e.HasOne(i => i.Student).WithMany().HasForeignKey(i => new { i.TenantId, i.StudentId })
                .HasPrincipalKey(s => new { s.TenantId, s.Id });
            e.HasOne<Tutor>().WithMany().HasForeignKey(i => new { i.TenantId, i.TutorId })
                .HasPrincipalKey(t => new { t.TenantId, t.Id });
        });

        foreach (var entity in model.Model.GetEntityTypes())
        {
            foreach (var fk in entity.GetForeignKeys())
                fk.DeleteBehavior = DeleteBehavior.Restrict;

            var e = model.Entity(entity.ClrType);
            e.Property<DateTime>("CreatedAt").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
            e.Property<long>("Version").IsRowVersion().HasDefaultValue(1L);
        }
    }
}
