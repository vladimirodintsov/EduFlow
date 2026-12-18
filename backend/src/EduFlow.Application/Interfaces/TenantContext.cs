using EduFlow.Domain.Entities;

namespace EduFlow.Application.Interfaces;

public enum TenantContextSource { Session, BackgroundJob }

public sealed record TenantContext(Guid TenantId, Guid UserId, Guid MemberId, MemberRole Role,
    TenantContextSource Source, string CorrelationId);
