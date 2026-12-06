using QuestPDF.Fluent;
using QuestPDF.Helpers;
using Docnet.Core;
using Docnet.Core.Models;
using QuestPDF.Infrastructure;
using Microsoft.Extensions.Logging;
using QualiTrack.Constants;
using QualiTrack.Models;
using System.Threading;

namespace QualiTrack.Services;

public class PdfReportMetadata
{
    public int PageCount { get; set; }
    public long FileSizeBytes { get; set; }
    public string FileSizeFormatted { get; set; } = string.Empty;
}
public class PdfReportService(
    IStorageService storage,
    IWebHostEnvironment env,
    IHttpClientFactory httpClientFactory,
    ILogger<PdfReportService> logger)
{
    private static readonly SemaphoreSlim[] _pdfLocks =
        Enumerable.Range(0, 64)
            .Select(_ => new SemaphoreSlim(1, 1))
            .ToArray();
    public async Task<byte[]> GenerateAuditReport(AuditSession session)
    {
        if (session.Schedule == null)
            throw new InvalidOperationException($"Session {session.Id} tidak memiliki Schedule");
        
        if (session.Schedule.AuditPlan == null)
            throw new InvalidOperationException($"Schedule untuk session {session.Id} tidak memiliki AuditPlan");

        var schedule = session.Schedule;
        var plan = schedule.AuditPlan;
        var responses = session.Responses?
            .OrderBy(r => r.ChecklistItem?.OrderIndex ?? int.MaxValue)
            .ThenBy(r => r.ChecklistItemId)
            .ThenBy(r => r.Id)
            .ToList() ?? [];
        var findings = session.Findings?.ToList() ?? [];

        // Pre-download semua evidence images
        var evidenceImages = new Dictionary<string, byte[]>();
        foreach(var f in findings)
        {
            foreach(var ev in f.Evidences ?? [])
            {
                if (!evidenceImages.ContainsKey(ev.StoragePath))
                {
                    var bytes = await GetImageBytesAsync(ev.StoragePath);
                    if(bytes != null)
                        evidenceImages[ev.StoragePath] = bytes;
                }
            }
        }

        foreach(var r in responses)
        {
            foreach(var ev in r.Evidences ?? [])
            {
                if (!evidenceImages.ContainsKey(ev.StoragePath))
                {
                    var bytes = await GetImageBytesAsync(ev.StoragePath);
                    if(bytes != null)
                        evidenceImages[ev.StoragePath] = bytes;
                }
                
            }
        }

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(2, Unit.Centimetre);
                page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Arial"));

                page.Content().Element(content => ComposeAll(content, session, schedule, plan, responses, findings, evidenceImages));
                page.Footer().AlignCenter().Text(x =>
                {
                    x.Span("QualiTrack - Page ");
                    x.CurrentPageNumber();
                    x.Span(" / ");
                    x.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    private string? ResolveLocalEvidencePath(string storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
            return null;

        var key = storagePath.Replace('\\', '/').TrimStart('/');
        var segments = key.Split('/');

        if (segments.Any(part =>
            string.IsNullOrWhiteSpace(part) ||
            part == "." || part == ".."))
            return null;

        var root = Path.GetFullPath(
            Path.Combine(env.ContentRootPath, "uploads"));

        var relative = key.StartsWith("uploads/", StringComparison.Ordinal)
            ? key["uploads/".Length..]
            : key;

        var candidate = Path.GetFullPath(Path.Combine(root, relative));

        if (!candidate.StartsWith(
            root + Path.DirectorySeparatorChar,
            StringComparison.Ordinal))
            return null;

        if (File.Exists(candidate))
            return candidate;

        // Legacy storage keys may contain a prefix.
        var legacy = Path.Combine(root, Path.GetFileName(relative));
        return File.Exists(legacy) ? legacy : candidate;
    }

    private async Task<byte[]?> GetImageBytesAsync(string storagePath)
    {
        try
        {
            // Cek storage type untuk determine strategy
            if (storage is LocalStorageService)
            {
                // LocalStorageService: baca langsung dari disl
                var localPath = ResolveLocalEvidencePath(storagePath);
                if (localPath is null)
                    return null;
                if (File.Exists(localPath))
                    return await File.ReadAllBytesAsync(localPath);
                logger.LogWarning("Local file not found: {Path}", localPath);
                return null;
            }
            else
            {
                // S3StorageService: download via presigned URL
                var url = storage.GetPresignedUrl(storagePath);
                using var client = httpClientFactory.CreateClient();
                using var response = await client.GetAsync(url);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync();
                
                logger.LogWarning("Failed to download report image: {StatusCode}", response.StatusCode);
                
                return null;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Exception while fetching report image: {ExceptionType}", ex.GetType().Name);
            return null;
        }
    }

    private void ComposeAll(IContainer container, AuditSession session, AuditSchedule schedule, AuditPlan plan, List<AuditResponse> responses, List<Finding> findings, Dictionary<string, byte[]> evidenceImages)
    {
        container.Column(col =>
        {
            //HEADER
            col.Item().Background("#1a3a5c").Padding(16).Column(h =>
            {
                h.Item().Text("QUALITRACK - AUDIT REPORT")
                    .FontSize(18).Bold().FontColor("#ffffff").AlignCenter();
                h.Item().PaddingTop(4).Text($"Internal Audit Report - {plan.Standard}")
                    .FontSize(11).FontColor("#adc8e6").AlignCenter();
            });

            col.Item().PaddingTop(12).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); });

                void InfoRow(string label, string value)
                {
                    table.Cell().Padding(4).Text(label).SemiBold();
                    table.Cell().Padding(4).Text(value);
                }

                InfoRow("Audit ID", session.Id.ToString()[..8].ToUpper());
                InfoRow("Audit Plan ID", plan.Id.ToString()[..8].ToUpper());
                InfoRow("Department", schedule.Department);
                InfoRow("Audit Title", plan.Title);
                InfoRow("Auditor", schedule.Auditor?.FullName ?? schedule.AuditorName);
                InfoRow("Audit Date", QualiTrack.Helpers.DateHelper.FormatDate(schedule.ScheduledDate));
                InfoRow("Standard", plan.Standard);
                InfoRow("Audit Status", session.Status.ToString());
                InfoRow("Priority", plan.Priority.ToString());
                InfoRow("Started At", QualiTrack.Helpers.DateHelper.FormatDateTime(session.StartedAt) ?? "-");
                InfoRow("Completed At", QualiTrack.Helpers.DateHelper.FormatDateTime(session.CompletedAt) ?? "-");
            });

            // AUDIT RESULT OVERVIEW
            col.Item().PaddingTop(12).Column(summary =>
            {
                summary.Item().Background("#f0f4f8").Padding(8)
                    .Text("Audit Result Overview").FontSize(12).Bold();

                summary.Item().Padding(8).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                        c.RelativeColumn();
                    });

                    void Metric(string label, int value)
                    {
                        table.Cell().Padding(4).Column(metric =>
                        {
                            metric.Item().Text(value.ToString())
                                .FontSize(18).Bold().FontColor("#1a3a5c");
                            metric.Item().Text(label).FontSize(9);
                        });
                    }

                    Metric("Responses", responses.Count);
                    Metric("Pass", responses.Count(r => r.Answer == ResponseAnswer.Conform));
                    Metric("Fail", responses.Count(r => r.Answer == ResponseAnswer.NotConform));
                    Metric("Findings", findings.Count);
                });

                summary.Item().Padding(4).Text(
                    $"N/A responses: {responses.Count(r => r.Answer == ResponseAnswer.NotApplicable)}");
            });

            //AUDIT SUMMARY
            if (!string.IsNullOrEmpty(session.Summary?.Content))
            {
                col.Item().PaddingTop(12).Column(s =>
                {
                    s.Item().Background("#f0f4f8").Padding(8).Text("Audit Summary")
                        .FontSize(12).Bold();
                    s.Item().Padding(8).Text(session.Summary!.Content);
                });
            }

            //CHECKLIST RESULT
            col.Item().PaddingTop(16).Column(s =>
            {
                s.Item().Background("#f0f4f8").Padding(8).Text("Checklist Result")
                    .FontSize(12).Bold();

                if (!responses.Any())
                {
                    s.Item().Padding(8).Text("Belum ada jawaban checklist.").Italic();
                }
                else
                {
                    s.Item().PaddingTop(8).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(1);  // Clause
                            c.RelativeColumn(3);  // Checklist
                            c.RelativeColumn(1);  // Result
                        });

                        // Header
                        table.Header(h =>
                        {
                            static IContainer HCell(IContainer c) =>
                                c.Background("#1a3a5c").Padding(6);
                            static TextStyle HText() =>
                                TextStyle.Default.FontColor("#ffffff").FontSize(9).Bold();

                            h.Cell().Element(HCell).Text("Clause").Style(HText());
                            h.Cell().Element(HCell).Text("Checklist").Style(HText());
                            h.Cell().Element(HCell).Text("Result").Style(HText());
                        });

                        for (int i = 0; i < responses.Count; i++)
                        {
                            var r = responses[i];
                            var bg = i % 2 == 0 ? "#f9f9f9" : "#ffffff";
                            var resultColor = r.Answer == ResponseAnswer.Conform ? "#2e7d32"
                                : r.Answer == ResponseAnswer.NotConform ? "#c62828" : "#757575";
                            var resultText = r.Answer == ResponseAnswer.Conform ? "PASS"
                                : r.Answer == ResponseAnswer.NotConform ? "FAIL" : "N/A";

                            IContainer DCell(IContainer c) => c.Background(bg).Padding(5);

                            table.Cell().Element(DCell).Text(r.ChecklistItem?.ClauseRef ?? "-");
                            table.Cell().Element(DCell).Column(item =>
                            {
                                item.Item().Text(r.ChecklistItem?.Question ?? "-");
                                if (!string.IsNullOrWhiteSpace(r.Notes))
                                    item.Item().PaddingTop(3).Text($"Notes: {r.Notes}")
                                        .FontSize(9).FontColor("#555555");
                            });
                            table.Cell().Element(DCell).Text(resultText).FontColor(resultColor).Bold();
                        }
                    });
                }
            });

            //EVIDENCE DOCUMENTATION
            var passResponses = responses.Where(r => r.Answer == ResponseAnswer.Conform && r.Evidences != null && r.Evidences.Any()).ToList();
            var failFindings = findings
                .OrderBy(f => f.Category?.Severity ?? int.MaxValue)
                .ThenBy(f => f.FoundAt)
                .ThenBy(f => f.Id)
                .ToList();

            if (passResponses.Any() || failFindings.Any())
            {
                col.Item().PaddingTop(16).Column(s =>
                {
                    s.Item().Background("#f0f4f8").Padding(8).Text("Evidence Documentation")
                        .FontSize(12).Bold();

                    // PASS — foto saja
                    if (passResponses.Any())
                    {
                        s.Item().PaddingTop(8).Text("Conforming Evidence").FontSize(10).Bold().FontColor("#2e7d32");
                        foreach (var r in passResponses)
                        {
                            s.Item().PaddingTop(6).Column(rc =>
                            {
                                rc.Item().Text(r.ChecklistItem?.Question ?? "-").FontSize(9).FontColor("#555555");
                                foreach (var ev in r.Evidences!
                                    .OrderBy(e => e.UploadedAt)
                                    .ThenBy(e => e.Id))
                                {
                                    evidenceImages.TryGetValue(ev.StoragePath, out var imgBytes);
                                    rc.Item().PaddingTop(4).ShowEntire().Column(evidence =>
                                    {
                                        evidence.Item().Text(ev.FileName).FontSize(9);
                                        if (imgBytes != null)
                                            evidence.Item().PaddingTop(4).Height(180).Image(imgBytes).FitArea();
                                        else
                                            evidence.Item().Text("Evidence image unavailable").FontSize(9).Italic();
                                    });
                                }
                            });
                        }
                    }

                    // FAIL — foto + category + note (dari finding description)
                    if (failFindings.Any())
                    {
                        s.Item().PaddingTop(12).Text("Audit Findings").FontSize(10).Bold().FontColor("#c62828");
                        foreach (var f in failFindings)
                        {
                            s.Item().PaddingTop(8).Column(fc =>
                            {
                                fc.Item().Text(f.Title).FontSize(11).Bold().FontColor("#c62828");
                                fc.Item().Text($"Category: {f.Category?.Name ?? "Unknown"}").FontSize(9).FontColor("#555555");
                                fc.Item().Text($"Reporter: {(string.IsNullOrWhiteSpace(f.ReporterName) ? "-" : f.ReporterName)}").FontSize(9);
                                fc.Item().Text($"Department: {f.Department}").FontSize(9);
                                fc.Item().Text($"Clause Reference: {f.ClauseRef}").FontSize(9);
                                fc.Item().Text($"Status: {f.Status}").FontSize(9);
                                fc.Item().Text($"Found At: {QualiTrack.Helpers.DateHelper.FormatDate(f.FoundAt)}").FontSize(9);
                                fc.Item().PaddingTop(2).Text($"Description: {f.Description}").FontSize(9);

                                if (f.Capa is { } capa)
                                {
                                    fc.Item().PaddingTop(6).Background("#f0f4f8").Padding(6).Column(c =>
                                    {
                                        c.Item().Text("Corrective and Preventive Action").Bold();
                                        c.Item().Text($"Root Cause: {capa.RootCause}");
                                        c.Item().Text($"Corrective Action: {capa.CorrectiveAction}");
                                        c.Item().Text($"Preventive Action: {capa.PreventiveAction ?? "-"}");
                                        c.Item().Text($"PIC: {capa.Pic?.FullName ?? "-"}");
                                        c.Item().Text($"Deadline: {QualiTrack.Helpers.DateHelper.FormatDate(capa.Deadline)}");
                                        c.Item().Text($"Status: {capa.Status?.Name ?? "-"}");
                                    });
                                }

                                var findingEvidences = f.Evidences?
                                    .OrderBy(e => e.UploadedAt)
                                    .ThenBy(e => e.Id)
                                    .ToList() ?? [];
                                if (findingEvidences.Any())
                                {
                                    fc.Item().PaddingTop(4).Text("Evidence:").FontSize(9).SemiBold();
                                    foreach(var ev in findingEvidences)
                                    {
                                        evidenceImages.TryGetValue(ev.StoragePath, out var imageBytes);
                                        fc.Item().PaddingTop(4).ShowEntire().Column(evidence =>
                                        {
                                            evidence.Item().Text(ev.FileName).FontSize(9);
                                            if (imageBytes != null)
                                                evidence.Item().PaddingTop(4).Height(180).Image(imageBytes).FitArea();
                                            else
                                                evidence.Item().Text("Evidence image unavailable").FontSize(9).Italic();
                                        });
                                    }
                                }
                            });
                        }
                    }
                });
            }

            // ===== RECOMMENDATION =====
            // col.Item().PaddingTop(16).Column(s =>
            // {
            //     s.Item().Text("Recommendation").FontSize(14).Bold();
            //     s.Item().LineHorizontal(1).LineColor("#1a3a5c");
            //     s.Item().PaddingTop(8).Column(rc =>
            //     {
            //         if (!failFindings.Any())
            //         {
            //             rc.Item().Text("Tidak ada temuan signifikan. Pertahankan standar yang ada.").Italic();
            //         }
            //         else
            //         {
            //             for (int i = 0; i < failFindings.Count; i++)
            //             {
            //                 var f = failFindings[i];
            //                 rc.Item().Text($"{i + 1}. {f.Description}");
            //             }
            //         }
            //     });
            // });
        });
    }

    private const int ReportLayoutVersion = 3;

    private object EvidenceFingerprint(EvidenceFile evidence)
    {
        var path = storage is LocalStorageService
            ? ResolveLocalEvidencePath(evidence.StoragePath)
            : null;

        var file = path is not null ? new FileInfo(path) : null;

        return new
        {
            evidence.Id,
            evidence.FileName,
            evidence.StoragePath,
            evidence.ContentType,
            evidence.FileSizeBytes,
            evidence.UploadedAt,
            LocalExists = file?.Exists,
            LocalLength = file?.Exists == true ? file.Length : (long?)null,
            LocalModified = file?.Exists == true
                ? file.LastWriteTimeUtc
                : (DateTime?)null
        };
    }

    private string ComputeReportFingerprint(AuditSession session)
    {
        var schedule = session.Schedule;
        var plan = schedule.AuditPlan;

        var snapshot = new
        {
            Version = ReportLayoutVersion,
            session.Id,
            session.Status,
            session.StartedAt,
            session.CompletedAt,
            Summary = session.Summary?.Content,
            Schedule = new
            {
                schedule.Department,
                schedule.ScheduledDate,
                Auditor = schedule.Auditor?.FullName ?? schedule.AuditorName
            },
            Plan = new
            {
                plan.Id,
                plan.Title,
                plan.Standard,
                plan.Priority
            },
            Responses = session.Responses
                .OrderBy(r => r.Id)
                .Select(r => new
                {
                    r.Id,
                    r.ChecklistItemId,
                    r.Answer,
                    r.Notes,
                    Question = r.ChecklistItem?.Question,
                    Clause = r.ChecklistItem?.ClauseRef,
                    Order = r.ChecklistItem?.OrderIndex,
                    Evidence = r.Evidences
                        .OrderBy(e => e.Id)
                        .Select(EvidenceFingerprint)
                        .ToArray()
                }).ToArray(),
            Findings = session.Findings
                .OrderBy(f => f.Id)
                .Select(f => new
                {
                    f.Id,
                    f.Title,
                    f.Department,
                    f.ReporterName,
                    f.Description,
                    f.ClauseRef,
                    f.FoundAt,
                    f.Status,
                    Category = f.Category?.Name,
                    Severity = f.Category?.Severity,
                    Capa = f.Capa == null ? null : new
                    {
                        f.Capa.Id,
                        f.Capa.RootCause,
                        f.Capa.CorrectiveAction,
                        f.Capa.PreventiveAction,
                        Pic = f.Capa.Pic?.FullName,
                        f.Capa.Deadline,
                        Status = f.Capa.Status?.Name
                    },
                    Evidence = (f.Evidences ?? [])
                        .OrderBy(e => e.Id)
                        .Select(EvidenceFingerprint)
                        .ToArray()
                }).ToArray()
        };

        var bytes = System.Text.Json.JsonSerializer
            .SerializeToUtf8Bytes(snapshot);

        return Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(bytes));
    }

    public async Task<PdfReportMetadata> GetOrGeneratePdfMetadata(Guid sessionId, AuditSession? session = null)
    {
        var pdfPath = GetPdfFilePath(sessionId);

        var lockIndex = (int)((uint)sessionId.GetHashCode() % (uint)_pdfLocks.Length);
        var lockObj = _pdfLocks[lockIndex];

        await lockObj.WaitAsync();
        try
        {
            var fingerprintPath = pdfPath + ".sha256";
            var fingerprint = session is null
                ? null
                : ComputeReportFingerprint(session);

            var shouldRegenerate = !File.Exists(pdfPath);

            if (!shouldRegenerate && fingerprint is not null)
            {
                shouldRegenerate = !File.Exists(fingerprintPath)
                    || !string.Equals(
                        await File.ReadAllTextAsync(fingerprintPath),
                        fingerprint,
                        StringComparison.Ordinal);
            }

            if (shouldRegenerate)
            {
                if (File.Exists(fingerprintPath))
                    File.Delete(fingerprintPath);

                await GenerateAndSavePdfAsync(sessionId, session, pdfPath);

                if (fingerprint is not null)
                {
                    var temp = fingerprintPath + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        await File.WriteAllTextAsync(temp, fingerprint);
                        File.Move(temp, fingerprintPath, overwrite: true);
                    }
                    finally
                    {
                        if (File.Exists(temp))
                            File.Delete(temp);
                    }
                }
            }

            return await ExtractPdfMetadataAsync(pdfPath);
        }
        finally
        {
            lockObj.Release();
        }
    }

    private string GetPdfFilePath(Guid sessionId)
    {
        var fileName = $"{FileConstants.AuditReportFilePrefix}{sessionId}{FileConstants.AuditReportFileExtension}";
        var privateFolder = Path.Combine(env.ContentRootPath, "private-reports");
        Directory.CreateDirectory(privateFolder);
        return Path.Combine(privateFolder, fileName);
    }

    private async Task GenerateAndSavePdfAsync(Guid sessionId, AuditSession? session, string pdfPath)
    {
        if (session == null )
        {
            logger.LogError("Cannot generate PDF for session {SessionId}: session object is null", sessionId);
            throw new ArgumentNullException(nameof(session), $"Session object is required to generate PDF for session {sessionId}");
        }

        try
        {
            var pdfBytes = await GenerateAuditReport(session);

            // Write ke temp file dulu, baru rename (atomic operation)
            var tempPath = $"{pdfPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, pdfBytes);
                File.Move(tempPath, pdfPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            logger.LogInformation("PDF generated succesfully for session {SessionId} at {Path}", sessionId, pdfPath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to generate PDF for session {SessionId}", sessionId);
            throw;
        }
    }

    private async Task<PdfReportMetadata> ExtractPdfMetadataAsync(string pdfPath)
    {
        try
        {
            var fileInfo = new FileInfo(pdfPath);
            var fileSizeBytes = fileInfo.Length;
            var pdfBytes = await File.ReadAllBytesAsync(pdfPath);
            var pageCount = CountPdfPages(pdfBytes);
            return new PdfReportMetadata
            {
                PageCount = pageCount,
                FileSizeBytes = fileSizeBytes,
                FileSizeFormatted = FormatFileSize(fileSizeBytes)
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to extract metadata from PDF at {Path}", pdfPath);
            throw;
        }
    }

    private static int CountPdfPages(byte[] pdfBytes)
    {
        using var docReader = DocLib.Instance.GetDocReader(pdfBytes, new PageDimensions(1080, 1920));
        return docReader.GetPageCount();
    }

    private static string FormatFileSize(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB"};
        double size = bytes;
        int order = 0;

        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}
