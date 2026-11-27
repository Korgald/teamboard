namespace TeamBoard.Services;

/// <summary>Редактируемые поля карточки (то, что показывает и сохраняет редактор).</summary>
public record CardEdit(
    int Id,
    string Title,
    string? Description,
    int? AssigneeId,
    DateOnly? DueDate,
    string? Label,
    int Priority);
