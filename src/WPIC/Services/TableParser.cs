using System.Text.RegularExpressions;

namespace WPIC.Services;

public class WingetTableRow
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Extra { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>
/// Разбор табличного вывода winget (search / upgrade / list).
/// Столбцы разделены двумя и более пробелами; таблице предшествует строка из дефисов.
/// Локализованные заголовки игнорируются — важна только структура.
///
/// Идентификатор ищется по признаку самого значения, а не по номеру столбца: имя пакета
/// может содержать двойной пробел ("Microsoft  365"), и тогда разбиение по позициям
/// съезжает. Идентификатор winget — без пробелов, вида Publisher.Package, либо
/// 12-символьный код Microsoft Store; за ним всегда идёт версия.
/// </summary>
public static class TableParser
{
    private static readonly string[] KnownSources = { "winget", "msstore", "msix", "portable" };

    private static readonly Regex StoreId = new(@"^[0-9A-Z]{12}$", RegexOptions.Compiled);

    public static List<WingetTableRow> Parse(IEnumerable<string> lines)
    {
        var rows = new List<WingetTableRow>();
        var headerPassed = false;
        var skipped = 0;

        foreach (var raw in lines)
        {
            if (!headerPassed)
            {
                if (raw.TrimStart().StartsWith("---")) headerPassed = true;
                continue;
            }

            var line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line)) continue;

            var cells = Regex.Split(line, @"\s{2,}")
                             .Where(c => !string.IsNullOrWhiteSpace(c))
                             .ToArray();

            // ищем пару «идентификатор + версия»: имя может занимать несколько ячеек
            var idIndex = -1;
            for (var i = 0; i < cells.Length - 1; i++)
            {
                if (!LooksLikeId(cells[i])) continue;
                if (!LooksLikeVersion(cells[i + 1])) continue;
                idIndex = i;
                break;
            }
            if (idIndex < 0)
            {
                // строка не разобрана: раньше она просто исчезала, и пакет выглядел
                // «не установленным». Считаем такие строки и сообщаем в журнал.
                skipped++;
                continue;
            }

            var row = new WingetTableRow
            {
                Name = string.Join(" ", cells.Take(idIndex)).Trim(),
                Id = cells[idIndex],
                Version = cells[idIndex + 1]
            };
            if (row.Name.Length == 0) continue;

            var rest = cells.Skip(idIndex + 2).ToList();

            if (rest.Count > 0 && IsSource(rest[^1]))
            {
                row.Source = rest[^1];
                rest.RemoveAt(rest.Count - 1);
            }
            if (rest.Count > 0)
            {
                var extra = string.Join("  ", rest);
                // иногда перед источником всего один пробел: "... 175.1.0.13416 winget"
                var m = Regex.Match(extra, @"\s+(winget|msstore)$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    row.Source = m.Groups[1].Value;
                    extra = extra[..m.Index].TrimEnd();
                }
                row.Extra = extra; // для upgrade — доступная версия
            }

            rows.Add(row);
        }

        if (skipped > 0)
            LogService.Log(L10n.T("winget.log.tableSkipped", skipped));

        return rows;
    }

    /// <summary>Publisher.Package, простой идентификатор без пробелов или 12-символьный код Store.</summary>
    private static bool LooksLikeId(string cell)
    {
        if (cell.Length == 0 || cell.Contains(' ')) return false;
        if (StoreId.IsMatch(cell)) return true;
        // у идентификатора нет пробелов, но есть точка-разделитель издателя и пакета
        return cell.Contains('.') && cell.Any(char.IsLetter);
    }

    /// <summary>Версия содержит цифру; у пакетов Microsoft Store вместо неё бывает Unknown.</summary>
    private static bool LooksLikeVersion(string cell) =>
        cell.Any(char.IsDigit) || cell.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

    private static bool IsSource(string s) =>
        KnownSources.Contains(s, StringComparer.OrdinalIgnoreCase);
}
