using ClosedXML.Excel;
using JiraTimeline.Application.Models;

namespace JiraTimeline.Export;

/// <summary>Создаёт сводку и четыре взаимосвязанных листа детализации выбранного периода.</summary>
internal class ReportWorkbook(Report report, ExportQuery query, TimeZoneInfo zone)
{
    private const int HEADER = 4;
    public const int MAX_ROWS = 1048576 - HEADER;
    private const string DURATION = "[h]:mm:ss";
    private const string TIMESTAMP = "dd.mm.yyyy hh:mm:ss";
    private static readonly XLColor NAVY = XLColor.FromHtml("#152B4A");
    private static readonly XLColor TEAL = XLColor.FromHtml("#087E77");
    private static readonly XLColor BLUE = XLColor.FromHtml("#2463B5");
    private static readonly XLColor INDIGO = XLColor.FromHtml("#5B52A5");
    private static readonly XLColor SLATE = XLColor.FromHtml("#46627E");

    /// <summary>Считает общие показатели по проверенным строкам и сохраняет книгу целиком.</summary>
    public byte[] Create(CancellationToken ct)
    {
        using XLWorkbook book = new();
        book.Style.Font.FontName = "Calibri";
        book.Style.Font.FontSize = 11;
        book.Style.Font.FontColor = NAVY;
        book.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        IXLWorksheet overview = book.AddWorksheet("Обзор");
        int projects = Projects(book, ct);
        Tasks(book, ct);
        Entries(book, ct);
        int authors = Authors(book, ct);
        Overview(overview, projects, authors);
        overview.SetTabActive();

        ct.ThrowIfCancellationRequested();
        using MemoryStream stream = new();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Переводит каждый момент отдельно с учётом сезонного смещения.</summary>
    private DateTime Local(DateTimeOffset value)
    {
        return TimeZoneInfo.ConvertTime(value, zone).DateTime;
    }

    /// <summary>Описывает включённые даты и смысл отбора часов.</summary>
    private string Period()
    {
        string mode = "Списания за период";
        if (query.Done)
        {
            mode = "Решённые за период задачи · все их списания";
        }
        else if (query.Created)
        {
            mode = "Созданные за период задачи · все их списания";
        }
        else if (query.All)
        {
            mode = "Все · создание, решение или списание за период · часы только за период";
        }

        return $"{Local(query.Start):dd.MM.yyyy} — {Local(query.End.AddTicks(-1)):dd.MM.yyyy}    /    {mode}    /    {zone.Id}";
    }

    /// <summary>Оформляет заголовок и пояснение над данными.</summary>
    private void Title(IXLWorksheet sheet, int columns, XLColor color)
    {
        sheet.ShowGridLines = false;
        sheet.TabColor = color;
        sheet.RowHeight = 21;
        IXLRange title = sheet.Range(1, 1, 1, columns).Merge();
        title.FirstCell().Value = "   JiraTimeline     /     " + sheet.Name;
        title.Style.Fill.BackgroundColor = NAVY;
        title.Style.Font.SetBold().Font.SetFontSize(18).Font.SetFontColor(XLColor.White);
        sheet.Row(1).Height = 40;

        IXLRange subtitle = sheet.Range(2, 1, 2, columns).Merge();
        subtitle.FirstCell().Value = "    " + Period();
        subtitle.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF1F9");
        subtitle.Style.Font.FontColor = SLATE;
        sheet.Row(2).Height = 27;
        sheet.Row(3).Height = 9;
    }

    /// <summary>Создаёт лист с фиксированной шапкой и шириной столбцов без зависимости от шрифтов сервера.</summary>
    private IXLWorksheet Detail(XLWorkbook book, string name, XLColor color, params (string Name, double Width)[] fields)
    {
        IXLWorksheet sheet = book.AddWorksheet(name);
        Title(sheet, fields.Length, color);
        for (int i = 0; i < fields.Length; i++)
        {
            sheet.Column(i + 1).Width = fields[i].Width;
            sheet.Cell(HEADER, i + 1).Value = fields[i].Name;
        }

        sheet.Row(HEADER).Height = 26;
        sheet.SheetView.Freeze(HEADER, 1);
        return sheet;
    }

    /// <summary>Включает полосатые строки и фильтры, не создавая фиктивных записей в пустом списке.</summary>
    private static void Finish(IXLWorksheet sheet, int last, XLTableTheme theme)
    {
        int columns = sheet.LastColumnUsed()!.ColumnNumber();
        if (last == HEADER)
        {
            IXLRange headers = sheet.Range(HEADER, 1, HEADER, columns);
            headers.Style.Fill.BackgroundColor = SLATE;
            headers.Style.Font.SetBold().Font.SetFontColor(XLColor.White);
            return;
        }

        IXLTable table = sheet.Range(HEADER, 1, last, columns).CreateTable();
        table.Theme = theme;
        table.ShowRowStripes = true;
        table.ShowAutoFilter = true;
    }

    /// <summary>Показывает абсолютное время, часы для расчётов и долю общей суммы.</summary>
    private void Metrics(IXLWorksheet sheet, int row, int column, long seconds)
    {
        sheet.Cell(row, column).Value = TimeSpan.FromSeconds(seconds);
        sheet.Cell(row, column).Style.NumberFormat.Format = DURATION;
        sheet.Cell(row, column + 1).Value = seconds / 3600d;
        sheet.Cell(row, column + 1).Style.NumberFormat.Format = "0.00";
        double share = 0;
        if (query.Seconds > 0)
        {
            share = (double)seconds / query.Seconds;
        }

        sheet.Cell(row, column + 2).Value = share;
        sheet.Cell(row, column + 2).Style.NumberFormat.Format = "0.0%";
    }

    /// <summary>Добавляет ссылку только на задачу настроенного сайта Jira.</summary>
    private void Key(IXLCell cell, Issue issue)
    {
        cell.Value = issue.Key;
        if (Uri.TryCreate(report.Site, UriKind.Absolute, out Uri? site) &&
            site.Scheme is "https" or "http" && site.UserInfo.Length == 0)
        {
            string target = site.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/browse/" + Uri.EscapeDataString(issue.Key);
            cell.SetHyperlink(new XLHyperlink(target));
        }
    }

    /// <summary>Выводит первые десять задач по времени, не ограничивая детальные листы.</summary>
    private void Overview(IXLWorksheet sheet, int projects, int authors)
    {
        Title(sheet, 5, NAVY);
        double[] widths = [20, 42, 18, 19, 18];
        string[] labels = ["Списано", "Задачи", "Проекты", "Авторы", "Списания"];
        XLCellValue[] values = [TimeSpan.FromSeconds(query.Seconds), report.Issues.Count, projects, authors, query.Entries];
        XLColor[] colors = [TEAL, BLUE, INDIGO, SLATE, NAVY];
        for (int i = 0; i < widths.Length; i++)
        {
            int column = i + 1;
            sheet.Column(column).Width = widths[i];
            IXLRange tile = sheet.Range(4, column, 5, column);
            tile.Style.Fill.BackgroundColor = colors[i];
            tile.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            tile.Style.Font.FontColor = XLColor.White;
            sheet.Cell(4, column).Value = labels[i];
            sheet.Cell(5, column).Value = values[i];
            sheet.Cell(5, column).Style.Font.SetFontSize(17).Font.SetBold();
        }

        sheet.Cell(5, 1).Style.NumberFormat.Format = DURATION;
        sheet.Row(5).Height = 32;
        sheet.Row(6).Height = 10;
        sheet.Cell(7, 1).Value = "   Фильтры";
        IXLRange filters = sheet.Range("B7:E7").Merge();
        filters.FirstCell().Value = query.Filters ?? "Без дополнительных условий";
        filters.Style.Alignment.WrapText = true;
        sheet.Row(7).Height = 48;
        sheet.Cell(8, 1).Value = "   Данные на";
        if (report.Updated is DateTimeOffset updated)
        {
            sheet.Cell(8, 2).Value = Local(updated);
            sheet.Cell(8, 2).Style.NumberFormat.Format = TIMESTAMP;
            sheet.Cell(8, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        }

        sheet.Range("A7:A8").Style.Font.SetBold().Font.SetFontColor(SLATE);
        sheet.Range("A7:E8").Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F6FC");
        sheet.Row(9).Height = 12;
        sheet.Range("A10:E10").Merge().FirstCell().Value = "   Больше всего времени   /   до 10 задач";
        sheet.Range("A10:E10").Style.Fill.BackgroundColor = NAVY;
        sheet.Range("A10:E10").Style.Font.SetBold().Font.SetFontColor(XLColor.White);
        sheet.Row(10).Height = 29;
        string[] headers = ["Ключ", "Задача", "Списано", "Часы", "Доля времени"];
        for (int i = 0; i < headers.Length; i++)
        {
            sheet.Cell(11, i + 1).Value = headers[i];
        }

        sheet.Range("A11:E11").Style.Font.SetBold().Font.SetFontColor(TEAL);
        int row = 11;
        foreach (Issue issue in report.Issues.OrderByDescending(Spent).Take(10))
        {
            row++;
            if (row % 2 == 0)
            {
                sheet.Range(row, 1, row, 5).Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F6FC");
            }

            Key(sheet.Cell(row, 1), issue);
            sheet.Cell(row, 2).Value = issue.Summary;
            sheet.Cell(row, 2).Style.Alignment.WrapText = true;
            sheet.Row(row).Height = 34;
            Metrics(sheet, row, 3, Spent(issue));
        }

        if (query.Seconds > 0)
        {
            sheet.Range(12, 5, row, 5).AddConditionalFormat().ColorScale()
                .Minimum(XLCFContentType.Number, 0, XLColor.FromHtml("#EFF9F7"))
                .HighestValue(XLColor.FromHtml("#69D6BC"));
        }
    }

    /// <summary>Суммирует в секундах до форматирования ячеек.</summary>
    private static long Spent(Issue issue)
    {
        return issue.Entries.Sum(entry => (long)entry.Seconds);
    }

    /// <summary>Сохраняет порядок сводки проектов, при просмотре задач сортирует по времени.</summary>
    private int Projects(XLWorkbook book, CancellationToken ct)
    {
        IXLWorksheet sheet = Detail(book, "Проекты", TEAL, ("Ключ", 18), ("Проект", 44), ("Задачи", 14),
            ("Авторы", 14), ("Списания", 16), ("Списано", 19), ("Часы", 14), ("Доля времени", 20));
        Dictionary<string, string> names = (report.Projects ?? []).ToDictionary(item => item.Key, item => item.Name);
        ILookup<string, Issue> groups = report.Issues.ToLookup(issue => issue.Project);
        IEnumerable<string> keys = query.ProjectKeys ?? groups.OrderByDescending(group => group.Sum(Spent)).Select(group => group.Key);
        int row = HEADER;
        foreach (string key in keys)
        {
            ct.ThrowIfCancellationRequested();
            row++;
            IEnumerable<Issue> group = groups[key];
            sheet.Cell(row, 1).Value = key;
            sheet.Cell(row, 2).Value = names.GetValueOrDefault(key, key);
            sheet.Cell(row, 3).Value = group.Count();
            sheet.Cell(row, 4).Value = group.SelectMany(issue => issue.Entries).Select(log => log.AuthorId).Distinct().Count();
            sheet.Cell(row, 5).Value = group.Sum(issue => issue.Entries.Count);
            Metrics(sheet, row, 6, group.Sum(Spent));
        }

        Finish(sheet, row, XLTableTheme.TableStyleMedium4);
        return groups.Count;
    }

    /// <summary>Выводит все задачи, включая решённые без списаний.</summary>
    private void Tasks(XLWorkbook book, CancellationToken ct)
    {
        IXLWorksheet sheet = Detail(book, "Задачи", BLUE, ("Ключ", 18), ("Задача", 58), ("Проект", 16),
            ("Исполнитель", 31), ("Списано", 19), ("Часы", 14), ("Доля времени", 20), ("Списания", 15),
            ("Статус", 23), ("Тип", 22), ("Приоритет", 19), ("Создана", 24), ("Решена", 24),
            ("Длительность", 21), ("Источник даты решения", 30));
        int row = HEADER;
        foreach (Issue issue in report.Issues)
        {
            ct.ThrowIfCancellationRequested();
            row++;
            Key(sheet.Cell(row, 1), issue);
            sheet.Cell(row, 2).Value = issue.Summary;
            sheet.Cell(row, 3).Value = issue.Project;
            sheet.Cell(row, 4).Value = issue.Assignee;
            if (string.IsNullOrEmpty(issue.AssigneeId))
            {
                sheet.Cell(row, 4).Value = "Без исполнителя";
            }

            Metrics(sheet, row, 5, Spent(issue));
            sheet.Cell(row, 8).Value = issue.Entries.Count;
            sheet.Cell(row, 9).Value = issue.Status;
            sheet.Cell(row, 10).Value = issue.Type;
            sheet.Cell(row, 11).Value = issue.Priority;
            sheet.Cell(row, 12).Value = Local(issue.Created);
            if (issue.Resolved is not { } resolved)
            {
                continue;
            }

            sheet.Cell(row, 13).Value = Local(resolved);
            sheet.Cell(row, 14).Value = resolved - issue.Created;
            sheet.Cell(row, 15).Value = "Дата решения";
            if (issue.ByStatus)
            {
                sheet.Cell(row, 15).Value = "Переход в «Готово»";
            }
        }

        sheet.Range(HEADER + 1, 12, row, 13).Style.NumberFormat.Format = TIMESTAMP;
        sheet.Range(HEADER + 1, 14, row, 14).Style.NumberFormat.Format = DURATION;
        sheet.Range(HEADER + 1, 2, row, 2).Style.Alignment.WrapText = true;
        sheet.Rows(HEADER + 1, row).Height = 34;
        Finish(sheet, row, XLTableTheme.TableStyleMedium2);
    }

    /// <summary>Отмечает выходные по местному времени, оставляет каждую запись отдельной строкой.</summary>
    private void Entries(XLWorkbook book, CancellationToken ct)
    {
        IXLWorksheet sheet = Detail(book, "Списания", INDIGO, ("Задача", 18), ("Начало", 25), ("Автор", 32),
            ("Списано", 18), ("Часы", 14), ("Доля времени", 20), ("Проект", 16), ("Название", 56), ("ID списания", 20));
        int row = HEADER;
        foreach (Issue issue in report.Issues)
        {
            foreach (TimeEntry entry in issue.Entries.OrderBy(item => item.Started))
            {
                ct.ThrowIfCancellationRequested();
                row++;
                sheet.Cell(row, 1).Value = issue.Key;
                DateTime started = Local(entry.Started);
                sheet.Cell(row, 2).Value = started;
                sheet.Cell(row, 2).Style.NumberFormat.Format = TIMESTAMP;
                if (started.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    sheet.Cell(row, 2).Style.Font.FontColor = XLColor.FromHtml("#BB354E");
                }

                sheet.Cell(row, 3).Value = entry.Author;
                Metrics(sheet, row, 4, entry.Seconds);
                sheet.Cell(row, 7).Value = issue.Project;
                sheet.Cell(row, 8).Value = issue.Summary;
                sheet.Cell(row, 9).Value = entry.Id;
            }
        }

        Finish(sheet, row, XLTableTheme.TableStyleMedium5);
    }

    /// <summary>Различает одноимённых авторов и считает каждую их задачу один раз.</summary>
    private int Authors(XLWorkbook book, CancellationToken ct)
    {
        IXLWorksheet sheet = Detail(book, "Авторы", SLATE, ("Автор", 37), ("Задачи", 15), ("Проекты", 16),
            ("Списания", 16), ("Списано", 19), ("Часы", 14), ("Доля времени", 20));
        var authors = report.Issues.SelectMany(issue => issue.Entries, (issue, log) => new { issue, log })
            .GroupBy(item => item.log.AuthorId)
            .Select(group => new
            {
                Name = group.First().log.Author,
                Issues = group.Select(item => item.issue.Key).Distinct().Count(),
                Projects = group.Select(item => item.issue.Project).Distinct().Count(),
                Count = group.Count(),
                Seconds = group.Sum(item => (long)item.log.Seconds)
            }).OrderByDescending(author => author.Seconds).ThenBy(author => author.Name);
        int row = HEADER;
        foreach (var author in authors)
        {
            ct.ThrowIfCancellationRequested();
            row++;
            sheet.Cell(row, 1).Value = author.Name;
            sheet.Cell(row, 2).Value = author.Issues;
            sheet.Cell(row, 3).Value = author.Projects;
            sheet.Cell(row, 4).Value = author.Count;
            Metrics(sheet, row, 5, author.Seconds);
        }

        Finish(sheet, row, XLTableTheme.TableStyleMedium16);
        return row - HEADER;
    }
}
