namespace TeamBoard.Services;

/// <summary>Строка истории действий для показа на странице доски.</summary>
public record ActivityView(string ActorNick, string Message, DateTime CreatedAt);
