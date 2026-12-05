using Marraia.EventSourcing.Journal;
using Marraia.EventSourcing.Relational.EventLog;
using Payments.Infrastructure;
using Payments.Application.Payments.Commands;
using Payments.Application.Payments.History;
using Payments.Application.Payments.Queries;
using Payments.Infrastructure.Legacy;

namespace Payments.Api.Endpoints;

public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app, bool includeDemoRoutes)
    {
        MapCustomerRoutes(app.MapGroup("/customers/{customerId:guid}").WithTags("Clientes"));
        MapPaymentRoutes(app.MapGroup("/payments/{paymentId:guid}").WithTags("Pagamentos"));
        MapLegacyRoutes(app.MapGroup("/admin/legacy").WithTags("Legado (tabela payments)"));
        app.MapGet("/event-store/status", async (EventStoreSettings settings, IEventLogStatus status, CancellationToken ct) =>
            {
                var s = await status.GetAsync(ct);
                return Results.Ok(new EventStoreStatusResponse(
                    settings.IsSeparate ? "separate-database" : "same-database",
                    settings.StateDatabase, settings.EventLogDatabase, s.Pending, s.OldestPendingAt, s.LastError));
            })
            .WithTags("Event store")
            .WithSummary("Onde estão os eventos (mesmo banco ou outro) e quantos ainda estão na outbox");
        if (includeDemoRoutes)
            MapLegacySimulationRoutes(app.MapGroup("/admin/legacy/simulate").WithTags("Demo: simular processo legado"));
        return app;
    }

    private static void MapCustomerRoutes(RouteGroupBuilder customer)
    {
        customer.MapPost("/payments", async (
                Guid customerId, RegisterPaymentRequest body, RegisterPaymentHandler handler, CancellationToken ct) =>
            {
                var result = await handler.HandleAsync(new RegisterPaymentCommand(
                    customerId, body.Amount, body.Currency, body.PaymentDate, body.Method, body.Description), ct);

                return Results.Created($"/payments/{result.PaymentId}", result);
            })
            .WithSummary("Inclui um pagamento para o cliente");

        customer.MapGet("/payments", async (
                Guid customerId, bool? includeDeleted, GetCustomerPaymentsHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(customerId, includeDeleted ?? false, ct)))
            .WithSummary("Lista os pagamentos atuais do cliente, lidos da tabela payments (excluídos, do histórico, só com includeDeleted=true)");

        customer.MapGet("/payments/deleted", async (
                Guid customerId, GetDeletedPaymentsHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(customerId, ct)))
            .WithSummary("Pagamentos excluídos (apagados da tabela payments), reconstruídos do event store, com quem excluiu e por quê");

        customer.MapGet("/payments/audit", async (
                Guid customerId, DateTimeOffset? from, DateTimeOffset? to, ChangeType? changeType,
                GetCustomerAuditTrailHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(customerId, from, to, changeType, ct)))
            .WithSummary("Trilha de auditoria: todas as inclusões, alterações, exclusões e restaurações do cliente, com o diff de cada uma");
    }

    private static void MapPaymentRoutes(RouteGroupBuilder payment)
    {
        payment.MapGet("/", async (
                Guid paymentId, int? version, GetPaymentHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(paymentId, version, ct)))
            .WithSummary("Estado atual do pagamento, ou o estado numa versão passada (?version=N)");

        payment.MapPut("/", async (
                Guid paymentId, AmendPaymentRequest body, AmendPaymentHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(new AmendPaymentCommand(
                    paymentId, body.ExpectedVersion, body.Amount, body.Currency, body.PaymentDate,
                    body.Method, body.Description, body.Reason), ct)))
            .WithSummary("Altera o pagamento na tabela e registra o evento payment-amended na mesma transação");

        // Exclusão é um comando com dados (motivo), por isso POST em vez de DELETE com body.
        payment.MapPost("/delete", async (
                Guid paymentId, DeletePaymentRequest body, DeletePaymentHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(
                    new DeletePaymentCommand(paymentId, body.ExpectedVersion, body.Reason), ct)))
            .WithSummary("Exclui o pagamento (DELETE físico na tabela); o histórico e a cópia da linha ficam no event store");

        payment.MapPost("/restore", async (
                Guid paymentId, RestorePaymentRequest body, RestorePaymentHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(
                    new RestorePaymentCommand(paymentId, body.ExpectedVersion, body.Reason), ct)))
            .WithSummary("Restaura um pagamento excluído, recriando a linha a partir do histórico");

        payment.MapGet("/history", async (
                Guid paymentId, GetPaymentHistoryHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(paymentId, ct)))
            .WithSummary("Histórico completo do pagamento: cada versão com o que mudou, quando, quem e por quê");

        payment.MapGet("/compare", async (
                Guid paymentId, int from, int? to, ComparePaymentVersionsHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(paymentId, from, to, ct)))
            .WithSummary("Compara duas versões quaisquer do pagamento (to omitido = versão atual)");

        payment.MapGet("/events", async (
                Guid paymentId, GetPaymentEventsHandler handler, CancellationToken ct) =>
                Results.Ok(await handler.HandleAsync(paymentId, ct)))
            .WithSummary("Eventos brutos do stream, como gravados no event store");
    }

    private static void MapLegacyRoutes(RouteGroupBuilder legacy)
    {
        // Um IExternalChangeCapture por tabela mapeada com AddEventJournal (aqui: payment e invoice). Roda em todas.
        legacy.MapPost("/import-baseline", async (IEnumerable<IExternalChangeCapture> captures, CancellationToken ct) =>
                Results.Ok(await RunAllAsync(captures, (c, t) => c.ImportBaselineAsync(t), ct)))
            .WithSummary("Carga inicial: cria o histórico (es-row-imported) das linhas de payments e invoices que ainda não têm");

        legacy.MapPost("/reconcile", async (IEnumerable<IExternalChangeCapture> captures, CancellationToken ct) =>
                Results.Ok(await RunAllAsync(captures, (c, t) => c.ReconcileAsync(t), ct)))
            .WithSummary("Executa agora a reconciliação: registra no histórico o que foi alterado direto nas tabelas payments e invoices");
    }

    private static async Task<CaptureResult> RunAllAsync(IEnumerable<IExternalChangeCapture> captures,
        Func<IExternalChangeCapture, CancellationToken, Task<CaptureResult>> run, CancellationToken ct)
    {
        var total = new CaptureResult(0, 0, 0);
        foreach (var capture in captures)
        {
            var r = await run(capture, ct);
            total = new CaptureResult(total.Inspected + r.Inspected, total.Recorded + r.Recorded, total.Failed + r.Failed);
        }
        return total;
    }

    /// <summary>SQL direto na tabela payments, sem evento — como um processo legado. Só em Development.</summary>
    private static void MapLegacySimulationRoutes(RouteGroupBuilder simulate)
    {
        simulate.MapPost("/payments/{paymentId:guid}/amount", async (
                Guid paymentId, SimulateAmountRequest request, LegacyProcessSimulator legacy, CancellationToken ct) =>
                await legacy.UpdateAmountAsync(paymentId, request.Amount, ct) ? Results.NoContent() : Results.NotFound())
            .WithSummary("UPDATE payments SET amount = ... direto no banco (sem evento)");

        simulate.MapPost("/payments/{paymentId:guid}/delete", async (
                Guid paymentId, LegacyProcessSimulator legacy, CancellationToken ct) =>
                await legacy.DeleteAsync(paymentId, ct) ? Results.NoContent() : Results.NotFound())
            .WithSummary("DELETE FROM payments ... direto no banco (sem evento)");

        simulate.MapPost("/customers/{customerId:guid}/payments", async (
                Guid customerId, SimulateInsertRequest request, LegacyProcessSimulator legacy, CancellationToken ct) =>
                Results.Ok(new { paymentId = await legacy.InsertAsync(customerId, request.Amount, request.Description, ct) }))
            .WithSummary("INSERT INTO payments ... direto no banco (sem evento)");
    }
}

/// <summary>Situação do event store para a tela e o monitoramento.</summary>
public sealed record EventStoreStatusResponse(
    string Mode, string StateDatabase, string EventLogDatabase, long PendingInOutbox, DateTimeOffset? OldestPendingAt, string? LastError);

public sealed record SimulateAmountRequest(decimal Amount);
public sealed record SimulateInsertRequest(decimal Amount, string Description);
