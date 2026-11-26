namespace TeamBoard.Services;

/// <summary>Нарушение бизнес-правила (нет прав, пустое имя, колонка не пуста и т. п.).
/// Сообщение безопасно показывать пользователю.</summary>
public class BoardException : Exception
{
    public BoardException(string message) : base(message) { }
}
