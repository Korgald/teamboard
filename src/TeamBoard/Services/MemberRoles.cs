namespace TeamBoard.Services;

/// <summary>
/// Рабочие роли участников доски. Это не права доступа (права — «владелец» и «участник»),
/// а специальность человека в команде: она показывается рядом с ником и в списке исполнителей.
/// </summary>
public static class MemberRoles
{
    public const string TeamLead = "Тимлид";

    public static readonly string[] All =
    {
        TeamLead,
        "Фронтенд-разработчик",
        "Бэкенд-разработчик",
        "Фулстек-разработчик",
        "Дизайнер",
        "Тестировщик (QA)",
        "Аналитик",
        "Менеджер проекта",
    };

    /// <summary>Пустое значение — роль не выбрана (null). Роль вне списка — ошибка. Регистр не важен.</summary>
    public static string? Normalize(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return null;

        var trimmed = role.Trim();
        return All.FirstOrDefault(r => string.Equals(r, trimmed, StringComparison.OrdinalIgnoreCase))
               ?? throw new BoardException("Неизвестная роль.");
    }
}
