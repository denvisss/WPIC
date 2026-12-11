using System.IO;
using System.Net;
using System.Text;

namespace WPIC.Services;

/// <summary>Что именно произошло — по этому значению выбирается подпись в отчёте.</summary>
public enum ReportKind { Install, Upgrade, Uninstall, TweakApply, TweakUndo, BloatRemove, BloatRestore, DriverInstall }

/// <summary>Одна запись журнала работы: что сделали, с чем и чем закончилось.</summary>
public sealed record ReportEntry(DateTime AtUtc, ReportKind Kind, string Target, string Detail, bool Success);

/// <summary>
/// Отчёт о работе за сеанс: что установлено, обновлено, удалено и применено.
/// Пишется в self-contained HTML, чтобы его можно было отдать заказчику или
/// приложить к акту — журнал в текстовом виде для этого не годится.
/// </summary>
public static class ReportService
{
    /// <summary>Предел записей в памяти: сеанс не должен расти бесконечно.</summary>
    private const int MaxEntries = 5000;

    private static readonly object Gate = new();
    private static readonly List<ReportEntry> Entries = new();

    /// <summary>Начало сеанса — по нему считается длительность работы.</summary>
    public static DateTime SessionStartedUtc { get; } = DateTime.UtcNow;

    public static IReadOnlyList<ReportEntry> Items
    {
        get { lock (Gate) return Entries.ToList(); }
    }

    public static int Count { get { lock (Gate) return Entries.Count; } }

    /// <summary>Записывает результат действия. Вызывается из сервисов, а не из интерфейса.</summary>
    public static void Add(ReportKind kind, string target, string detail, bool success)
    {
        lock (Gate)
        {
            Entries.Add(new ReportEntry(DateTime.UtcNow, kind, target ?? "", detail ?? "", success));
            if (Entries.Count > MaxEntries) Entries.RemoveRange(0, Entries.Count - MaxEntries);
        }
    }

    public static void Clear()
    {
        lock (Gate) Entries.Clear();
    }

    public static string TitleOf(ReportKind kind) => L10n.T("report.kind." + kind.ToString().ToLowerInvariant());

    /// <summary>Собирает самодостаточный HTML: без внешних стилей и картинок.</summary>
    public static string BuildHtml()
    {
        var items = Items;
        var failed = items.Count(i => !i.Success);
        var sb = new StringBuilder();

        sb.Append("<!DOCTYPE html><html lang=\"").Append(L10n.CurrentLanguage).Append("\"><head><meta charset=\"utf-8\">")
          .Append("<title>").Append(E(L10n.T("report.title"))).Append("</title>")
          .Append("<style>")
          .Append("body{font-family:'Segoe UI',system-ui,sans-serif;margin:32px;color:#1b1f24;background:#fff}")
          .Append("h1{font-size:22px;margin:0 0 6px}h2{font-size:15px;margin:26px 0 8px}")
          .Append(".meta{color:#5b6470;font-size:13px;margin-bottom:18px}")
          .Append(".cards{display:flex;gap:12px;flex-wrap:wrap;margin:16px 0 8px}")
          .Append(".card{border:1px solid #d8dee6;border-radius:8px;padding:10px 16px;min-width:110px}")
          .Append(".card b{display:block;font-size:20px}.card span{color:#5b6470;font-size:12px}")
          .Append("table{border-collapse:collapse;width:100%;font-size:13px}")
          .Append("th,td{border-bottom:1px solid #e6ebf1;padding:7px 10px;text-align:left;vertical-align:top}")
          .Append("th{background:#f5f7fa;font-weight:600}")
          .Append("td.time{white-space:nowrap;color:#5b6470}")
          .Append(".ok{color:#1a7f37}.fail{color:#b42318;font-weight:600}")
          .Append("</style></head><body>");

        sb.Append("<h1>").Append(E(L10n.T("report.title"))).Append("</h1>")
          .Append("<div class=\"meta\">")
          .Append(E(L10n.T("report.meta", Environment.MachineName, Environment.OSVersion.VersionString,
              SessionStartedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))))
          .Append("</div>");

        sb.Append("<div class=\"cards\">")
          .Append(Card(items.Count, L10n.T("report.card.total")))
          .Append(Card(items.Count(i => i.Success), L10n.T("report.card.ok")))
          .Append(Card(failed, L10n.T("report.card.failed")))
          .Append("</div>");

        if (items.Count == 0)
        {
            sb.Append("<p>").Append(E(L10n.T("report.empty"))).Append("</p>");
        }
        else
        {
            sb.Append("<table><thead><tr>")
              .Append("<th>").Append(E(L10n.T("report.col.time"))).Append("</th>")
              .Append("<th>").Append(E(L10n.T("report.col.action"))).Append("</th>")
              .Append("<th>").Append(E(L10n.T("report.col.target"))).Append("</th>")
              .Append("<th>").Append(E(L10n.T("report.col.result"))).Append("</th>")
              .Append("</tr></thead><tbody>");

            foreach (var item in items)
            {
                sb.Append("<tr><td class=\"time\">")
                  .Append(E(item.AtUtc.ToLocalTime().ToString("HH:mm:ss")))
                  .Append("</td><td>").Append(E(TitleOf(item.Kind)))
                  .Append("</td><td>").Append(E(item.Target));
                if (item.Detail.Length > 0)
                    sb.Append("<br><span class=\"meta\">").Append(E(item.Detail)).Append("</span>");
                sb.Append("</td><td class=\"").Append(item.Success ? "ok" : "fail").Append("\">")
                  .Append(E(L10n.T(item.Success ? "report.state.ok" : "report.state.failed")))
                  .Append("</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>Пишет отчёт в папку данных и возвращает путь к файлу.</summary>
    public static string WriteHtml()
    {
        Directory.CreateDirectory(LogService.DataDirectory);
        var path = Path.Combine(LogService.DataDirectory,
            "report-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".html");
        File.WriteAllText(path, BuildHtml(), new UTF8Encoding(true));
        return path;
    }

    private static string Card(int value, string label) =>
        "<div class=\"card\"><b>" + value + "</b><span>" + E(label) + "</span></div>";

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
