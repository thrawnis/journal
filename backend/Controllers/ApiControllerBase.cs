using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace Journal.Controllers;

public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>The signed-in user's id. Every query filters by it.</summary>
    protected string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")
        ?? throw new UnauthorizedAccessException();

    protected IActionResult Problem400(string message) => BadRequest(new { message });
}
