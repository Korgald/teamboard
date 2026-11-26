using System.Security.Claims;

namespace TeamBoard.Services;

public static class ClaimsExtensions
{
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? throw new InvalidOperationException("В cookie нет идентификатора пользователя."));
}
