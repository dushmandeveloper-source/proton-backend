using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Web_Backend.Areas.Admin.Models;

namespace Web_Backend.Classes
{
    // Official-style A4 PDF of a student's Placement Exam / University
    // Application (Admin -> Student -> Details -> Applications). Black and
    // navy only, ruled label/value tables, numbered sections, declaration
    // and an office-use box, so it prints and photocopies like a real form.
    public static class ApplicationPdf
    {
        private static readonly string Navy = "#1b2a4a";
        private static readonly string Rule = "#9aa3b2";
        private static readonly string Shade = "#eef1f6";
        // Serif (Times New Roman) when the server has it, else QuestPDF's bundled Lato.
        // QuestPDF doesn't see system fonts by itself, so register the files once.
        private static readonly string Serif = RegisterSerif();

        private static string RegisterSerif()
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var found = false;
            foreach (var f in new[] { "times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf" })
            {
                var path = Path.Combine(dir ?? "", f);
                if (!File.Exists(path)) continue;
                try { using var fs = File.OpenRead(path); QuestPDF.Drawing.FontManager.RegisterFont(fs); found = true; }
                catch (Exception) { /* unreadable font -> fall back */ }
            }
            return found ? "Times New Roman" : "Lato";
        }

        public static byte[] Exam(Student s, ApplicationState<ExamApplicationForm> st)
        {
            var f = st.Form;
            return Build("PLACEMENT EXAMINATION APPLICATION FORM", "Form PEA", Number("PEA", s, st), s, st.Status, st.SubmittedDate, new[]
            {
                ("Personal Particulars", new (string, string)[]
                {
                    ("Surname", f.Surname), ("Given name(s)", f.GivenName),
                    ("Date of birth", D(f.DateOfBirth)), ("Age (years)", f.Age?.ToString() ?? ""),
                    ("NIC / Passport No.", f.NicOrPassport), ("Gender", f.Gender),
                }),
                ("Educational Qualifications", new (string, string)[]
                {
                    ("Name of school", f.SchoolName), ("", ""),
                    ("G.C.E. A/L stream", f.ALStream), ("Preferred exam subject", f.PreferredSubject),
                    ("Passed all three A/L subjects", f.PassedAllThree), ("Year of completing A/L", f.ALYear),
                    ("Number of A/L attempts", f.ALAttempts), ("", ""),
                }),
                ("Contact Information", new (string, string)[]
                {
                    ("E-mail address", f.Email), ("Telephone", f.Phone),
                    ("WhatsApp", f.WhatsApp), ("District", f.District),
                    ("Permanent address", f.Address), ("", ""),
                }),
            });
        }

        public static byte[] University(Student s, ApplicationState<UniversityApplicationForm> st)
        {
            var f = st.Form;
            return Build("UNIVERSITY ADMISSION APPLICATION FORM", "Form UAA", Number("UAA", s, st), s, st.Status, st.SubmittedDate, new[]
            {
                ("Programme Applied For", new (string, string)[]
                {
                    ("Programme type", f.ProgramType), ("Preferred intake", f.Intake),
                    ("Programme / course", f.ProgramName), ("", ""),
                    ("University preference", string.IsNullOrEmpty(f.UniversityName) ? "No preference" : f.UniversityName), ("Preferred year", f.PreferredYear),
                }),
                ("Personal Particulars", new (string, string)[]
                {
                    ("Full name", f.FullName), ("", ""),
                    ("Date of birth", D(f.DateOfBirth)), ("Gender", f.Gender),
                    ("Nationality", f.Nationality), ("NIC number", f.NicNumber),
                    ("Passport number", f.PassportNumber), ("", ""),
                }),
                ("Contact Information", new (string, string)[]
                {
                    ("E-mail address", f.Email), ("Telephone", f.Phone),
                    ("WhatsApp", f.WhatsApp), ("", ""),
                    ("Permanent address", f.Address), ("", ""),
                }),
                ("Academic Record", new (string, string)[]
                {
                    ("G.C.E. O/L results", f.OLResults), ("", ""),
                    ("G.C.E. A/L results", f.ALResults), ("", ""),
                    ("English proficiency", f.EnglishProficiency), ("", ""),
                }),
            });
        }

