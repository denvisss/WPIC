using System.Text;
using System.Text.RegularExpressions;

namespace WPIC.Services;

/// <summary>
/// Разбор вывода `pnputil /enum-drivers`.
/// Вывод локализован («Published Name» / «Опубликованное имя»), поэтому ориентиром
/// служит само имя oemNN.inf — оно от языка системы не зависит.
/// </summary>
public static class PnputilParser
{
    private static readonly Regex OemInf = new(@"\boem\d+\.inf\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Имя драйвера в формате oemNN.inf — и только такое можно удалять.</summary>
    public static bool IsOemName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 32 &&
        OemInf.IsMatch(name) &&
        name.Equals(OemInf.Match(name).Value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Разбирает список драйверов: имя публикации и всё остальное как описание.</summary>
    public static List<DriverPackService.OemDriver> Parse(IEnumerable<string> lines)
    {
        var result = new List<DriverPackService.OemDriver>();
        var block = new List<string>();
        void Flush()
        {
            if (block.Count == 0) return;
            var published = block.Select(l => OemInf.Match(l)).FirstOrDefault(m => m.Success)?.Value;
            if (published != null)
            {
                var details = string.Join(" · ", block
                    .Where(l => !OemInf.IsMatch(l))
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0));
                result.Add(new DriverPackService.OemDriver(published, details));
            }
            block.Clear();
        }

        foreach (var line in lines)
        {
            var text = line.TrimEnd();
            if (string.IsNullOrWhiteSpace(text)) { Flush(); continue; }
            block.Add(text);
        }
        Flush();
        return result;
    }

    /// <summary>Разбирает вывод одной строкой.</summary>
    public static List<DriverPackService.OemDriver> Parse(string output) =>
        Parse(output.Split('\n'));
}
