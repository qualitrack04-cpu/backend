using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QualiTrack.Models;
using Xunit;

namespace QualiTrack.Tests;

public class AuditBatchAuthorizationTests : BaseIntegrationTest
{
    private async Task<(Guid SessionId, Guid ItemId, Guid AuditorId, Guid OldResponseId)>
        SeedAudit(AuditSessionStatus status = AuditSessionStatus.InProgress)
    {
        var auditor = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Assigned Auditor",
            Email = "assigned-auditor@test.com",
            PasswordHash = "test-only",
            Role = "AuditorInternal",
            Status = "Active",
            EmailVerified = true
        };

        var plan = new AuditPlan
        {
            Id = Guid.NewGuid(),
            Title = "Batch authorization fixture",
            Standard = "ISO",
            Year = DateTime.UtcNow.Year
        };

        var schedule = new AuditSchedule
        {
            Id = Guid.NewGuid(),
            AuditPlan = plan,
            AuditorId = auditor.Id,
            AuditorName = auditor.FullName,
            Department = "QA",
            ScheduledDate = DateTime.UtcNow
        };

        var checklist = new Checklist
        {
            Id = Guid.NewGuid(),
            Title = "Authorization checklist",
            Standard = "ISO",
            Department = "QA"
        };

        var item = new ChecklistItem
        {
            Id = Guid.NewGuid(),
            Checklist = checklist,
            Question = "Is the procedure compliant?",
            ClauseRef = "4.1",
            OrderIndex = 1
        };

        var session = new AuditSession
        {
            Id = Guid.NewGuid(),
            Schedule = schedule,
            Checklist = checklist,
            Status = status,
            CompletedAt = status == AuditSessionStatus.Completed
                ? DateTime.UtcNow
                : null
        };

        var oldResponse = new AuditResponse
        {
            Id = Guid.NewGuid(),
            Session = session,
            ChecklistItem = item,
            Answer = ResponseAnswer.NotConform,
            Notes = "Original answer"
        };

