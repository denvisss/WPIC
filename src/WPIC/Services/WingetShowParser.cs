using System.Text.RegularExpressions;
using WPIC.Models;

namespace WPIC.Services;

/// <summary>
/// Разбор вывода `winget show` без зависимости от языка системы.
/// Подписи полей в winget локализованы («Версия»/«Version», «Описание»/«Description»),
/// поэтому опора только на них ломалась на любом языке, кроме русского и английского.
/// Здесь используется структура вывода: порядок полей и их формат не зависят от языка.
/// </summary>
public static class WingetShowParser
{
    /// <summary>Один блок вывода: строка «Подпись: значение» и следующие за ней строки с отступом.</summary>
    public sealed class Block
    {
        public string Label { get; init; } = "";
        public string Value { get; set; } = "";
        public List<string> Continuation { get; } = new();

        /// <summary>Значение блока целиком: либо из строки подписи, либо из строк с отступом.</summary>
        public string Text
        {
            get
            {
                if (Value.Length > 0) return Value.Trim();
                return string.Join(" ", Continuation.Select(l => l.Trim())).Trim();
            }
        }

        public bool IsUrl => Uri.TryCreate(Text, UriKind.Absolute, out var uri) &&
                             (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        /// <summary>Количество слов — у описания их десятки, у подписи вроде «Автор» — единицы.</summary>
        public int WordCount =>
            Text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static readonly Regex LabelLine = new(@"^(?<label>[^:]{1,80}):\s*(?<value>.*)$", RegexOptions.Compiled);

    /// <summary>Подписи, которые точно известны (winget отдаёт их в русском и английском).</summary>
    private static readonly string[] DescriptionLabels = { "Описание", "Description" };
    private static readonly string[] HomepageLabels = { "Домашняя страница", "Homepage" };
    private static readonly string[] PublisherLabels = { "Издатель", "Publisher" };

    /// <summary>
    /// Разбирает вывод `winget show`. Версия и издатель берутся по позиции (2-е и 3-е поля
    /// вывода всегда «Версия» и «Издатель» в любом языке), описание и домашняя страница —
    /// по известным подписям, а если язык незнакомый, по структуре: описание — самый
    /// длинный прозаический блок, домашняя страница — URL-блок сразу за ним.
    /// </summary>
    public static PackageDetails Parse(IEnumerable<string> lines)
    {
        var blocks = SplitBlocks(lines);
        var details = new PackageDetails();

        if (blocks.Count > 0) details.Version = blocks[0].Text;
        if (blocks.Count > 1) details.Publisher = blocks[1].Text;

        var descriptionIndex = FindDescription(blocks);
        if (descriptionIndex >= 0) details.Description = blocks[descriptionIndex].Text;

        var homepageIndex = FindHomepage(blocks, descriptionIndex);
        if (homepageIndex >= 0) details.Homepage = blocks[homepageIndex].Text;

        return details;
    }

    /// <summary>Делит вывод на блоки: строка с подписью и следующие строки с отступом.</summary>
    public static List<Block> SplitBlocks(IEnumerable<string> lines)
    {
        var blocks = new List<Block>();
        Block? current = null;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) continue;

            var indented = line.Length > 0 && (line[0] == ' ' || line[0] == '\t');

            if (!indented)
            {
                var match = LabelLine.Match(line.TrimStart());
                if (match.Success)
                {
                    current = new Block { Label = match.Groups["label"].Value.Trim() };
                    current.Value = match.Groups["value"].Value.Trim();
                    blocks.Add(current);
                    continue;
                }
            }

            // строка без подписи и без отступа — продолжение предыдущего блока
            current?.Continuation.Add(line.Trim());
        }

        return blocks;
    }

    /// <summary>Индекс блока с описанием или -1.</summary>
    private static int FindDescription(List<Block> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!DescriptionLabels.Any(l => string.Equals(l, blocks[i].Label, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (blocks[i].Text.Length == 0) continue;
            return i;
        }

        // подпись неизвестна: описание — самый длинный прозаический блок перед URL-блоком
        var best = -1;
        var bestWords = 0;
        for (var i = 2; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.IsUrl) continue;
            if (block.WordCount < 6) continue;
            if (block.Text.Length < 40) continue;
            if (best >= 0 && block.WordCount <= bestWords) continue;
            // после описания обычно идёт домашняя страница — это признак нужного блока
            if (i + 1 < blocks.Count && !blocks[i + 1].IsUrl) continue;
            best = i;
            bestWords = block.WordCount;
        }
        return best;
    }

    /// <summary>Индекс блока с домашней страницей или -1.</summary>
    private static int FindHomepage(List<Block> blocks, int descriptionIndex)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!HomepageLabels.Any(l => string.Equals(l, blocks[i].Label, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!blocks[i].IsUrl) continue;
            return i;
        }

        // подпись неизвестна: домашняя страница — URL сразу за описанием
        if (descriptionIndex >= 0 && descriptionIndex + 1 < blocks.Count && blocks[descriptionIndex + 1].IsUrl)
            return descriptionIndex + 1;

        // описания нет: берём первый URL, кроме адресов издателя и поддержки
        var seen = 0;
        for (var i = 2; i < blocks.Count; i++)
        {
            if (!blocks[i].IsUrl) continue;
            seen++;
            if (seen > 2) return i;
        }
        return -1;
    }
}
