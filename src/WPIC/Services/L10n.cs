using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;

namespace WPIC.Services;

/// <summary>
/// Локализация интерфейса. Языки описаны в файлах Resources/strings.{lang}.json.
/// Язык выбирается в настройках: ru / en / как в системе (по умолчанию).
/// </summary>
public sealed class L10n : INotifyPropertyChanged
{
    private static readonly L10n InstanceField = new();
    private Dictionary<string, string> _strings = new();

    public static L10n Instance => InstanceField;

    public static string CurrentLanguage => InstanceField._lang;

    /// <summary>Предпочтение пользователя: system | ru | en.</summary>
    public static string CurrentPreference { get; private set; } = "system";

    public event PropertyChangedEventHandler? PropertyChanged;

    private string _lang = "ru";

    private L10n()
    {
    }

    private static string ResourcesDir => Path.Combine(AppContext.BaseDirectory, "Resources");

    public static void Initialize(string preference) => SetLanguage(preference);

    public static void SetLanguage(string preference)
    {
        CurrentPreference = preference;
        var lang = preference switch
        {
            "ru" => "ru",
            "en" => "en",
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en"
        };

        var strings = LoadFile(lang) ?? LoadFile("en") ?? new Dictionary<string, string>();
        InstanceField._lang = lang;
        InstanceField._strings = strings;

        // null = «обновить все биндинги» — интерфейс переключается на лету
        InstanceField.PropertyChanged?.Invoke(InstanceField, new PropertyChangedEventArgs(null));
    }

    /// <summary>
    /// Подписка вкладки на смену языка со слабой ссылкой на элемент.
    /// Раньше подписки делались напрямую и никогда не снимались: статический L10n
    /// удерживал вкладки в памяти до конца работы программы.
    /// </summary>
    public static IDisposable SubscribeLanguageChanged(DependencyObject owner, Action onChanged)
    {
        var relay = new LanguageChangeRelay(owner, onChanged);
        WeakEventManager<L10n, PropertyChangedEventArgs>.AddHandler(
            InstanceField, nameof(PropertyChanged), relay.OnLanguageChanged);
        return relay;
    }

    private sealed class LanguageChangeRelay : IDisposable
    {
        private readonly WeakReference<DependencyObject> _owner;
        private readonly Action _onChanged;

        public LanguageChangeRelay(DependencyObject owner, Action onChanged)
        {
            _owner = new WeakReference<DependencyObject>(owner);
            _onChanged = onChanged;
        }

        public void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_owner.TryGetTarget(out var alive))
            {
                Dispose();
                return;
            }
            var dispatcher = alive.Dispatcher;
            if (dispatcher.HasShutdownFinished) return;
            if (dispatcher.CheckAccess()) _onChanged();
            else dispatcher.BeginInvoke(_onChanged);
        }

        public void Dispose() =>
            WeakEventManager<L10n, PropertyChangedEventArgs>.RemoveHandler(
                InstanceField, nameof(PropertyChanged), OnLanguageChanged);
    }

    private static Dictionary<string, string>? LoadFile(string lang)
    {
        var text = TryReadFile(Path.Combine(ResourcesDir, $"strings.{lang}.json"))
                   ?? ReadEmbedded($"WPIC.Resources.strings.{lang}.json");
        if (text == null) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(text, Json.Options);
        }
        catch
        {
            // повреждённый файл локализации не критичен — вернётся ключ
            return null;
        }
    }

    private static string? TryReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadEmbedded(string name)
    {
        using var stream = typeof(L10n).Assembly.GetManifestResourceStream(name);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public string this[string key] => _strings.GetValueOrDefault(key, key);

    /// <summary>Перевод строки с подстановкой параметров: L10n.T("key", 1, 2).</summary>
    public static string T(string key, params object?[] args)
    {
        var value = InstanceField[key];
        if (args.Length == 0) return value;
        try
        {
            return string.Format(CultureInfo.InvariantCulture, value, args);
        }
        catch (FormatException)
        {
            // В переводе не хватает плейсхолдера или их лишнее: раньше это роняло
            // приложение в рантайме. Показываем текст как есть и пишем в журнал.
            LogService.Log(L10n.T("l10n.formatError", key));
            return value;
        }
    }
}

/// <summary>Использование в XAML: Text="{loc:L10n main.ready}". Значение обновляется при смене языка.</summary>
public class L10nExtension : MarkupExtension
{
    public string Key { get; set; }

    public L10nExtension(string key)
    {
        Key = key;
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        // Возврат Binding из ProvideValue парсер применяет как обычное значение (падает на DP),
        // поэтому значение ставим сами и обновляем по событию смены языка.
        if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget target &&
            target.TargetObject is DependencyObject obj &&
            target.TargetProperty is DependencyProperty dp)
        {
            // Слабая подписка: обработчик не держит элемент интерфейса живым,
            // иначе закрытые окна и пересозданные панели копились бы до смены языка.
            // Пересыльщик живёт в таблице ровно столько же, сколько сам элемент:
            // WeakEventManager хранит его слабо, и без этого подписка иногда терялась бы.
            var relay = Relays.GetValue(obj, target => new LanguageChangeRelay(target, dp, Key));
            WeakEventManager<L10n, PropertyChangedEventArgs>.AddHandler(
                L10n.Instance, nameof(L10n.PropertyChanged), relay.OnLanguageChanged);
        }
        return L10n.Instance[Key];
    }

    /// <summary>
    /// Подписки на смену языка. Таблица держит пару «элемент — пересыльщик» как единое
    /// целое: пересыльщик жив, пока жив элемент, и исчезает вместе с ним.
    /// </summary>
    private static readonly ConditionalWeakTable<DependencyObject, LanguageChangeRelay> Relays = new();

    /// <summary>Пересылает смену языка в элемент интерфейса.</summary>
    private sealed class LanguageChangeRelay
    {
        private readonly DependencyObject _target;
        private readonly DependencyProperty _property;
        private readonly string _key;

        public LanguageChangeRelay(DependencyObject target, DependencyProperty property, string key)
        {
            _target = target;
            _property = property;
            _key = key;
        }

        public void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            // Смена языка может прийти с чужого потока (тесты, фоновые задачи):
            // DependencyObject принадлежит потоку своего Dispatcher.
            var dispatcher = _target.Dispatcher;
            if (dispatcher.HasShutdownFinished) return;
            if (dispatcher.CheckAccess()) _target.SetValue(_property, L10n.Instance[_key]);
            else dispatcher.BeginInvoke(() => _target.SetValue(_property, L10n.Instance[_key]));
        }
    }
}
