using Microsoft.AspNetCore.Mvc;

namespace Pharmacy.Api.Problems;

public static class ProblemExtensions
{
    public static ObjectResult ProblemWithCode(
        this ControllerBase controller,
        int statusCode,
        string code,
        string detail,
        string? title = null)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title ?? code,
            Detail = detail,
            Type = $"https://httpstatuses.io/{statusCode}"
        };

        problem.Extensions["code"] = code;

        return new ObjectResult(problem)
        {
            StatusCode = statusCode,
            ContentTypes = { "application/problem+json" }
        };
    }
}
