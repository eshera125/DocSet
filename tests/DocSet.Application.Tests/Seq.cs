namespace DocSet.Application.Tests;

/// <summary>
/// Сравнение последовательностей через List&lt;T&gt;: так перегрузка Assert.Equal выбирается однозначно
/// (без конкуренции с перегрузками для Span в новых версиях C#).
/// </summary>
internal static class Seq
{
    public static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual)
        => Assert.Equal(expected.ToList(), actual.ToList());
}
