using ExpertLink.Data;
using ExpertLink.Models;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ExpertLink.Services;

// ===========================================================================
// SUMMARY REPORTS (PDF)
// Collects the figures for a date range and draws them as a PDF document
// with the QuestPDF library (Community licence, set in Program.cs).
//   - Admin:      business summary for the whole platform
//   - Consultant: personal performance and earnings summary
// The date range is based on the appointment (session) date.
// ===========================================================================

public class ReportRow
{
    public int Id { get; set; }
    public string Reference => "EXL-" + Id.ToString("D5");
    public DateOnly Date { get; set; }
    public TimeOnly Start { get; set; }
    public string Client { get; set; } = "";
    public int ConsultantId { get; set; }
    public string Consultant { get; set; } = "";
    public string Category { get; set; } = "";
    public string Service { get; set; } = "";
    public ConsultationMode Mode { get; set; }
    public AppointmentStatus Status { get; set; }
    public decimal Fee { get; set; }
    public decimal Paid { get; set; }       // payment kept (status Paid)
    public decimal Refunded { get; set; }   // payment refunded
    public int? Rating { get; set; }
    public string? Comment { get; set; }
}

public class ReportItem
{
    public string Label { get; set; } = "";
    public decimal Value { get; set; }
    public string Display { get; set; } = "";
}

public class ConsultantRank
{
    public string Name { get; set; } = "";
    public int Sessions { get; set; }
    public decimal Revenue { get; set; }
    public double Rating { get; set; }
}

public class ReportData
{
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";       // whole platform / consultant name
    public string GeneratedBy { get; set; } = "";
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public DateTime GeneratedAt { get; set; } = DateTime.Now;

    public List<ReportRow> Rows { get; set; } = [];

    // Key figures
    public int Total => Rows.Count;
    public int Completed => Rows.Count(r => r.Status == AppointmentStatus.Completed);
    public int Cancelled => Rows.Count(r => r.Status is AppointmentStatus.Cancelled or AppointmentStatus.Rejected);
    public int NoShow => Rows.Count(r => r.Status is AppointmentStatus.NoShow or AppointmentStatus.ConsultantNoShow);
    public int Upcoming => Rows.Count(r => r.Status is AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn);
    public decimal Revenue => Rows.Sum(r => r.Paid);
    public decimal Refunds => Rows.Sum(r => r.Refunded);
    public decimal Earnings => Rows.Where(r => r.Status == AppointmentStatus.Completed).Sum(r => r.Fee);
    public int Reviews => Rows.Count(r => r.Rating != null);
    public double AverageRating => Reviews == 0 ? 0 : Rows.Where(r => r.Rating != null).Average(r => r.Rating!.Value);
    public double CompletionRate
    {
        get
        {
            int finished = Completed + NoShow + Cancelled;
            return finished == 0 ? 0 : 100.0 * Completed / finished;
        }
    }

    // Admin only
    public int NewClients { get; set; }
    public int NewConsultants { get; set; }
    public List<ConsultantRank> TopConsultants { get; set; } = [];

    // Breakdowns (filled by the service)
    public List<ReportItem> ByMonth { get; set; } = [];
    public List<ReportItem> ByStatus { get; set; } = [];
    public List<ReportItem> ByGroup { get; set; } = [];     // admin: revenue by specialty, consultant: earnings by service
    public string ByGroupTitle { get; set; } = "";
    public List<ReportItem> ByWeekday { get; set; } = [];
    public List<ReportItem> ByMode { get; set; } = [];
}

public class ReportService(AppDbContext db)
{
    public const int MaxDays = 366;

    private static readonly string Brand = "#0F766E";
    private static readonly string BrandSoft = "#CCFBF1";
    private static readonly string Muted = "#64748B";
    private static readonly string Line = "#E2E8F0";

    // Validates the requested period. Default = the current month.
    public static (DateOnly From, DateOnly To, string? Error) Range(DateOnly? from, DateOnly? to)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var f = from ?? monthStart;
        var t = to ?? monthStart.AddMonths(1).AddDays(-1);
        string? error = null;

