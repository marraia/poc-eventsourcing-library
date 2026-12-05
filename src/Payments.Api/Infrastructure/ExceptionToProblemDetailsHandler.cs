using Marraia.EventSourcing;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Payments.Application.Abstractions;
using Payments.Domain.Abstractions;

namespace Payments.Api.Infrastructure;

/// <summary>Traduz exceções de domínio/aplicação para respostas HTTP padronizadas (RFC 9457).</summary>
internal sealed class ExceptionToProblemDetailsHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        (int status, string title)? mapped = exception switch
        {
            DomainException => (StatusCodes.Status422UnprocessableEntity, "Regra de negócio violada"),
            NotFoundException or StreamNotFoundException => (StatusCodes.Status404NotFound, "Recurso não encontrado"),
            ConcurrencyException => (StatusCodes.Status409Conflict, "Conflito de concorrência"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Requisição inválida"),
            _ => null
        };

        if (mapped is not { } m)
            return false;

        context.Response.StatusCode = m.status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = m.status, Title = m.title, Detail = exception.Message },
        });
    }
}