        DbContext.AddRange(auditor, oldResponse);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        return (session.Id, item.Id, auditor.Id, oldResponse.Id);
    }

    private static object Payload(Guid sessionId, Guid itemId)
        => new
        {
            sessionId,
            responses = new[]
            {
                new
                {
                    checklistItemId = itemId,
                    isPassed = true,
                    notes = "Updated answer"
                }
            }
        };

    private async Task AssertOriginalAnswer(
        Guid sessionId, Guid oldResponseId)
    {
        var saved = await DbContext.AuditResponses
            .AsNoTracking()
            .SingleAsync(x => x.SessionId == sessionId);

        Assert.Equal(oldResponseId, saved.Id);
        Assert.Equal(ResponseAnswer.NotConform, saved.Answer);
        Assert.Equal("Original answer", saved.Notes);
    }

    [Theory]
    [InlineData("AuditorInternal")]
    [InlineData("QualityManager")]
    [InlineData("Admin")]
    public async Task Batch_AuthorizedRole_SavesAnswers(string role)
    {
        var fixture = await SeedAudit();

        var token = role switch
        {
            "Admin" => TestAuthHelper.GenerateAdminToken(
                Factory.TestAdminId),
            "QualityManager" =>
                TestAuthHelper.GenerateQualityManagerToken(
                    Factory.TestQualityManagerId),
            _ => TestAuthHelper.GenerateJwtToken(
                fixture.AuditorId.ToString(),
                "assigned-auditor@test.com",
                "AuditorInternal")
        };

        AuthenticateAs(token);

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(fixture.SessionId, fixture.ItemId));

        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"Expected 200, got {(int)response.StatusCode}: {body}");

        using var json = JsonDocument.Parse(body);

        Assert.Equal(1,
            json.RootElement.GetProperty("total").GetInt32());

        Assert.Equal("Jawaban berhasil disimpan",
            json.RootElement.GetProperty("message").GetString());

        var saved = await DbContext.AuditResponses
            .AsNoTracking()
            .SingleAsync(x => x.SessionId == fixture.SessionId);

        Assert.Equal(fixture.ItemId, saved.ChecklistItemId);
        Assert.Equal(ResponseAnswer.Conform, saved.Answer);
        Assert.Equal("Updated answer", saved.Notes);
    }

    [Theory]
    [InlineData("AuditorInternal")]
    [InlineData("Auditee")]
    public async Task Batch_ForbiddenRole_PreservesAnswers(string role)
    {
        var fixture = await SeedAudit();

        var otherUser = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Other User",
            Email = "other-user@test.com",
            PasswordHash = "test-only",
            Role = role,
            Status = "Active",
            EmailVerified = true
        };

        DbContext.Users.Add(otherUser);
        await DbContext.SaveChangesAsync();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            otherUser.Id.ToString(),
            otherUser.Email,
            role));

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(fixture.SessionId, fixture.ItemId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        await AssertOriginalAnswer(
            fixture.SessionId, fixture.OldResponseId);
    }

    [Fact]
    public async Task Batch_WithoutToken_PreservesAnswers()
    {
        var fixture = await SeedAudit();
        ClearAuthentication();

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(fixture.SessionId, fixture.ItemId));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        await AssertOriginalAnswer(
            fixture.SessionId, fixture.OldResponseId);
    }

    [Fact]
    public async Task Batch_MissingSession_ReturnsNotFound()
    {
        var fixture = await SeedAudit();

        AuthenticateAs(TestAuthHelper.GenerateAdminToken(
            Factory.TestAdminId));

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(Guid.NewGuid(), fixture.ItemId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        await AssertOriginalAnswer(
            fixture.SessionId, fixture.OldResponseId);
    }

    [Fact]
    public async Task Batch_CompletedSession_PreservesAnswers()
    {
        var fixture = await SeedAudit(AuditSessionStatus.Completed);

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            fixture.AuditorId.ToString(),
            "assigned-auditor@test.com",
            "AuditorInternal"));

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(fixture.SessionId, fixture.ItemId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await AssertOriginalAnswer(
            fixture.SessionId, fixture.OldResponseId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_UnchangedAnswer_PreservesEvidence(
        bool changeNotes)
    {
        var fixture = await SeedAudit();

        var evidence = new EvidenceFile
        {
            Id = Guid.NewGuid(),
            AuditResponseId = fixture.OldResponseId,
            FileName = "audit-evidence.png",
            StoragePath = "uploads/audit-evidence.png",
            ContentType = "image/png",
            FileSizeBytes = 128,
            UploadedAt = DateTime.UtcNow
        };

        DbContext.EvidenceFiles.Add(evidence);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            fixture.AuditorId.ToString(),
            "assigned-auditor@test.com",
            "AuditorInternal"));

        var notes = changeNotes
            ? "Updated notes"
            : "Original answer";

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await Client.PostAsJsonAsync(
                "/api/audit-responses/batch",
                new
                {
                    sessionId = fixture.SessionId,
                    responses = new[]
                    {
                        new
                        {
                            checklistItemId = fixture.ItemId,
                            isPassed = false,
                            notes
                        }
                    }
                });

            var body = await response.Content.ReadAsStringAsync();

            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                body);

            using var json = JsonDocument.Parse(body);

            Assert.Equal(1,
                json.RootElement.GetProperty("total").GetInt32());

            Assert.Equal("Jawaban berhasil disimpan",
                json.RootElement.GetProperty("message").GetString());

            var saved = await DbContext.AuditResponses
                .AsNoTracking()
                .SingleAsync(x => x.SessionId == fixture.SessionId);

            Assert.Equal(fixture.OldResponseId, saved.Id);
            Assert.Equal(ResponseAnswer.NotConform, saved.Answer);
            Assert.Equal(notes, saved.Notes);

            var savedEvidence = await DbContext.EvidenceFiles
                .AsNoTracking()
                .SingleAsync(x => x.AuditResponseId == saved.Id);

            Assert.Equal(evidence.Id, savedEvidence.Id);
            Assert.Equal(evidence.StoragePath, savedEvidence.StoragePath);
            Assert.Equal(evidence.FileName, savedEvidence.FileName);
            Assert.Equal(evidence.FileSizeBytes, savedEvidence.FileSizeBytes);
        }
    }

    [Fact]
    public async Task Batch_ChangedAnswer_ReplacesPreviousResponse()
    {
        var fixture = await SeedAudit();

        var evidence = new EvidenceFile
        {
            Id = Guid.NewGuid(),
            AuditResponseId = fixture.OldResponseId,
            FileName = "old-evidence.png",
            StoragePath = "uploads/old-evidence.png",
            ContentType = "image/png",
            FileSizeBytes = 128,
            UploadedAt = DateTime.UtcNow
        };

        DbContext.EvidenceFiles.Add(evidence);
        await DbContext.SaveChangesAsync();
        DbContext.ChangeTracker.Clear();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            fixture.AuditorId.ToString(),
            "assigned-auditor@test.com",
            "AuditorInternal"));

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/batch",
            Payload(fixture.SessionId, fixture.ItemId));

        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            body);

        var saved = await DbContext.AuditResponses
            .AsNoTracking()
            .SingleAsync(x => x.SessionId == fixture.SessionId);

        Assert.NotEqual(fixture.OldResponseId, saved.Id);
        Assert.Equal(ResponseAnswer.Conform, saved.Answer);
        Assert.Equal("Updated answer", saved.Notes);

        Assert.False(await DbContext.EvidenceFiles
            .AnyAsync(x => x.Id == evidence.Id));

        Assert.False(await DbContext.AuditResponses
            .AnyAsync(x => x.Id == fixture.OldResponseId));
    }

    [Fact]
    public async Task Progress_AssignedAuditor_StillWorks()
    {
        var fixture = await SeedAudit();

        AuthenticateAs(TestAuthHelper.GenerateJwtToken(
            fixture.AuditorId.ToString(),
            "assigned-auditor@test.com",
            "AuditorInternal"));

        using var response = await Client.PostAsJsonAsync(
            "/api/audit-responses/progress",
            new
            {
                sessionId = fixture.SessionId,
                checklistItemId = fixture.ItemId,
                isPassed = true,
                notes = "Web progress"
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = await DbContext.AuditResponses
            .AsNoTracking()
            .SingleAsync(x => x.SessionId == fixture.SessionId);

        Assert.Equal(fixture.OldResponseId, saved.Id);
        Assert.Equal(ResponseAnswer.Conform, saved.Answer);
        Assert.Equal("Web progress", saved.Notes);
    }
}