        private static string D(DateTime? d) => d?.ToString("dd MMMM yyyy") ?? "";

        private static string Number<T>(string prefix, Student s, ApplicationState<T> st) where T : new() =>
            $"{prefix}/{(st.SubmittedDate ?? st.UpdatedDate ?? DateTime.Today):yyyy}/{s.StudentID}";

        // Each section: rows of (label, value) pairs laid out two per line;
        // a pair followed by ("", "") spans the full width.
        private static byte[] Build(string title, string formCode, string refNo, Student s, string status, DateTime? submitted,
            (string Title, (string Label, string Value)[] Fields)[] sections)
        {
            var brand = Brand.Name.ToUpperInvariant();
            return QuestPDF.Fluent.Document.Create(doc =>
            {
                doc.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.MarginHorizontal(16, Unit.Millimetre);
                    page.MarginVertical(14, Unit.Millimetre);
                    page.DefaultTextStyle(t => t.FontSize(9.5f).FontFamily(Serif).FontColor(Colors.Black));

                    page.Header().Column(h =>
                    {
                        h.Item().Row(r =>
                        {
                            r.ConstantItem(60).Height(60).Border(1.5f).BorderColor(Navy).AlignCenter().AlignMiddle()
                                .Text(brand.Length > 0 ? brand[..1] : "P").FontSize(30).Bold().FontColor(Navy);
                            r.RelativeItem().PaddingHorizontal(10).AlignMiddle().Column(c =>
                            {
                                c.Item().AlignCenter().Text(brand).FontSize(15).Bold().LetterSpacing(0.08f).FontColor(Navy);
                                c.Item().AlignCenter().Text("STUDENT ADMISSIONS DIVISION").FontSize(8.5f).LetterSpacing(0.15f);
                                c.Item().PaddingTop(5).AlignCenter().Text(title).FontSize(12.5f).Bold().LetterSpacing(0.04f);
                            });
                            r.ConstantItem(60).Column(c =>
                            {
                                c.Item().Border(1).BorderColor(Navy).Padding(3).AlignCenter().Text(formCode).FontSize(8).Bold();
                                c.Item().PaddingTop(3).AlignCenter().Text("OFFICIAL\nUSE").FontSize(6.5f).FontColor(Colors.Grey.Darken1);
                            });
                        });
                        h.Item().PaddingTop(8).LineHorizontal(2f).LineColor(Navy);
                        h.Item().PaddingTop(1.5f).LineHorizontal(0.5f).LineColor(Navy);
                    });

                    page.Content().PaddingTop(10).Column(col =>
                    {
                        col.Spacing(10);

                        // Reference block + photograph box
                        col.Item().Row(r =>
                        {
                            r.RelativeItem().Table(t =>
                            {
                                t.ColumnsDefinition(c => { c.ConstantColumn(105); c.RelativeColumn(); });
                                void Ref(string l, string v)
                                {
                                    t.Cell().Border(0.6f).BorderColor(Rule).Background(Shade).Padding(4).Text(l).FontSize(8.5f).Bold();
                                    t.Cell().Border(0.6f).BorderColor(Rule).Padding(4).Text(v).FontSize(9.5f);
                                }
                                Ref("Application No.", refNo);
                                Ref("Student ID", s.StudentID);
                                Ref("Date of submission", submitted?.ToString("dd MMMM yyyy") ?? "Not yet submitted");
                                Ref("Status", status == "New" ? "Not started" : status);
                            });
                            r.ConstantItem(14);
                            r.ConstantItem(30, Unit.Millimetre).Height(38, Unit.Millimetre).Border(0.8f).BorderColor(Colors.Black)
                                .AlignCenter().AlignMiddle().Text("Affix a recent\npassport-size\nphotograph\n(35 × 45 mm)").FontSize(7).FontColor(Colors.Grey.Darken1).AlignCenter();
                        });

                        var n = 1;
                        foreach (var (secTitle, fields) in sections)
                        {
                            var num = n++;
                            col.Item().ShowEntire().Column(sec =>
                            {
                                sec.Item().Background(Navy).PaddingVertical(3.5f).PaddingHorizontal(6)
                                    .Text($"{num}.  {secTitle.ToUpperInvariant()}").FontSize(9.5f).Bold().FontColor(Colors.White).LetterSpacing(0.05f);
                                sec.Item().Table(t =>
                                {
                                    t.ColumnsDefinition(c => { c.ConstantColumn(108); c.RelativeColumn(); c.ConstantColumn(108); c.RelativeColumn(); });
                                    var sub = 1;
                                    for (var i = 0; i < fields.Length; i += 2)
                                    {
                                        var a = fields[i];
                                        var b = i + 1 < fields.Length ? fields[i + 1] : ("", "");
                                        var full = b.Item1 == "" && b.Item2 == "";
                                        Label(t.Cell(), $"{num}.{sub++}  {a.Label}");
                                        Value(full ? t.Cell().ColumnSpan(3) : t.Cell(), a.Value);
                                        if (!full)
                                        {
                                            Label(t.Cell(), $"{num}.{sub++}  {b.Item1}");
                                            Value(t.Cell(), b.Item2);
                                        }
                                    }
                                });
                            });
                        }

                        // Declaration
                        col.Item().ShowEntire().Border(0.8f).BorderColor(Colors.Black).Padding(8).Column(d =>
                        {
                            d.Item().Text("DECLARATION BY THE APPLICANT").FontSize(9.5f).Bold();
                            d.Item().PaddingTop(4).Text(
                                "I hereby certify that the particulars furnished by me in this application are true and accurate to the best of my knowledge. " +
                                "I understand that if any of the information is found to be false or incorrect, my application may be rejected or any " +
                                "admission granted may be cancelled at any stage.").FontSize(8.5f).LineHeight(1.35f).Justify();
                            d.Item().PaddingTop(22).Row(r =>
                            {
                                r.RelativeItem().Column(c => { c.Item().LineHorizontal(0.6f); c.Item().PaddingTop(2).Text("Signature of applicant").FontSize(8); });
                                r.ConstantItem(40);
                                r.RelativeItem().Column(c => { c.Item().LineHorizontal(0.6f); c.Item().PaddingTop(2).Text("Date").FontSize(8); });
                            });
                        });

                        // Office use
                        col.Item().ShowEntire().Border(0.8f).BorderColor(Colors.Black).Column(o =>
                        {
                            o.Item().Background(Shade).BorderBottom(0.6f).BorderColor(Rule).Padding(4).AlignCenter()
                                .Text("FOR OFFICE USE ONLY").FontSize(8.5f).Bold().LetterSpacing(0.1f);
                            o.Item().Padding(8).Row(r =>
                            {
                                void Box(string l) => r.RelativeItem().PaddingHorizontal(4).Column(c =>
                                {
                                    c.Item().Height(22);
                                    c.Item().LineHorizontal(0.6f);
                                    c.Item().PaddingTop(2).Text(l).FontSize(7.5f);
                                });
                                Box("Received by");
                                Box("Checked by");
                                Box("Approved / Rejected");
                                Box("Date & official stamp");
                            });
                        });
                    });

                    page.Footer().Column(f =>
                    {
                        f.Item().LineHorizontal(0.5f).LineColor(Rule);
                        f.Item().PaddingTop(3).Row(r =>
                        {
                            r.RelativeItem().Text($"{brand}  ·  {refNo}  ·  Generated {DateTime.Now:dd MMM yyyy HH:mm}").FontSize(7).FontColor(Colors.Grey.Darken2);
                            r.ConstantItem(80).AlignRight().Text(t =>
                            {
                                t.DefaultTextStyle(x => x.FontSize(7).FontColor(Colors.Grey.Darken2));
                                t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages();
                            });
                        });
                    });
                });
            }).GeneratePdf();
        }

        private static void Label(IContainer c, string text) =>
            c.Border(0.6f).BorderColor(Rule).Background(Shade).PaddingVertical(4).PaddingHorizontal(5).Text(text).FontSize(8).Bold();

        private static void Value(IContainer c, string text) =>
            c.Border(0.6f).BorderColor(Rule).MinHeight(18).PaddingVertical(4).PaddingHorizontal(5)
                .Text(string.IsNullOrWhiteSpace(text) ? "—" : text).FontSize(9.5f);
    }
}
