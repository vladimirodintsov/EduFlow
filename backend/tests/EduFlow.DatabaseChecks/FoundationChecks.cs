using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using EduFlow.Domain.Enums;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class FoundationChecks
{
    // Run the A3 checks against the A5 schema to exercise its constraints in isolation.
    private sealed class FoundationDbContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            model.Entity<Student>().Ignore(s => s.TelegramVerifiedAt);
            foreach (var entity in model.Model.GetEntityTypes())
                model.Entity(entity.ClrType).HasQueryFilter(null);
        }

        protected override void ValidateTenantChanges() { }
    }

    private record Fixture(CoreService Service, Tutor Tutor, Guid Student, Guid Template, string Code);

    private static async Task<Fixture> Seed(AppDbContext db, string name)
    {
        var tutor = await SyntheticProfile.CreateAsync(db, Guid.NewGuid(), name);
        var service = new CoreService(db, new(tutor.TenantId, tutor.Member.UserId, tutor.Id,
            MemberRole.Owner, TenantContextSource.BackgroundJob, "A3 fixture"));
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
        await using var db = new FoundationDbContext(options.Options);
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
                     AND NOT (c.conrelid = '"CredentialChallenges"'::regclass AND c.confrelid = '"AccountSessions"'::regclass
                         AND pg_get_constraintdef(c.oid) = 'FOREIGN KEY ("SessionId") REFERENCES "AccountSessions"("Id") ON DELETE RESTRICT')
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

        async Task Changed(string sql, int count)
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            if (await cmd.ExecuteNonQueryAsync() != count) throw new Exception($"Unexpected row count: {sql}");
        }

        string NewInvite(Guid student, Tutor profile) => $"""
            INSERT INTO "InviteLinks" ("Id","TenantId","TutorId","StudentId","Code","ExpiresAt","Used")
            VALUES (gen_random_uuid(),'{profile.TenantId}','{profile.Id}','{student}','test-new',now()+interval '1 day',false)
            """;
        string NewLesson(Guid student, Tutor profile) => $"""
            INSERT INTO "Lessons" ("Id","TenantId","TutorId","StudentId","Date","StartTime","DurationMinutes",
                "Status","Recurrence","Reminder24Sent","Reminder1Sent")
            VALUES (gen_random_uuid(),'{profile.TenantId}','{profile.Id}','{student}',current_date+2,'12:00',60,2,0,false,false)
            """;
        await Reject(NewLesson(a.Student, a.Tutor), "23514", "CK_LiveStudent");
        await Reject(NewInvite(a.Student, a.Tutor), "23514", "CK_LiveStudent");
        await Reject($"""UPDATE "Students" SET "ArchivedAt"=NULL WHERE "Id"='{a.Student}'""",
            "23514", "CK_StudentArchived");
        await Reject($"""UPDATE "InviteLinks" SET "Used"=true WHERE "StudentId"='{a.Student}'""",
            "23514", "CK_LiveStudent");
        await Reject($"""UPDATE "InviteLinks" SET "ExpiresAt"="ExpiresAt"+interval '1 day' WHERE "StudentId"='{a.Student}'""",
            "23514", "CK_LiveStudent");
        await Changed($"""UPDATE "Students" SET "ArchivedAt"="ArchivedAt" WHERE "Id"='{a.Student}'""", 1);
        await Changed($"""UPDATE "Lessons" SET "CancelReason"='history' WHERE "StudentId"='{a.Student}' AND "Status"=4""", 2);
        await Changed($"""UPDATE "InviteLinks" SET "ExpiresAt"=now() WHERE "StudentId"='{a.Student}'""", 1);
        if (await a.Service.DeleteStudentAsync(a.Student) ||
            !await db.Lessons.AnyAsync(l => l.StudentId == a.Student && l.Status == LessonStatus.Completed))
            throw new Exception("Repeated archive changed history");

        // Observe the lock rather than relying on a delay to order the two transactions.
        async Task Race(string first, Func<Task> second)
        {
            await using var writer = new NpgsqlConnection(connection.ConnectionString);
            await writer.OpenAsync();
            await using var tx = await writer.BeginTransactionAsync();
            await using var write = new NpgsqlCommand(first, writer, tx);
            if (await write.ExecuteNonQueryAsync() != 1) throw new Exception("Missing race fixture");
            var pending = second();
            await using var blocked = new NpgsqlCommand(
                $"SELECT pg_backend_pid() = ANY(pg_blocking_pids({connection.ProcessID}))", writer, tx);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (await blocked.ExecuteScalarAsync(timeout.Token) is not true)
                await Task.Delay(10, timeout.Token);
            await tx.CommitAsync();
            await pending;
        }

        string Archive(Guid id) => $"""UPDATE "Students" SET "ArchivedAt"=now() WHERE "Id"='{id}'""";
        await Race(Archive(b.Student), () => Reject(NewInvite(b.Student, b.Tutor), "23514", "CK_LiveStudent"));
        var secondStudent = (await b.Service.ListStudentsAsync()).Single().Id;
        await Race(NewLesson(secondStudent, b.Tutor), () => Changed(Archive(secondStudent), 1));
        if (!await db.Lessons.AnyAsync(l => l.StudentId == secondStudent && l.Status == LessonStatus.Cancelled))
            throw new Exception("Archive missed a concurrent lesson");

        var other = (await a.Service.ListStudentsAsync()).Single().Id;
        await Reject($"""UPDATE "Lessons" SET "StudentId"='{other}' WHERE "StudentId"='{a.Student}'""",
            "23514", "CK_HistoryOwner");
        await Reject($"""UPDATE "InviteLinks" SET "StudentId"='{other}' WHERE "StudentId"='{a.Student}'""",
            "23514", "CK_HistoryOwner");
        var active = await a.Service.CreateInviteAsync(other);
        var lesson = await a.Service.CreateLessonAsync(new(other, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(8)),
            "09:00", 60, Recurrence.Once, null));
        if (active == null || !lesson.ok) throw new Exception("Missing revocation fixture");

        await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "Tenants" SET "State"='Closed' WHERE "Id"={tenant}""");
        await using var command = new NpgsqlCommand(revoke, connection);
        if (await command.ExecuteNonQueryAsync() != 1 || await a.Service.ListStudentsAsync() is not [] ||
            !await db.TenantMembers.AnyAsync(m => m.Id == tutor && m.State == MemberState.Revoked))
            throw new Exception("Revocation failed");
        await Reject($"""UPDATE "Students" SET "TutorId"='{tutor}' WHERE "TenantId"='{tenant}'""",
            "23514", "CK_LiveTeacher");
        await Reject($"""UPDATE "TenantMembers" SET "State"='Active' WHERE "Id"='{tutor}'""",
            "23514", "CK_MemberRevoked");
        await Reject(NewInvite(other, a.Tutor), "23514", "CK_LiveTeacher");
        await Reject($"""UPDATE "InviteLinks" SET "Used"=true WHERE "StudentId"='{other}'""",
            "23514", "CK_LiveTeacher");
        await Reject($"""UPDATE "Lessons" SET "Date"="Date"+1 WHERE "StudentId"='{other}'""",
            "23514", "CK_LiveTeacher");
        await Changed($"""UPDATE "Students" SET "ArchivedAt"=now() WHERE "Id"='{other}'""", 1);
        await Changed($"""UPDATE "Lessons" SET "CancelReason"='history' WHERE "StudentId"='{other}' AND "Status"=4""", 1);
        Console.WriteLine("A3 upgrade, synthetic profiles, FK, membership and archive checks passed.");
    }
}
