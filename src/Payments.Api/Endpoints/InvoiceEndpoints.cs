using Payments.Application.Invoices;

namespace Payments.Api.Endpoints;

public sealed record IssueInvoiceRequest(decimal Total, DateOnly DueDate);
public sealed record AmendInvoiceRequest(decimal Total, DateOnly DueDate, string? Reason, int? ExpectedVersion);
public sealed record InvoiceActionRequest(string? Reason, int? ExpectedVersion);

/// <summary>Faturas: a segunda tabela no mesmo event store (chave BIGINT AUTO_INCREMENT).</summary>
public static class InvoiceEndpoints
{
    public static IEndpointRouteBuilder MapInvoiceEndpoints(this IEndpointRouteBuilder app)
    {
        var customer = app.MapGroup("/customers/{customerId:guid}/invoices").WithTags("Faturas");
        customer.MapGet("", async (Guid customerId, bool? includeDeleted, InvoiceQueries q, CancellationToken ct) =>
                Results.Ok(await q.ListAsync(customerId, includeDeleted ?? true, ct)))
            .WithSummary("Faturas do cliente: ativas da tabela invoices, excluídas do event store");
        customer.MapPost("", async (Guid customerId, IssueInvoiceRequest body, InvoiceCommands c, CancellationToken ct) =>
            {
                var result = await c.IssueAsync(new IssueInvoiceCommand(customerId, body.Total, body.DueDate), ct);
                return Results.Created($"/invoices/{result.InvoiceId}", result);
            })
            .WithSummary("Emite uma fatura (o id vem do AUTO_INCREMENT)");

        var invoice = app.MapGroup("/invoices/{invoiceId:long}").WithTags("Faturas");
        invoice.MapGet("/history", async (long invoiceId, InvoiceQueries q, CancellationToken ct) =>
                Results.Ok(await q.HistoryAsync(invoiceId, ct)))
            .WithSummary("Histórico da fatura, com o diff de cada versão");
        invoice.MapPut("", async (long invoiceId, AmendInvoiceRequest b, InvoiceCommands c, CancellationToken ct) =>
                Results.Ok(await c.AmendAsync(new AmendInvoiceCommand(invoiceId, b.ExpectedVersion, b.Total, b.DueDate, b.Reason), ct)))
            .WithSummary("Altera total e vencimento");
        invoice.MapPost("/pay", (long invoiceId, InvoiceActionRequest b, InvoiceCommands c, CancellationToken ct) =>
                Run(c.PayAsync, invoiceId, b, ct)).WithSummary("Marca como paga");
        invoice.MapPost("/cancel", (long invoiceId, InvoiceActionRequest b, InvoiceCommands c, CancellationToken ct) =>
                Run(c.CancelAsync, invoiceId, b, ct)).WithSummary("Cancela (motivo obrigatório)");
        invoice.MapPost("/delete", (long invoiceId, InvoiceActionRequest b, InvoiceCommands c, CancellationToken ct) =>
                Run(c.DeleteAsync, invoiceId, b, ct)).WithSummary("Exclusão física (motivo obrigatório)");
        invoice.MapPost("/restore", (long invoiceId, InvoiceActionRequest b, InvoiceCommands c, CancellationToken ct) =>
                Run(c.RestoreAsync, invoiceId, b, ct)).WithSummary("Recria a linha com o mesmo id, a partir do histórico");
        return app;
    }

    private static async Task<IResult> Run(Func<InvoiceActionCommand, CancellationToken, Task<InvoiceCommandResult>> action,
        long invoiceId, InvoiceActionRequest body, CancellationToken ct) =>
        Results.Ok(await action(new InvoiceActionCommand(invoiceId, body.ExpectedVersion, body.Reason), ct));
}
