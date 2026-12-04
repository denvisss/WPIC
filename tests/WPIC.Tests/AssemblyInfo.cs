using System.Runtime.CompilerServices;
using WPIC.Services;
using Xunit;

// Тесты работают с глобальным состоянием процесса: язык интерфейса (L10n),
// тема оформления, настройки и журнал — статические. При параллельном запуске
// один тест переключает язык, пока другой проверяет результат переключения,
// поэтому коллекции выполняются последовательно. Прогон всё равно занимает секунды.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WPIC.Tests;

/// <summary>
/// Локализация инициализируется до первого теста. Без этого строки интерфейса
/// не загружены, L10n.T возвращает сам ключ, и тесты, проверяющие текст в журнале,
/// зависели бы от порядка запуска.
/// </summary>
internal static class TestBootstrap
{
    [ModuleInitializer]
    internal static void Initialize() => L10n.Initialize("ru");
}
