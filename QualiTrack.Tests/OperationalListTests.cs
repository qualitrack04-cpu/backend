using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Models;
using Xunit;

namespace QualiTrack.Tests;

public class OperationalListTests : BaseIntegrationTest
{
    private void Login()
    {
        AuthenticateAs(
            TestAuthHelper.GenerateAdminToken(Factory.TestAdminId));
    }

    private async Task<(Guid[] Ids, int Total)> ReadList(
        string url, bool wrapped = false)
    {
        using var response = await Client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, body);

        using var json = JsonDocument.Parse(body);
        var rows = wrapped
            ? json.RootElement.GetProperty("data")
            : json.RootElement;

        var ids = rows.EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid())
            .ToArray();

        var total = int.Parse(
            response.Headers.GetValues("X-Total-Count").Single());

        return (ids, total);
    }

    [Fact]
    public async Task Finding_OperationalSortingAndPagination()
    {
        Login();

        var now = DateTime.UtcNow;
        var categories = await DbContext.FindingCategories
            .OrderBy(c => c.Severity)
            .ToListAsync();

        Assert.True(categories.Count >= 2);

        var high = categories.First();
        var low = categories.Last();

        var maxSeverity = categories.Max(c => c.Severity);

        high.Severity = maxSeverity + 1;
        low.Severity = maxSeverity + 2;

        var first = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "High severity newer",
            Category = high,
            FoundAt = now.AddHours(-2)
        };

        var second = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "High severity older",
            Category = high,
            FoundAt = now.AddHours(-3)
        };

        var third = new Finding
        {
            Id = Guid.NewGuid(),
            Title = "Low severity newest",
            Category = low,
            FoundAt = now.AddHours(-1)
        };

        DbContext.Findings.AddRange(first, second, third);
        await DbContext.SaveChangesAsync();

        var page1 = await ReadList(
            "/api/findings?operational=true&pageNumber=1&pageSize=2");

        var page2 = await ReadList(
            "/api/findings?operational=true&pageNumber=2&pageSize=2");

        Assert.Equal(3, page1.Total);
        Assert.Equal(3, page2.Total);
        Assert.Equal(new[] { first.Id, second.Id }, page1.Ids);
        Assert.Equal(new[] { third.Id }, page2.Ids);

        var legacy = await ReadList(
            "/api/findings?pageNumber=1&pageSize=10");

        Assert.Equal(
            new[] { third.Id, first.Id, second.Id },
            legacy.Ids);

        // Simulate category severity updated by Admin.
        high.Severity = maxSeverity + 4;
        low.Severity = maxSeverity + 3;
        await DbContext.SaveChangesAsync();

        var updated = await ReadList(
            "/api/findings?operational=true&pageNumber=1&pageSize=10");

        Assert.Equal(third.Id, updated.Ids[0]);

        var filtered = await ReadList(
            "/api/findings?operational=true&pageNumber=1&pageSize=10"
            + "&categoryName=" + Uri.EscapeDataString(high.Name));

        Assert.Equal(2, filtered.Total);
        Assert.Equal(new[] { first.Id, second.Id }, filtered.Ids);
    }

    [Fact]
    public async Task CapaAndFinding_RespectTerminalRetention()
    {
        Login();

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);

        var category = await DbContext.FindingCategories.FirstAsync();

        var maxOrderIndex = await DbContext.CapaStatuses
            .MaxAsync(c => (int?)c.OrderIndex) ?? 0;

        var active = new CapaStatus
        {
            Id = Guid.NewGuid(),
            Name = "Operational active fixture",
            OrderIndex = maxOrderIndex + 1,
            IsActive = true,
            IsTerminal = false
        };

        var terminal = new CapaStatus
        {
            Id = Guid.NewGuid(),
            Name = "Custom terminal fixture",
            OrderIndex = maxOrderIndex + 2,
            IsActive = true,
            IsTerminal = true
        };

        CAPA MakeCapa(
            string title,
            CapaStatus status,
            DateOnly deadline,
            DateTime? closedAt)
        {
            return new CAPA
            {
                Id = Guid.NewGuid(),
                Finding = new Finding
                {
                    Id = Guid.NewGuid(),
                    Title = title,
                    Category = category,
                    FoundAt = now
                },
                Status = status,
                PicId = Factory.TestAdminId,
                Deadline = deadline,
                ClosedAt = closedAt
            };
        }

        var overdue = MakeCapa(
            "Overdue", active, today.AddDays(-2), null);

        var upcoming = MakeCapa(
            "Upcoming", active, today.AddDays(2), null);

        var recent = MakeCapa(
            "Recently closed", terminal,
            today.AddDays(-3), now.AddHours(-23));

        var old = MakeCapa(
            "Previously closed", terminal,
            today.AddDays(-4), now.AddHours(-25));

        var missingTimestamp = MakeCapa(
            "Missing close timestamp", terminal,
            today.AddDays(3), null);

        DbContext.CAPAs.AddRange(
            overdue, upcoming, recent, old, missingTimestamp);

        await DbContext.SaveChangesAsync();

        var page1 = await ReadList(
            "/api/capas?operational=true&pageNumber=1&pageSize=2");

        var page2 = await ReadList(
            "/api/capas?operational=true&pageNumber=2&pageSize=2");

        Assert.Equal(3, page1.Total);
        Assert.Equal(3, page2.Total);

        Assert.Equal(
            new[] { overdue.Id, upcoming.Id }, page1.Ids);

        Assert.Equal(
            new[] { recent.Id }, page2.Ids);

        var legacy = await ReadList(
            "/api/capas?pageNumber=1&pageSize=10");

        Assert.Equal(5, legacy.Total);
        Assert.Contains(old.Id, legacy.Ids);
        Assert.Contains(missingTimestamp.Id, legacy.Ids);
        Assert.DoesNotContain(missingTimestamp.Id, page1.Ids);
        Assert.DoesNotContain(missingTimestamp.Id, page2.Ids);

        var findings = await ReadList(
            "/api/findings?operational=true&pageNumber=1&pageSize=10");

        Assert.Equal(3, findings.Total);
        Assert.DoesNotContain(old.FindingId, findings.Ids);
        Assert.Contains(recent.FindingId, findings.Ids);
        Assert.DoesNotContain(missingTimestamp.FindingId, findings.Ids);

        using var response = await Client.GetAsync(
            "/api/findings?operational=true&pageNumber=1&pageSize=10");

        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var closedFinding = json.RootElement.EnumerateArray()
            .Single(f => f.GetProperty("id").GetGuid() == recent.FindingId);

        Assert.Equal(
            terminal.Name,
            closedFinding.GetProperty("capaStatus").GetString());

        Assert.True(
            closedFinding.GetProperty("isCapaClosed").GetBoolean());

        Assert.NotEqual(
            JsonValueKind.Null,
            closedFinding.GetProperty("capaClosedAt").ValueKind);

        var legacyFindings = await ReadList(
            "/api/findings?pageNumber=1&pageSize=10");

        Assert.Equal(5, legacyFindings.Total);
        Assert.Contains(old.FindingId, legacyFindings.Ids);
        Assert.Contains(
            missingTimestamp.FindingId, legacyFindings.Ids);

        var auditee = new User
        {
            Id = Guid.NewGuid(),
            FullName = "CAPA PIC fixture",
            Email = "capa-pic@test.com",
            PasswordHash = "test-only",
            Role = "Auditee",
            Status = "Active",
            EmailVerified = true
        };

        DbContext.Users.Add(auditee);
        overdue.PicId = auditee.Id;
        recent.PicId = auditee.Id;
        old.PicId = auditee.Id;
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            auditee.Id.ToString(), auditee.Email, auditee.Role));

        var ownPage1 = await ReadList(
            "/api/capas?operational=true&pageNumber=1&pageSize=1");

        var ownPage2 = await ReadList(
            "/api/capas?operational=true&pageNumber=2&pageSize=1");

        Assert.Equal(2, ownPage1.Total);
        Assert.Equal(2, ownPage2.Total);
        Assert.Equal(new[] { overdue.Id }, ownPage1.Ids);
        Assert.Equal(new[] { recent.Id }, ownPage2.Ids);

        var ownHistory = await ReadList(
            "/api/capas?pageNumber=1&pageSize=10");

        Assert.Equal(3, ownHistory.Total);
        Assert.Contains(old.Id, ownHistory.Ids);
        Assert.DoesNotContain(upcoming.Id, ownHistory.Ids);

        Login();

        // Operational filtering must not delete records.
        Assert.Equal(5, await DbContext.CAPAs.CountAsync());
        Assert.Equal(5, await DbContext.Findings.CountAsync());
    }

    [Fact]
    public async Task Capa_StatusTransition_TracksClosedAt()
    {
        Login();

        var now = DateTime.UtcNow;
        var category = await DbContext.FindingCategories.FirstAsync();

        var maxOrder = await DbContext.CapaStatuses
            .MaxAsync(c => (int?)c.OrderIndex) ?? 0;

        var active = new CapaStatus
        {
            Id = Guid.NewGuid(),
            Name = "Lifecycle active fixture",
            OrderIndex = maxOrder + 1,
            IsActive = true,
            IsTerminal = false
        };

        var terminal = new CapaStatus
        {
            Id = Guid.NewGuid(),
            Name = "Lifecycle terminal fixture",
            OrderIndex = maxOrder + 2,
            IsActive = true,
            IsTerminal = true
        };

        var capa = new CAPA
        {
            Id = Guid.NewGuid(),
            Finding = new Finding
            {
                Id = Guid.NewGuid(),
                Title = "CAPA lifecycle fixture",
                Category = category,
                FoundAt = now
            },
            Status = active,
            PicId = Factory.TestAdminId,
            Deadline = DateOnly.FromDateTime(now.AddDays(2))
        };

        DbContext.CapaStatuses.AddRange(active, terminal);
        DbContext.CAPAs.Add(capa);
        await DbContext.SaveChangesAsync();

        var url = $"/api/capas/{capa.Id}/status";

        async Task ChangeStatus(Guid statusId)
        {
            using var response =
                await Client.PatchAsJsonAsync(url, statusId);

            Assert.True(
                response.IsSuccessStatusCode,
                await response.Content.ReadAsStringAsync());

            await DbContext.Entry(capa).ReloadAsync();

            Assert.Equal(statusId, capa.StatusId);
        }

        // Closing records the actual closure time.
        var beforeClose = DateTime.UtcNow;

        await ChangeStatus(terminal.Id);

        Assert.NotNull(capa.ClosedAt);
        Assert.InRange(
            capa.ClosedAt!.Value,
            beforeClose.AddSeconds(-1),
            DateTime.UtcNow.AddSeconds(1));

        var firstClosedAt = capa.ClosedAt.Value;

        // Repeated terminal updates preserve closure time.
        await ChangeStatus(terminal.Id);
        Assert.Equal(firstClosedAt, capa.ClosedAt);

        var recent = await ReadList(
            "/api/capas?operational=true&pageNumber=1&pageSize=10");

        Assert.Contains(capa.Id, recent.Ids);

        // Simulate closure more than 24 hours ago.
        var expired = now.AddHours(-25);

        capa.ClosedAt = expired;
        await DbContext.SaveChangesAsync();
        await DbContext.Entry(capa).ReloadAsync();

        var expiredClosedAt = capa.ClosedAt;

        await ChangeStatus(terminal.Id);
        Assert.Equal(expiredClosedAt, capa.ClosedAt);

        var operational = await ReadList(
            "/api/capas?operational=true&pageNumber=1&pageSize=10");

        Assert.DoesNotContain(capa.Id, operational.Ids);

        var history = await ReadList(
            "/api/capas?pageNumber=1&pageSize=10");

        Assert.Contains(capa.Id, history.Ids);

        // Reopening clears the old closure timestamp.
        await ChangeStatus(active.Id);
        Assert.Null(capa.ClosedAt);

        var reopened = await ReadList(
            "/api/capas?operational=true&pageNumber=1&pageSize=10");

        Assert.Contains(capa.Id, reopened.Ids);

        // Closing again starts a new retention period.
        await ChangeStatus(terminal.Id);

        Assert.NotNull(capa.ClosedAt);
        Assert.True(capa.ClosedAt!.Value > expired);

        Assert.Equal(1, await DbContext.CAPAs.CountAsync());
    }

    [Fact]
    public async Task Audit_OperationalSortingAndRetention()
    {
        Login();

        var now = DateTime.UtcNow;

        var checklist = new Checklist
        {
            Id = Guid.NewGuid(),
            Title = "Operational fixture",
            Standard = "ISO"
        };

        AuditSchedule MakeSchedule(
            string title, int days, AuditPriority priority)
        {
            return new AuditSchedule
            {
                Id = Guid.NewGuid(),
                AuditPlan = new AuditPlan
                {
                    Id = Guid.NewGuid(),
                    Title = title,
                    Year = now.Year,
                    Standard = "ISO",
                    Priority = priority
                },
                ScheduledDate = now.Date.AddDays(days),
                Department = "QA",
                AuditorName = "Fixture auditor"
            };
        }

        var overdue = MakeSchedule(
            "Overdue", -2, AuditPriority.Common);

        var upcoming = MakeSchedule(
            "Upcoming", 1, AuditPriority.Priority);

        var later = MakeSchedule(
            "Later", 5, AuditPriority.Common);

        var recent = MakeSchedule(
            "Recently completed", -3, AuditPriority.Common);

        var old = MakeSchedule(
            "Previously completed", -4, AuditPriority.Common);

        DbContext.AuditSchedules.AddRange(
            overdue, upcoming, later, recent, old);

        DbContext.AuditSessions.AddRange(
            new AuditSession
            {
                Id = Guid.NewGuid(),
                Schedule = recent,
                Checklist = checklist,
                Status = AuditSessionStatus.Completed,
                CompletedAt = now.AddHours(-23)
            },
            new AuditSession
            {
                Id = Guid.NewGuid(),
                Schedule = old,
                Checklist = checklist,
                Status = AuditSessionStatus.Completed,
                CompletedAt = now.AddHours(-25)
            });

        await DbContext.SaveChangesAsync();

        var page1 = await ReadList(
            "/api/audit-plans?operational=true&pageNumber=1&pageSize=2",
            true);

        var page2 = await ReadList(
            "/api/audit-plans?operational=true&pageNumber=2&pageSize=2",
            true);

        Assert.Equal(4, page1.Total);
        Assert.Equal(4, page2.Total);

        Assert.Equal(
            new[] { overdue.AuditPlanId, upcoming.AuditPlanId },
            page1.Ids);

        Assert.Equal(
            new[] { later.AuditPlanId, recent.AuditPlanId },
            page2.Ids);

        var overdueFilter = await ReadList(
            "/api/audit-plans?operational=true&filter=overdue"
            + "&pageNumber=1&pageSize=10", true);

        Assert.Equal(1, overdueFilter.Total);
        Assert.Equal(
            new[] { overdue.AuditPlanId }, overdueFilter.Ids);

        var priorityFilter = await ReadList(
            "/api/audit-plans?operational=true&filter=priority"
            + "&pageNumber=1&pageSize=10", true);

        Assert.Equal(2, priorityFilter.Total);

        Assert.Equal(
            new[] { overdue.AuditPlanId, upcoming.AuditPlanId },
            priorityFilter.Ids);

        var legacy = await ReadList(
            "/api/audit-plans?pageNumber=1&pageSize=10", true);

        Assert.Equal(5, legacy.Total);
        Assert.Contains(old.AuditPlanId, legacy.Ids);

        var newestCompletion = MakeSchedule(
            "Newest completion", -10, AuditPriority.Common);

        DbContext.AuditSchedules.Add(newestCompletion);
        DbContext.AuditSessions.Add(new AuditSession
        {
            Id = Guid.NewGuid(),
            Schedule = newestCompletion,
            Checklist = checklist,
            Status = AuditSessionStatus.Completed,
            CompletedAt = now.AddHours(-1)
        });

        await DbContext.SaveChangesAsync();

        var completedOrder = await ReadList(
            "/api/audit-plans?operational=true&pageNumber=2&pageSize=3",
            true);

        Assert.Equal(5, completedOrder.Total);
        Assert.Equal(
            new[] { recent.AuditPlanId, newestCompletion.AuditPlanId },
            completedOrder.Ids);
    }

    [Fact]
    public async Task Audit_MultipleSchedules_PreserveRoleScope()
    {
        var now = DateTime.UtcNow;

        var auditorA = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Auditor A",
            Email = "operational-a@test.com",
            PasswordHash = "test-only",
            Role = "AuditorInternal",
            EmailVerified = true
        };

        var auditorB = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Auditor B",
            Email = "operational-b@test.com",
            PasswordHash = "test-only",
            Role = "AuditorInternal",
            EmailVerified = true
        };

        var plan = new AuditPlan
        {
            Id = Guid.NewGuid(),
            Title = "Multi-schedule fixture",
            Standard = "ISO",
            Year = now.Year,
            Priority = AuditPriority.Common
        };

        var first = new AuditSchedule
        {
            Id = Guid.NewGuid(),
            AuditPlan = plan,
            AuditorId = auditorA.Id,
            AuditorName = auditorA.FullName,
            Department = "QA",
            ScheduledDate = now.AddDays(-2)
        };

        var second = new AuditSchedule
        {
            Id = Guid.NewGuid(),
            AuditPlan = plan,
            AuditorId = auditorB.Id,
            AuditorName = auditorB.FullName,
            Department = "Production",
            ScheduledDate = now.AddDays(2)
        };

        var auditee = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Operational Auditee",
            Email = "operational-auditee@test.com",
            PasswordHash = "test-only",
            Role = "Auditee",
            Status = "Active",
            EmailVerified = true
        };

        DbContext.AddRange(
            auditorA, auditorB, auditee, first, second);
        await DbContext.SaveChangesAsync();

        const string url =
            "/api/audit-plans?operational=true&pageNumber=1&pageSize=10";

        async Task CheckSchedules(string token, params Guid[] expected)
        {
            AuthenticateAs(token);

            using var response = await Client.GetAsync(url);
            response.EnsureSuccessStatusCode();

            using var json = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());

            var row = json.RootElement.GetProperty("data")
                .EnumerateArray().Single();

            Assert.Equal(plan.Id, row.GetProperty("id").GetGuid());

            var ids = row.GetProperty("schedules")
                .EnumerateArray()
                .Select(x => x.GetProperty("id").GetGuid())
                .ToArray();

            Assert.Equal(expected, ids);
            Assert.Equal(expected.Length,
                row.GetProperty("totalSchedules").GetInt32());

            Assert.Equal("1",
                response.Headers.GetValues("X-Total-Count").Single());
        }

        await CheckSchedules(
            TestAuthHelper.GenerateAdminToken(Factory.TestAdminId),
            first.Id, second.Id);

        await CheckSchedules(
            TestAuthHelper.GenerateQualityManagerToken(
                Factory.TestQualityManagerId),
            first.Id, second.Id);

        await CheckSchedules(
            TestAuthHelper.GenerateJwtToken(
                auditee.Id.ToString(),
                auditee.Email,
                auditee.Role),
            first.Id, second.Id);

        await CheckSchedules(
            TestAuthHelper.GenerateJwtToken(
                auditorA.Id.ToString(),
                auditorA.Email,
                auditorA.Role),
            first.Id);

        await CheckSchedules(
            TestAuthHelper.GenerateJwtToken(
                auditorB.Id.ToString(),
                auditorB.Email,
                auditorB.Role),
            second.Id);

        var overdue = await ReadList(url + "&filter=overdue", true);
        Assert.Equal(0, overdue.Total);
        Assert.Empty(overdue.Ids);

        ClearAuthentication();

        using var unauthorized = await Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized,
            unauthorized.StatusCode);
    }

    [Theory]
    [InlineData("WIB", "Asia/Jakarta")]
    [InlineData("WITA", "Asia/Makassar")]
    [InlineData("WIT", "Asia/Jayapura")]
    public async Task Audit_OverdueUsesConfiguredTimezone(
        string configuredZone, string zoneId)
    {
        Login();

        var config = await DbContext.SystemConfigs
            .SingleOrDefaultAsync(c => c.Key == "TimeZone");

        if (config == null)
        {
            config = new SystemConfig
            {
                Id = Guid.NewGuid(),
                Key = "TimeZone"
            };

            DbContext.SystemConfigs.Add(config);
        }

        config.Value = configuredZone;
        config.UpdateAt = DateTime.UtcNow;

        var now = DateTime.UtcNow;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);

        var localDate = TimeZoneInfo
            .ConvertTimeFromUtc(now, zone).Date;

        var midnight = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(
                localDate, DateTimeKind.Unspecified),
            zone);

        AuditSchedule MakeSchedule(string title, DateTime scheduledAt)
        {
            return new AuditSchedule
            {
                Id = Guid.NewGuid(),
                AuditPlan = new AuditPlan
                {
                    Id = Guid.NewGuid(),
                    Title = title,
                    Standard = "ISO",
                    Year = localDate.Year,
                    Priority = AuditPriority.Common
                },
                ScheduledDate = scheduledAt,
                Department = "QA",
                AuditorName = "Timezone fixture"
            };
        }

        var beforeMidnight = MakeSchedule(
            "Before local midnight", midnight.AddMinutes(-1));

        var atMidnight = MakeSchedule(
            "At local midnight", midnight);

        var afterMidnight = MakeSchedule(
            "After local midnight", midnight.AddMinutes(1));

        DbContext.AuditSchedules.AddRange(
            beforeMidnight, atMidnight, afterMidnight);

        await DbContext.SaveChangesAsync();

        var overdue = await ReadList(
            "/api/audit-plans?operational=true&filter=overdue"
            + "&pageNumber=1&pageSize=10", true);

        Assert.Equal(1, overdue.Total);
        Assert.Equal(
            new[] { beforeMidnight.AuditPlanId },
            overdue.Ids);

        var all = await ReadList(
            "/api/audit-plans?operational=true&filter=all"
            + "&pageNumber=1&pageSize=10", true);

        Assert.Equal(3, all.Total);

        Assert.Equal(
            new[]
            {
                beforeMidnight.AuditPlanId,
                atMidnight.AuditPlanId,
                afterMidnight.AuditPlanId
            },
            all.Ids);

        var legacy = await ReadList(
            "/api/audit-plans?pageNumber=1&pageSize=10", true);

        Assert.Equal(3, legacy.Total);
    }
}