        if (f > t)
        {
            (f, t) = (t, f);
            error = "The start date was after the end date, so the two dates were swapped.";
        }
        if (t.DayNumber - f.DayNumber + 1 > MaxDays)
        {
            t = f.AddDays(MaxDays - 1);
            error = $"A report can cover at most {MaxDays} days, so the end date was changed to {t:d MMM yyyy}.";
        }
        return (f, t, error);
    }

    // -----------------------------------------------------------------------
    // Data
    // -----------------------------------------------------------------------
    private Task<List<ReportRow>> LoadRows(DateOnly from, DateOnly to, int? consultantId)
    {
        var q = db.Appointments.Where(a => a.Date >= from && a.Date <= to);
        if (consultantId != null) q = q.Where(a => a.ConsultantId == consultantId);

        return q.OrderBy(a => a.Date).ThenBy(a => a.StartTime)
            .Select(a => new ReportRow
            {
                Id = a.Id,
                Date = a.Date,
                Start = a.StartTime,
                Client = a.Client.Name,
                ConsultantId = a.ConsultantId,
                Consultant = a.Consultant.Name,
                Category = a.Consultant.CustomSpecialty ?? (a.Consultant.Category != null ? a.Consultant.Category.Name : "Uncategorised"),
                Service = a.Service.Name,
                Mode = a.Mode,
                Status = a.Status,
                Fee = a.Fee,
                Paid = a.Payment != null && a.Payment.Status == PaymentStatus.Paid ? a.Payment.Amount : 0,
                Refunded = a.Payment != null && a.Payment.Status == PaymentStatus.Refunded ? a.Payment.Amount : 0,
                Rating = a.Review != null ? a.Review.Rating : (int?)null,
                Comment = a.Review != null ? a.Review.Comment : null,
            })
            .ToListAsync();
    }

    private static void FillCommon(ReportData d)
    {
        // Month by month (every month in the range, even empty ones)
        var m = new DateOnly(d.From.Year, d.From.Month, 1);
        while (m <= d.To)
        {
            var rows = d.Rows.Where(r => r.Date.Year == m.Year && r.Date.Month == m.Month).ToList();
            d.ByMonth.Add(new ReportItem
            {
                Label = m.ToString("MMM yyyy"),
                Value = rows.Count,
                Display = $"{rows.Count} · {Helper.Money(rows.Sum(r => r.Paid))}"
            });
            m = m.AddMonths(1);
        }

        d.ByStatus = d.Rows.GroupBy(r => r.Status)
            .Select(g => new ReportItem { Label = g.Key.Text(), Value = g.Count(), Display = g.Count().ToString() })
            .OrderByDescending(i => i.Value).ToList();

        var days = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        d.ByWeekday = days.Select(day =>
        {
            int n = d.Rows.Count(r => r.Date.DayOfWeek == day);
            return new ReportItem { Label = day.ToString(), Value = n, Display = n.ToString() };
        }).ToList();

        d.ByMode = d.Rows.GroupBy(r => r.Mode)
            .Select(g => new ReportItem { Label = g.Key.Text(), Value = g.Count(), Display = g.Count().ToString() })
            .OrderByDescending(i => i.Value).ToList();
    }

    public async Task<ReportData> BuildAdminAsync(DateOnly from, DateOnly to, string generatedBy)
    {
        var d = new ReportData
        {
            Title = "Business Summary Report",
            Subject = "All consultants and clients",
            GeneratedBy = generatedBy,
            From = from,
            To = to,
            Rows = await LoadRows(from, to, null),
        };
        FillCommon(d);

        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        d.NewClients = await db.Clients.CountAsync(c => c.CreatedAt >= start && c.CreatedAt < end);
        d.NewConsultants = await db.Consultants.CountAsync(c => c.CreatedAt >= start && c.CreatedAt < end);

        d.ByGroupTitle = "Revenue by specialty";
        d.ByGroup = d.Rows.GroupBy(r => r.Category)
            .Select(g => new ReportItem { Label = g.Key, Value = g.Sum(r => r.Paid), Display = Helper.Money(g.Sum(r => r.Paid)) })
            .OrderByDescending(i => i.Value).ToList();

        d.TopConsultants = d.Rows.GroupBy(r => r.Consultant)
            .Select(g => new ConsultantRank
            {
                Name = g.Key,
                Sessions = g.Count(r => r.Status == AppointmentStatus.Completed),
                Revenue = g.Sum(r => r.Paid),
                Rating = g.Any(r => r.Rating != null) ? g.Where(r => r.Rating != null).Average(r => r.Rating!.Value) : 0
            })
            .OrderByDescending(c => c.Revenue).ThenByDescending(c => c.Sessions)
            .Take(5).ToList();
        return d;
    }

    public async Task<ReportData> BuildConsultantAsync(int consultantId, DateOnly from, DateOnly to)
    {
        var name = await db.Consultants.Where(c => c.Id == consultantId).Select(c => c.Name).FirstOrDefaultAsync() ?? "Consultant";
        var d = new ReportData
        {
            Title = "Consultant Performance Report",
            Subject = name,
            GeneratedBy = name,
            From = from,
            To = to,
            Rows = await LoadRows(from, to, consultantId),
        };
        FillCommon(d);

        d.ByGroupTitle = "Earnings by service (completed sessions)";
        d.ByGroup = d.Rows.Where(r => r.Status == AppointmentStatus.Completed).GroupBy(r => r.Service)
            .Select(g => new ReportItem { Label = g.Key, Value = g.Sum(r => r.Fee), Display = $"{g.Count()} · {Helper.Money(g.Sum(r => r.Fee))}" })
            .OrderByDescending(i => i.Value).ToList();
        return d;
    }

    // -----------------------------------------------------------------------
    // PDF
    // -----------------------------------------------------------------------
    public byte[] AdminPdf(ReportData d) => Pdf(d, admin: true);

    public byte[] ConsultantPdf(ReportData d) => Pdf(d, admin: false);

    private static byte[] Pdf(ReportData d, bool admin)
    {
        return Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(1.6f, Unit.Centimetre);
                page.PageColor("#FFFFFF");
                page.DefaultTextStyle(t => t.FontFamily("Arial").FontSize(9.5f).FontColor("#1E293B"));

                page.Header().Element(c => Header(c, d));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(14);

                    // ---- key figures
                    col.Item().Element(c => SectionTitle(c, "Key figures"));
                    if (admin)
                    {
                        col.Item().Element(c => Tiles(c, [
                            (d.Total.ToString(), "Appointments"),
                            (d.Completed.ToString(), "Completed"),
                            (Helper.Money(d.Revenue), "Revenue collected"),
                            (Helper.Money(d.Refunds), "Refunded"),
                        ]));
                        col.Item().Element(c => Tiles(c, [
                            ($"{d.CompletionRate:0}%", "Completion rate"),
                            (d.Reviews == 0 ? "-" : $"{d.AverageRating:0.00} / 5", $"Avg rating ({d.Reviews} reviews)"),
                            (d.NewClients.ToString(), "New clients"),
                            (d.NewConsultants.ToString(), "New consultants"),
                        ]));
                    }
                    else
                    {
                        col.Item().Element(c => Tiles(c, [
                            (d.Total.ToString(), "Appointments"),
                            (d.Completed.ToString(), "Completed sessions"),
                            (Helper.Money(d.Earnings), "Earnings (completed)"),
                            (d.Upcoming.ToString(), "Upcoming / pending"),
                        ]));
                        col.Item().Element(c => Tiles(c, [
                            ($"{d.CompletionRate:0}%", "Completion rate"),
                            (d.Cancelled.ToString(), "Cancelled / rejected"),
                            (d.NoShow.ToString(), "No-shows"),
                            (d.Reviews == 0 ? "-" : $"{d.AverageRating:0.00} / 5", $"Avg rating ({d.Reviews} reviews)"),
                        ]));
                    }

                    // ---- charts
                    col.Item().Row(row =>
                    {
                        row.Spacing(18);
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Element(x => SectionTitle(x, "Appointments by month"));
                            c.Item().PaddingTop(6).Element(x => Bars(x, d.ByMonth, Brand, 70));
                        });
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Element(x => SectionTitle(x, "Appointments by status"));
                            c.Item().PaddingTop(6).Element(x => Bars(x, d.ByStatus, "#6366F1", 70));
                        });
                    });

                    col.Item().Row(row =>
                    {
                        row.Spacing(18);
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Element(x => SectionTitle(x, d.ByGroupTitle));
                            c.Item().PaddingTop(6).Element(x => Bars(x, d.ByGroup, "#F59E0B", 95));
                        });
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Element(x => SectionTitle(x, "Busiest days of the week"));
                            c.Item().PaddingTop(6).Element(x => Bars(x, d.ByWeekday, "#14B8A6", 30));
                            c.Item().PaddingTop(10).Element(x => SectionTitle(x, "Consultation mode"));
                            c.Item().PaddingTop(6).Element(x => Bars(x, d.ByMode, "#64748B", 30));
                        });
                    });

                    // ---- top consultants (admin) / recent reviews (consultant)
                    if (admin)
                    {
                        col.Item().Element(c => SectionTitle(c, "Top consultants (by revenue)"));
                        col.Item().Element(c => TopTable(c, d.TopConsultants));
                    }
                    else
                    {
                        var reviews = d.Rows.Where(r => r.Rating != null).OrderByDescending(r => r.Date).Take(6).ToList();
                        col.Item().Element(c => SectionTitle(c, "Recent reviews"));
                        col.Item().Element(c => ReviewList(c, reviews));
                    }

                    // ---- detailed list (starts on a new page)
                    col.Item().PageBreak();
                    col.Item().Element(c => SectionTitle(c, $"Appointment list ({d.Total})"));
                    col.Item().Element(c => AppointmentTable(c, d.Rows, admin));
                });

                page.Footer().Row(row =>
                {
                    row.RelativeItem().Text("ExpertLink Consultation Appointment System · Confidential").FontSize(8).FontColor(Muted);
                    row.ConstantItem(90).AlignRight().Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                        t.Span("Page ");
                        t.CurrentPageNumber();
                        t.Span(" of ");
                        t.TotalPages();
                    });
                });
            });
        }).GeneratePdf();
    }

    private static void Header(IContainer c, ReportData d)
    {
        c.BorderBottom(2).BorderColor(Brand).PaddingBottom(8).Row(row =>
        {
            row.RelativeItem().Column(col =>
            {
                col.Item().Text(t =>
                {
                    t.Span("Expert").FontSize(20).Bold();
                    t.Span("Link").FontSize(20).Bold().FontColor(Brand);
                });
                col.Item().Text(d.Title).FontSize(13).SemiBold();
                col.Item().Text(d.Subject).FontColor(Muted);
            });
            row.ConstantItem(200).AlignRight().Column(col =>
            {
                col.Item().AlignRight().Text($"Period: {d.From:d MMM yyyy} – {d.To:d MMM yyyy}").SemiBold();
                col.Item().AlignRight().Text($"Generated: {d.GeneratedAt:d MMM yyyy, h:mm tt}").FontColor(Muted);
                col.Item().AlignRight().Text($"By: {d.GeneratedBy}").FontColor(Muted);
            });
        });
    }

    private static void SectionTitle(IContainer c, string title)
    {
        c.BorderBottom(1).BorderColor(Line).PaddingBottom(3).Text(title).FontSize(11).Bold().FontColor(Brand);
    }

    private static void Tiles(IContainer c, (string Value, string Label)[] tiles)
    {
        c.Row(row =>
        {
            row.Spacing(8);
            foreach (var tile in tiles)
            {
                row.RelativeItem().Background(BrandSoft).Padding(8).Column(col =>
                {
                    col.Item().Text(tile.Value).FontSize(14).Bold();
                    col.Item().Text(tile.Label).FontSize(8).FontColor(Muted);
                });
            }
        });
    }

    // Horizontal bar chart drawn with plain boxes (bar length = value / largest value)
    private static void Bars(IContainer c, List<ReportItem> items, string color, float labelWidth)
    {
        if (items.Count == 0)
        {
            c.Text("No data for this period.").FontColor(Muted).Italic();
            return;
        }
        var max = items.Max(i => i.Value);
        if (max <= 0) max = 1;

        c.Column(col =>
        {
            col.Spacing(3);
            foreach (var item in items)
            {
                float share = (float)(item.Value / max);
                col.Item().Row(row =>
                {
                    row.Spacing(4);
                    row.ConstantItem(labelWidth).AlignMiddle().Text(item.Label).FontSize(8);
                    row.RelativeItem().AlignMiddle().Height(9).Row(bar =>
                    {
                        if (share > 0.001f) bar.RelativeItem(share).Background(color);
                        if (share < 0.999f) bar.RelativeItem(1 - share).Background("#F1F5F9");
                    });
                    row.ConstantItem(70).AlignMiddle().AlignRight().Text(item.Display).FontSize(8);
                });
            }
        });
    }

    private static IContainer HeadCell(IContainer c) =>
        c.Background(Brand).PaddingVertical(4).PaddingHorizontal(4);

    private static IContainer BodyCell(IContainer c) =>
        c.BorderBottom(1).BorderColor(Line).PaddingVertical(3).PaddingHorizontal(4);

    private static void TopTable(IContainer c, List<ConsultantRank> list)
    {
        if (list.Count == 0)
        {
            c.Text("No data for this period.").FontColor(Muted).Italic();
            return;
        }
        c.Table(table =>
        {
            table.ColumnsDefinition(cols =>
            {
                cols.ConstantColumn(24);
                cols.RelativeColumn(3);
                cols.RelativeColumn(2);
                cols.RelativeColumn(2);
                cols.RelativeColumn(2);
            });
            table.Header(h =>
            {
                foreach (var title in new[] { "#", "Consultant", "Completed sessions", "Revenue", "Avg rating" })
                    h.Cell().Element(HeadCell).Text(title).FontColor("#FFFFFF").SemiBold().FontSize(8.5f);
            });
            int i = 1;
            foreach (var r in list)
            {
                table.Cell().Element(BodyCell).Text((i++).ToString());
                table.Cell().Element(BodyCell).Text(r.Name);
                table.Cell().Element(BodyCell).Text(r.Sessions.ToString());
                table.Cell().Element(BodyCell).Text(Helper.Money(r.Revenue));
                table.Cell().Element(BodyCell).Text(r.Rating > 0 ? r.Rating.ToString("0.00") : "-");
            }
        });
    }

    private static void ReviewList(IContainer c, List<ReportRow> reviews)
    {
        if (reviews.Count == 0)
        {
            c.Text("No reviews for this period.").FontColor(Muted).Italic();
            return;
        }
        c.Column(col =>
        {
            col.Spacing(5);
            foreach (var r in reviews)
            {
                col.Item().BorderLeft(3).BorderColor("#F59E0B").PaddingLeft(6).Column(x =>
                {
                    x.Item().Text($"Rating {r.Rating}/5   {r.Client} · {r.Service} · {r.Date:d MMM yyyy}")
                        .FontSize(8.5f).SemiBold();
                    if (!string.IsNullOrWhiteSpace(r.Comment))
                        x.Item().Text(r.Comment).FontSize(8.5f).FontColor(Muted).Italic();
                });
            }
        });
    }

    private static void AppointmentTable(IContainer c, List<ReportRow> rows, bool admin)
    {
        if (rows.Count == 0)
        {
            c.Text("No appointments in this period.").FontColor(Muted).Italic();
            return;
        }
        c.Table(table =>
        {
            table.ColumnsDefinition(cols =>
            {
                cols.ConstantColumn(58);   // ref
                cols.ConstantColumn(70);   // date
                cols.RelativeColumn(3);    // client
                if (admin) cols.RelativeColumn(3);   // consultant
                cols.RelativeColumn(4);    // service
                cols.ConstantColumn(58);   // status
                cols.ConstantColumn(62);   // fee
            });
            table.Header(h =>
            {
                var titles = admin
                    ? new[] { "Ref", "Date / time", "Client", "Consultant", "Service", "Status", "Fee" }
                    : new[] { "Ref", "Date / time", "Client", "Service", "Status", "Fee" };
                foreach (var t in titles)
                    h.Cell().Element(HeadCell).Text(t).FontColor("#FFFFFF").SemiBold().FontSize(8);
            });
            foreach (var r in rows)
            {
                table.Cell().Element(BodyCell).Text(r.Reference).FontSize(8);
                table.Cell().Element(BodyCell).Text($"{r.Date:dd/MM/yy} {r.Start.Time12()}").FontSize(8);
                table.Cell().Element(BodyCell).Text(r.Client).FontSize(8);
                if (admin) table.Cell().Element(BodyCell).Text(r.Consultant).FontSize(8);
                table.Cell().Element(BodyCell).Text($"{r.Service} ({r.Mode.Text()})").FontSize(8);
                table.Cell().Element(BodyCell).Text(r.Status.Text()).FontSize(8);
                table.Cell().Element(BodyCell).AlignRight().Text(Helper.Money(r.Fee)).FontSize(8);
            }
        });
    }
}
