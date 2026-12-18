using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using EduFlow.Domain.Enums;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class FoundationChecks
{
    private record Fixture(CoreService Service, Tutor Tutor, Guid Student, Guid Template, string Code);

    private static async Task<Fixture> Seed(AppDbContext db, string name)
    {
        var tutor = await SyntheticProfile.CreateAsync(db, Guid.NewGuid(), name);
        var service = new CoreService(db, new AppSettings(SyntheticTutorId: tutor.Id));
        var student = await service.CreateStudentAsync(new("Shared name", "", 10));
        await service.CreateStudentAsync(new($"Second {name}", "", 20));
        var slot = await service.AddSlotAsync(new(2, "11:00", 60, false));
        var invite = await service.CreateInviteAsync(student.Id);
        foreach (var (day, status) in new[] { (-2, LessonStatus.Completed), (2, LessonStatus.Confirmed), (3, LessonStatus.Pending) })
            db.Lessons.Add(new Lesson
            {
                TenantId = tutor.TenantId, TutorId = tutor.Id, StudentId = student.Id, TemplateId = slot.Id,
                Date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(day)), StartTime = new(11, 0), Status = status
            });
        await db.SaveChangesAsync();
        return new(service, tutor, student.Id, slot.Id, invite!.Code);
    }

    public static async Task Run(NpgsqlConnection connection)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseOptions.Configure(options, connection.ConnectionString);
        await using var db = new AppDbContext(options.Options);
        var a = await Seed(db, "Synthetic A");
        var b = await Seed(db, "Synthetic B");
        var tenant = a.Tutor.TenantId;
        var tutor = a.Tutor.Id;
        db.ChangeTracker.Clear();

        async Task Reject(string sql, string state, params string[] constraints)
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            try
            {
                await cmd.ExecuteNonQueryAsync();
                throw new Exception($"Expected {state} for {sql}");
            }
            catch (PostgresException ex) when (ex.SqlState == state &&
                (constraints.Length == 0 || constraints.Contains(ex.ConstraintName)))
            {
                Console.WriteLine($"Rejected {state} {ex.ConstraintName}");
            }
        }

        await using var integrity = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM "Students" s
                JOIN "Tutors" t ON (t."TenantId",t."Id") = (s."TenantId",s."TutorId")
                JOIN "TenantMembers" m ON (m."TenantId",m."Id") = (t."TenantId",t."Id")
                WHERE m."Role"='Owner' AND m."State"='Active') = 4
            AND NOT EXISTS (
                SELECT FROM pg_constraint c
                WHERE c.connamespace='public'::regnamespace AND c.contype='f'
                  AND (c.confdeltype <> 'r' OR NOT c.convalidated OR
                    (c.confrelid NOT IN ('"Tenants"'::regclass,'"Users"'::regclass)
                     AND (array_length(c.conkey,1) < 2 OR
                        pg_get_constraintdef(c.oid) NOT LIKE 'FOREIGN KEY ("TenantId",%("TenantId",%'))))
            """, connection);
        if (await integrity.ExecuteScalarAsync() is not true) throw new Exception("Invalid ownership or FK");

        await Reject($"""
            INSERT INTO "Lessons" ("Id","TenantId","TutorId","StudentId","Date","StartTime","DurationMinutes",
                "Status","Recurrence","Reminder24Sent","Reminder1Sent")
            VALUES (gen_random_uuid(),'{tenant}','{tutor}','{b.Student}',current_date,'12:00',60,2,0,false,false)
            """, "23503", "FK_Lessons_Students_TenantId_StudentId");
        await Reject($"""
            INSERT INTO "InviteLinks" ("Id","TenantId","TutorId","StudentId","Code","ExpiresAt","Used")
            VALUES (gen_random_uuid(),'{tenant}','{tutor}','{b.Student}','foreign',now(),false)
            """, "23503", "FK_InviteLinks_Students_TenantId_StudentId");
        await Reject($"""UPDATE "ScheduleTemplates" SET "TutorId"='{b.Tutor.Id}' WHERE "Id"='{a.Template}'""",
            "23503", "FK_ScheduleTemplates_Tutors_TenantId_TutorId");
        await Reject($"""UPDATE "Lessons" SET "StudentId"='{b.Student}' WHERE "TenantId"='{tenant}'""",
            "23503", "FK_Lessons_Students_TenantId_StudentId");
        await Reject($"""UPDATE "Lessons" SET "TemplateId"='{b.Template}' WHERE "TenantId"='{tenant}'""",
            "23503", "FK_Lessons_ScheduleTemplates_TenantId_TemplateId");

        string Member(string role) => $"""
            INSERT INTO "TenantMembers" ("Id","TenantId","UserId","Role","State")
            VALUES (gen_random_uuid(),'{tenant}','{b.Tutor.Member.UserId}','{role}','Active')
            """;
        await Reject($"""
            INSERT INTO "TenantMembers" ("Id","TenantId","UserId","Role","State")
            VALUES (gen_random_uuid(),'{tenant}','{a.Tutor.Member.UserId}','Owner','Revoked')
            """, "23505", "IX_TenantMembers_TenantId_UserId");
        await Reject(Member("Owner"), "23505", "UX_ActiveOwner", "UX_ActiveMember");
        await Reject(Member("Teacher"), "23505", "UX_ActiveMember");
        await Reject("""
            INSERT INTO "Tenants" ("Id","Name","State") VALUES (gen_random_uuid(),'invalid','Active')
            """, "23514", "CK_ActiveOwner");
        var revoke = $"""UPDATE "TenantMembers" SET "State"='Revoked' WHERE "Id"='{tutor}'""";
        await Reject(revoke, "23514", "CK_ActiveOwner");
        await Reject("""UPDATE "Tenants" SET "LateFeeMode"=50""", "23514", "CK_Tenant_Fee");
        await Reject("""UPDATE "Tenants" SET "RequestTTL"='14 min'""", "23514", "CK_Tenant_TTL");
        await Reject("""UPDATE "Tenants" SET "Zone"='invalid/zone'""", "23514", "CK_Tenant_Zone");
        await Reject("""DELETE FROM "Lessons" """, "42501");

        await a.Service.SetCutoffAsync(0);
        db.ChangeTracker.Clear();
        if ((await a.Service.GetTutorAsync()).Member.Tenant.CutoffHours != 0 ||
            (await b.Service.GetTutorAsync()).Member.Tenant.CutoffHours != 24 ||
            (await a.Service.ListStudentsAsync()).Count != 2 ||
            await a.Service.DeleteStudentAsync(b.Student) || await a.Service.CreateInviteAsync(b.Student) != null)
            throw new Exception("Synthetic profile scope failed");

        if (!await a.Service.RemoveSlotAsync(a.Template))
            throw new Exception("Template archive failed");
        await Reject($"""UPDATE "Lessons" SET "TemplateId"='{a.Template}' WHERE "TenantId"='{tenant}'""",
            "23514", "CK_LiveTemplate");

        if (!await a.Service.DeleteStudentAsync(a.Student))
            throw new Exception("Archive failed");
        db.ChangeTracker.Clear();
        var history = await a.Service.ListLessonsAsync(DateOnly.MinValue, DateOnly.MaxValue);
        if (history.Count != 3 || history.Count(l => l.Status == LessonStatus.Completed) != 1 ||
            history.Count(l => l.Status == LessonStatus.Cancelled) != 2 ||
            (await a.Service.ListStudentsAsync()).Count != 1 || (await b.Service.ListStudentsAsync()).Count != 2 ||
            await a.Service.CreateInviteAsync(a.Student) != null || (await a.Service.ResolveInviteAsync(123, a.Code)).ok ||
            !await db.InviteLinks.AnyAsync(i => i.StudentId == a.Student) ||
            !await db.ScheduleTemplates.AnyAsync(s => s.Id == a.Template && s.ArchivedAt != null))
            throw new Exception("Archive lost history or allowed active operations");
        await Reject($"""UPDATE "Lessons" SET "Status"=2 WHERE "StudentId"='{a.Student}'""",
            "23514", "CK_LiveStudent");

        await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "Tenants" SET "State"='Closed' WHERE "Id"={tenant}""");
        await using var command = new NpgsqlCommand(revoke, connection);
        if (await command.ExecuteNonQueryAsync() != 1 || await a.Service.ListStudentsAsync() is not [] ||
            !await db.TenantMembers.AnyAsync(m => m.Id == tutor && m.State == MemberState.Revoked))
            throw new Exception("Revocation failed");
        await Reject($"""UPDATE "Students" SET "TutorId"='{tutor}' WHERE "TenantId"='{tenant}'""",
            "23514", "CK_LiveTeacher");
        Console.WriteLine("A3 upgrade, synthetic profiles, FK, membership and archive checks passed.");
    }
}
