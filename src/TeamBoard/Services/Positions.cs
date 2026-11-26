namespace TeamBoard.Services;

/// <summary>
/// Позиции карточек хранятся с шагом 10 (10, 20, 30…), чтобы вставка между соседями
/// не требовала обновлять остальные строки. Перенумерация нужна, только когда зазор исчерпан.
/// Класс чистый (без БД) — удобно покрывать xUnit-тестами на этапе 6.
/// </summary>
public static class Positions
{
    public const int Step = 10;

    /// <summary>Новая позиция строго между prev и next; null — места нет, нужна перенумерация.</summary>
    public static int? Between(int? prev, int? next)
    {
        if (prev is null && next is null) return Step;
        if (prev is null) return next!.Value - Step;
        if (next is null) return prev.Value + Step;

        var gap = next.Value - prev.Value;
        return gap >= 2 ? prev.Value + gap / 2 : null;
    }

    /// <summary>Присваивает элементам позиции Step, 2*Step, 3*Step… в порядке списка.</summary>
    public static void Renumber<T>(IList<T> items, Action<T, int> setPosition)
    {
        for (var i = 0; i < items.Count; i++)
            setPosition(items[i], (i + 1) * Step);
    }
}
