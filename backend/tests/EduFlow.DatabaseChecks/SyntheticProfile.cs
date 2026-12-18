using EduFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public static class SyntheticProfile
{
    public static async Task<Tutor> CreateAsync(AppDbContext db, Guid profileId, string name)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = name };
        var member = new TenantMember
        {
            Id = profileId, Tenant = tenant, TenantId = tenant.Id, User = new User(),
            Role = MemberRole.Owner, State = MemberState.Active
        };
        var tutor = new Tutor { Id = profileId, Member = member, TenantId = tenant.Id, Name = name };
        db.Tutors.Add(tutor);
        await db.SaveChangesAsync();
        tenant.State = TenantState.Active;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return tutor;
    }
}
